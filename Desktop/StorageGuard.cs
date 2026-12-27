using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Security;

namespace Gtnh.Desktop;

// One bounded, read-only query per operation. No subscriptions or background polling.
internal sealed class StorageGuard
{
    private long until;
    internal bool Held => Environment.TickCount64 < Interlocked.Read(ref until);
    internal void Hold(TimeSpan? duration=null)
    {
        long end=Environment.TickCount64+(long)(duration??StorageHealth.Lookback).TotalMilliseconds;
        long previous;
        do
        {
            previous=Interlocked.Read(ref until);
            if(previous>=end)return;
        } while(Interlocked.CompareExchange(ref until,end,previous)!=previous);
    }
    internal void Check(string[] paths,WorkPace pace,CancellationToken token)
    {
        if(Held) throw new SlowStorageException("近期检测到存储响应异常，暂缓读写。请等待磁盘恢复后再试。");
        pace.Check(token);
        using(pace.Measure())
        {
            try
            {
                var limit=(long)StorageHealth.Lookback.TotalMilliseconds;
                var filter=$"*[System[Provider[@Name='ESENT'] and (EventID=508 or EventID=510 or EventID=533) and TimeCreated[timediff(@SystemTime) <= {limit}]]]";
                var query=new EventLogQuery("Application",PathType.LogName,filter){ReverseDirection=true};
                using var reader=new EventLogReader(query){BatchSize=8};
                for(int i=0;i<32;i++)
                {
                    token.ThrowIfCancellationRequested();
                    using var entry=reader.ReadEvent(TimeSpan.FromMilliseconds(250));
                    if(entry==null || pace.SlowDisk)break;
                    var fields=entry.Properties;
                    if(fields.Count<7 || entry.TimeCreated is not DateTime stamp ||
                        !long.TryParse(Convert.ToString(fields[6].Value,CultureInfo.InvariantCulture),out long seconds))continue;
                    string? file=fields[3].Value as string;
                    var now=DateTime.UtcNow;
                    var at=stamp.ToUniversalTime();
                    if(!StorageHealth.IsRecentSlowWrite(entry.Id,at,now,seconds,file,paths))continue;
                    Hold(StorageHealth.Lookback-(now-at));
                    throw new SlowStorageException($"Windows 在 {stamp:HH:mm:ss} 记录到 {Path.GetPathRoot(file)} 写入等待 {seconds} 秒（ESENT {entry.Id}）。本次未启动，请等待磁盘恢复，至少到 {stamp.Add(StorageHealth.Lookback):HH:mm:ss} 再试。");
                }
            }
            // Restricted accounts may lack log access. Keep the per-operation guard.
            catch(Exception e) when(e is EventLogException or UnauthorizedAccessException or SecurityException) {}
        }
        pace.Check(token);
    }
}
