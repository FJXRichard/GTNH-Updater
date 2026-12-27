using Gtnh;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

internal static class NetworkTests
{
    public static async Task Run(Verification.Sandbox s,Catalog catalog,Action<bool,string> check,Func<Func<Task>,string,Task> reject)
    {
        Console.WriteLine("Simulated download and recovery");
        var cp=catalog.Releases.Single(r=>r.Version=="2.9.3").Resolve(Side.Client,JavaKind.Modern);
        await VerifyInFlightControls(cp,s.Cache,check);
        var data=File.ReadAllBytes(s.ClientFile);
        var handler=new ArchiveHandler(data);
        using var client=new HttpClient(handler);
        var d=new Downloads(client,s.Cache);
        var path=Path.Combine(s.Cache,cp.FileName);
        Directory.CreateDirectory(s.Cache);
        File.WriteAllBytes(path+".part",data.Take(101).ToArray());
        AppStorage.WriteJson(path+".part.json",new Partial(cp.Url,data.Length,"\"abc\"",[101]));
        var item=await d.Fetch(cp,null,false,_=>{},default);
        check(handler.Start==101 && File.ReadAllBytes(path).SequenceEqual(data),"valid range resume from exact byte offset");
        check(d.List(catalog).Single().Temporary,"temporary packages tracked");
        d.RemoveTemporary(item);
        check(!File.Exists(path),"no automatic package left after consumption");
        var target=s.Target(Side.Client) with{LocalZip="",Groups=["keys"]};
        var plan=await new Planner(catalog,d).Preview(new(){Version="2.9.3",Targets=[target]},_=>{},default);
        var installed=await new Updater(catalog,d).Execute(plan,true,_=>{},default);
        check(!File.Exists(path) && Directory.Exists(installed.Targets[0].Destination),"end-to-end automatic install cleans managed cache");
        var full=await new Updater(catalog,d).DownloadOnly(new(){Version="2.9.3",Targets=[target]},_=>{},default);
        check(full.Kind=="download" && File.Exists(path),"explicit download is retained");
        d.ClearTemporary(catalog);
        check(File.Exists(path) && d.List(catalog).Length==1,"cleanup never removes explicit download");
        var kept=await d.Fetch(cp,null,false,_=>{},default);
        d.RemoveTemporary(kept);
        check(kept.FromCache && File.Exists(path),"revalidating existing download does not mark it temporary");
        var second=new Downloads(client,Path.Combine(s.Root,"another-cache"));
        handler.WrongRange=true;
        await reject(()=>second.Fetch(cp,null,false,_=>{},default),"bad content range rejected");
        second.ClearTemporary(catalog);
        check(Directory.GetFiles(second.DirectoryPath).Length==0,"interrupted downloads can be cleaned");
        handler.WrongRange=false;
        handler.IgnoreRanges=true;
        handler.FailOneProbe=true;
        var fullStream=await second.Fetch(cp,null,false,_=>{},default);
        check(fullStream.Bytes==data.Length && handler.FullGets==1 && !handler.FailOneProbe,
            "retry transient HEAD failure and fall back to a single GET if server ignores Range");
        second.RemoveTemporary(fullStream);
        using var gh=new HttpClient(new GithubHandler(cp));
        var fallback=await new CatalogService(gh,new AppStorage(Path.Combine(s.Root,"catalog"))).Refresh(default);
        check(!fallback.Offline && fallback.Source.Contains("GitHub") && fallback.Releases[0].Version=="2.9.3","official GitHub fallback includes only valid stable releases");
    }
    // Exercise the real transfer loop without a network request or a slow disk.
    private static async Task VerifyInFlightControls(Package package,string cache,Action<bool,string> check)
    {
        int chunk=WorkPace.BufferSize;
        byte[] data=new byte[2*chunk+7];
        new Random(17).NextBytes(data);
        using var http=new HttpClient(new ArchiveHandler(data));
        var remote=new RemoteInfo(data.Length,"\"abc\"",true);
        foreach(bool cancel in new[]{false,true})
        {
            var d=new Downloads(http,cache);
            using var bytes=new MemoryStream();
            using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var paused=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker=Task.Run(()=>d.Transfer(bytes,package,remote,0,n=>{
                if(bytes.Length==chunk)
                {
                    d.Pace.Pause(true);
                    paused.TrySetResult();
                }
            },cts.Token));
            try
            {
                await paused.Task.WaitAsync(cts.Token);
                await Task.Delay(120,cts.Token);
                check(d.Pace.Paused && !worker.IsCompleted && bytes.Length==chunk,
                    $"in-flight pause stops after one buffer before {(cancel?"cancellation":"resume")}");
                if(cancel)
                {
                    cts.Cancel();
                    try { await worker.WaitAsync(TimeSpan.FromSeconds(3)); throw new Exception("Expected cancellation"); }
                    catch(OperationCanceledException e) when(e.CancellationToken==cts.Token)
                    {
                        check(bytes.Length==chunk,"cancellation wakes a paused transfer without another write");
                    }
                }
                else
                {
                    d.Pace.Pause(false);
                    await worker.WaitAsync(cts.Token);
                    check(bytes.ToArray().SequenceEqual(data),"resuming writes every remaining byte exactly once");
                }
            }
            finally
            {
                cts.Cancel();
                d.Pace.Pause(false);
            }
        }
        // Block only on an in-memory latch. The progress thread has to spot
        // the ongoing wait before the worker is allowed to return.
        var delayed=new WorkPace();
        using(var gate=new ManualResetEventSlim(false))
        {
            var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool nextWrite=false;
            var blocked=Task.Run(()=>{
                delayed.RunIo(()=>{
                    started.TrySetResult();
                    if(!gate.Wait(TimeSpan.FromSeconds(15)))throw new TimeoutException("missing test release");
                },default);
                nextWrite=true;
            });
            bool observed;
            try
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await Task.Delay(3200);
                observed=delayed.SlowDisk && !blocked.IsCompleted;
            }
            finally { gate.Set(); }
            try { await blocked.WaitAsync(TimeSpan.FromSeconds(5)); throw new Exception("Expected a storage stop"); }
            catch(SlowStorageException)
            {
                check(observed,"progress observer detects a blocked operation before it returns");
                check(!nextWrite,"no further write after the outstanding call completes");
            }
        }
        var stalled=new Downloads(http,cache);
        using var output=new MemoryStream();
        try
        {
            await stalled.Transfer(output,package,remote,0,_=>stalled.Pace.RecordLatency(TimeSpan.FromSeconds(3)),default);
            throw new Exception("Expected simulated storage stall to stop transfer");
        }
        catch(SlowStorageException)
        {
            check(output.Length==chunk && stalled.Pace.SlowDisk,"synthetic three-second latency blocks the next write");
        }
    }
    private sealed class ArchiveHandler(byte[] data) : HttpMessageHandler
    {
        public long Start;
        public bool WrongRange;
        public bool FailOneProbe,IgnoreRanges;
        public int FullGets;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
        {
            bool head=req.Method==HttpMethod.Head;
            if(head && FailOneProbe){FailOneProbe=false;throw new HttpRequestException("interrupted");}
            if(!head && IgnoreRanges)
            {
                if (req.Headers.Range==null) FullGets++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(data)});
            }
            Start=head?0:req.Headers.Range!.Ranges.Single().From!.Value;
            var response=new HttpResponseMessage(head ? HttpStatusCode.OK : HttpStatusCode.PartialContent);
            response.Headers.ETag=new EntityTagHeaderValue("\"abc\"");
            response.Headers.AcceptRanges.Add("bytes");
            response.Content=new ByteArrayContent(data,(int)Start,data.Length-(int)Start);
            if (!head) response.Content.Headers.ContentRange=new ContentRangeHeaderValue(WrongRange?Start+1:Start,data.Length-1,data.Length);
            return Task.FromResult(response);
        }
    }
    private sealed class GithubHandler(Package cp) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if (request.RequestUri!.Host!="api.github.com")return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
            var json="{\"2.9.3\":{\"title\":\"Stable release\",\"mmc\":{\"java17_2XUrl\":\""+cp.Url+"\"}},\"2.10.0-nightly\":{\"title\":\"Stable release\"}}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")});
        }
    }
}
