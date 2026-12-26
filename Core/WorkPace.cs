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
    public bool Paused=>!ready.IsSet;
    public bool SlowDisk=>Volatile.Read(ref stalled);
    public void Pause(bool pause) { if(pause)ready.Reset(); else ready.Set(); }

    public void Check(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(SlowDisk) throw new SlowStorageException();
        if (!ready.IsSet) ready.Wait(token);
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
            due=Math.Max(now,due)+Cost(MiB,bytes,file,scan);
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
    internal void RecordLatency(TimeSpan elapsed)
    {
        if(elapsed>=TimeSpan.FromSeconds(3))Volatile.Write(ref stalled,true);
    }
    public readonly struct IoSample(WorkPace owner) : IDisposable
    {
        private readonly long start=Stopwatch.GetTimestamp();
        public void Dispose()
        {
            owner.RecordLatency(Stopwatch.GetElapsedTime(start));
        }
    }
}

public sealed class SlowStorageException() : IOException("磁盘操作超过 3 秒。已停止后续读写，请检查磁盘响应后再手动继续。");
