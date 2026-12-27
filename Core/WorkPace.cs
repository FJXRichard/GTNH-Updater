using System.Diagnostics;

namespace Gtnh;

// One budget for a whole operation, including both sides. No background timers,
// no accumulated credit after a stall. Callers run on a worker, never the UI thread.
public sealed class WorkPace(int mib=8)
{
    public const int BufferSize=64*1024;
    public int MiB {get;}=Normalize(mib);
    public static int Normalize(int value)=>value is 4 or 8 or 16 ? value : 8;
    private readonly ManualResetEventSlim ready=new(true);
    private readonly object sync=new();
    private double due;
    private bool stalled;
    private long pending,previousSlow=-1,olderSlow=-1,healthySince=-1,lastGood=-1;
    private int goodCount,limit=Normalize(mib);
    public bool Throttled=>EffectiveMiB<MiB;
    public int EffectiveMiB=>Volatile.Read(ref limit);
    public bool Paused=>!ready.IsSet;
    // The existing progress timer can detect an outstanding slow I/O without
    // starting another timer, polling the drive, or abandoning an open handle.
    public bool SlowDisk
    {
        get
        {
            if(Volatile.Read(ref stalled))return true;
            long start=Volatile.Read(ref pending);
            if(start!=0 && Stopwatch.GetElapsedTime(start)>=TimeSpan.FromSeconds(3) &&
                Volatile.Read(ref pending)==start)Stop();
            return Volatile.Read(ref stalled);
        }
    }
    private void Stop(){Volatile.Write(ref stalled,true);ready.Set();}
    public void Pause(bool pause) { if(pause)ready.Reset(); else ready.Set(); }

    public void Check(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(SlowDisk) throw new SlowStorageException();
        if (!ready.IsSet) ready.Wait(token);
        if(SlowDisk) throw new SlowStorageException();
    }

    internal static double Cost(int mib,long bytes,bool file,bool scan)
        => 1000d*bytes/(Normalize(mib)*1024*1024)+(file?25:scan?6:0);
    public void Take(long bytes,CancellationToken token,bool file=false,bool scan=false)
    {
        Check(token);
        double delay;
        lock(sync)
        {
            double now=Stopwatch.GetTimestamp()*1000d/Stopwatch.Frequency;
            int effective=EffectiveMiB;
            double cost=effective==2 ? 1000d*bytes/(2*1024*1024)+(file?125:scan?24:0) :
                Cost(effective,bytes,file,scan)+(effective<MiB?(file?35:scan?6:0):0);
            due=Math.Max(now,due)+cost;
            delay=due-now;
        }
        // Keep even the largest charge cancellable. Charge all but a small burst
        // allowance before doing the work. Never try to make up time after a pause.
        if(delay>14)
        {
            if(token.WaitHandle.WaitOne((int)Math.Ceiling(delay))) token.ThrowIfCancellationRequested();
            Check(token);
        }
    }
    public void Scan(CancellationToken token)=>Take(0,token,scan:true);
    public void File(CancellationToken token)=>Take(0,token,file:true);
    public IoSample Measure()=>new(this);
    public void RunIo(Action io, CancellationToken token)
    {
        Check(token);
        using(Measure())io();
        Check(token);
    }
    internal void RecordLatency(TimeSpan elapsed)=>RecordLatency(elapsed,Stopwatch.GetTimestamp());
    // Only the single I/O worker changes the sample history. A pause, idle time,
    // or a gap between download phases cannot count as healthy disk activity.
    internal void RecordLatency(TimeSpan elapsed,long now)
    {
        if(Volatile.Read(ref stalled))return;
        if(elapsed>=TimeSpan.FromSeconds(3)){Stop();return;}
        if(elapsed>=TimeSpan.FromMilliseconds(500))
        {
            if(olderSlow>=0 && Stopwatch.GetElapsedTime(olderSlow,now)<=TimeSpan.FromSeconds(30))
            {Stop();return;}
            olderSlow=previousSlow;previousSlow=now;
            Volatile.Write(ref limit,2);
            healthySince=lastGood=-1;goodCount=0;
            return;
        }
        if(!Throttled)return;
        if(elapsed>=TimeSpan.FromMilliseconds(250)){healthySince=lastGood=-1;goodCount=0;return;}
        if(healthySince<0 || Stopwatch.GetElapsedTime(lastGood,now)>TimeSpan.FromSeconds(2))
        {healthySince=now;goodCount=0;}
        lastGood=now;
        if(++goodCount>=128 && Stopwatch.GetElapsedTime(healthySince,now)>=TimeSpan.FromMinutes(1))
        {
            Volatile.Write(ref limit,Math.Min(MiB,EffectiveMiB*2));
            healthySince=lastGood=-1;goodCount=0;
        }
    }
    public readonly struct IoSample : IDisposable
    {
        private readonly WorkPace owner;
        private readonly long start;
        internal IoSample(WorkPace owner)
        {
            this.owner=owner;
            start=Stopwatch.GetTimestamp();
            // A nested helper may share the same single-threaded measurement.
            if(Interlocked.CompareExchange(ref owner.pending,start,0)!=0)start=0;
        }
        public void Dispose()
        {
            if(start==0)return;
            owner.RecordLatency(Stopwatch.GetElapsedTime(start));
            Interlocked.CompareExchange(ref owner.pending,0,start);
        }
    }
}

public sealed class SlowStorageException(string? reason=null) : IOException(reason ??
    "存储响应过慢，已停止后续任务。请等待磁盘恢复，检查存储设备后再手动重试。");

// The desktop reader passes only metadata from the local Windows Application log.
// Do not rely on localized messages and do not record user paths.
public static class StorageHealth
{
    public static readonly TimeSpan Lookback=TimeSpan.FromMinutes(10);
    public static bool IsRecentSlowWrite(int eventId,DateTime at,DateTime now,long seconds,
        string? file,IEnumerable<string> roots)
    {
        if(eventId is not (508 or 510 or 533) || seconds<10 || at>now || now-at>=Lookback ||
           string.IsNullOrEmpty(file)||!Path.IsPathFullyQualified(file))return false;
        return roots.Any(root=>!string.IsNullOrWhiteSpace(root) &&
            Format.Names.Equals(Path.GetPathRoot(root),Path.GetPathRoot(file)));
    }
}
