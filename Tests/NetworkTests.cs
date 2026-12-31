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
        using (var lease=await d.Acquire(cp,null,false,_=>{},default))
        {
            check(handler.Start==101 && File.ReadAllBytes(path).SequenceEqual(data),"valid range resume from exact byte offset");
            check(d.List(catalog).Single().Temporary,"temporary packages tracked");
            d.RemoveTemporary(lease);
        }
        check(!File.Exists(path),"no automatic package left after consumption");
        var target=s.Target(Side.Client) with{LocalZip="",Groups=["keys"]};
        var plan=await new Planner(catalog,d).Preview(new(){Version="2.9.3",Targets=[target]},_=>{},default);
        var installed=await new Updater(catalog,d).Execute(plan,true,_=>{},default);
        check(!File.Exists(path) && Directory.Exists(installed.Targets[0].Destination),"end-to-end automatic install cleans managed cache");
        var full=await new Updater(catalog,d).DownloadOnly(new(){Version="2.9.3",Targets=[target]},_=>{},default);
        check(full.Kind=="download" && File.Exists(path),"explicit download is retained");
        await d.ClearTemporary(catalog,d.List(catalog));
        check(File.Exists(path) && d.List(catalog).Length==1,"cleanup never removes explicit download");
        using (var kept=await d.Acquire(cp,null,false,_=>{},default))
        {
            d.RemoveTemporary(kept);
            check(kept.File.FromCache && File.Exists(path),"revalidating existing download does not mark it temporary");
        }
        var second=new Downloads(client,Path.Combine(s.Root,"another-cache"));
        handler.WrongRange=true;
        await reject(()=>second.Fetch(cp,null,false,_=>{},default),"bad content range rejected");
        await second.ClearTemporary(catalog,second.List(catalog));
        check(Directory.GetFiles(second.DirectoryPath).Length==0,"interrupted downloads can be cleaned");
        handler.WrongRange=false;
        handler.IgnoreRanges=true;
        handler.FailOneProbe=true;
        var fullStream=await second.Fetch(cp,null,false,_=>{},default);
        check(fullStream.Bytes==data.Length && handler.FullGets==1 && !handler.FailOneProbe,
            "retry transient HEAD failure and fall back to a single GET if server ignores Range");
        var confirmed=second.List(catalog);
        var replacement=File.ReadAllBytes(fullStream.Path);
        replacement[^1]^=1;
        File.WriteAllBytes(fullStream.Path,replacement);
        File.SetLastWriteTimeUtc(fullStream.Path,new DateTime(confirmed[0].Modified,DateTimeKind.Utc));
        check(await second.ClearTemporary(catalog,confirmed)==0 && File.Exists(fullStream.Path),
            "cleanup keeps a changed ZIP even with matching length and timestamp");
        var missing=new Downloads(client,Path.Combine(s.Root,"untracked"));
        Directory.CreateDirectory(missing.DirectoryPath);
        string manual=Path.Combine(missing.DirectoryPath,cp.FileName);
        File.WriteAllBytes(manual,data);
        await reject(()=>missing.Fetch(cp,null,false,_=>{},default),"untracked file cannot masquerade as a managed download");
        check((await missing.Fetch(cp,manual,false,_=>{},default)).FromCache &&
            await missing.ClearTemporary(catalog,missing.List(catalog))==0 && File.Exists(manual),
            "an explicitly selected ZIP still works and is preserved");
        await VerifyRecovery(s,catalog,cp,data,check,reject);
        using var gh=new HttpClient(new GithubHandler(cp));
        var fallback=await new CatalogService(gh,new AppStorage(Path.Combine(s.Root,"catalog"))).Refresh(default);
        check(!fallback.Offline && fallback.Source.Contains("GitHub") && fallback.Releases[0].Version=="2.9.3","official GitHub fallback includes only valid stable releases");
    }

    private static async Task VerifyRecovery(Verification.Sandbox s,Catalog catalog,Package cp,byte[] data,
        Action<bool,string> check,Func<Func<Task>,string,Task> reject)
    {
        var damaged=(byte[])data.Clone();
        damaged[damaged.AsSpan().IndexOf(new byte[]{80,75,1,2})+16]^=1;
        var handler=new ArchiveHandler(damaged){NoHead=true};
        using var client=new HttpClient(handler);
        var d=new Downloads(client,Path.Combine(s.Root,"recovery"));
        var planner=new Planner(catalog,d);
        var engine=new Updater(catalog,d);
        var request=new Request{Version=cp.Version,Targets=[s.Target(Side.Client) with{LocalZip="",Groups=[]}]};
        var first=await planner.Preview(request,_=>{},default);
        check(first.Sides[0].DownloadBytes==data.Length && handler.Probes==1,"one-byte GET probe when HEAD is unsupported");
        await reject(()=>engine.Execute(first,true,_=>{},default),"central directory checksum failure stops installation");
        check(!Directory.EnumerateFileSystemEntries(d.DirectoryPath).Any() && !Directory.Exists(first.Sides[0].Destination),
            "a failed CRC discards only the owned temporary ZIP and stage");
        data.CopyTo(damaged,0);
        var second=await planner.Preview(request,_=>{},default);
        check((await engine.Execute(second,true,_=>{},default)).Status=="ok","retry downloads a fresh valid ZIP after CRC failure");
        using var lease=await d.Acquire(cp,null,false,_=>{},default);
        string path=lease.File.Path;
        File.Move(path,path+".old");
        File.WriteAllBytes(path,data);
        await reject(()=>Task.FromResult(d.RemoveTemporary(lease)),"temporary cleanup checks the file handle identity after replacement");
        check(File.Exists(path) && File.Exists(path+".old"),"both files survive a name swap");
    }
    // Exercise the real transfer loop without a network request.
    private static async Task VerifyInFlightControls(Package package,string cache,Action<bool,string> check)
    {
        int chunk=UpdateControl.BufferSize;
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
                    d.Control.Pause(true);
                    paused.TrySetResult();
                }
            },cts.Token));
            try
            {
                await paused.Task.WaitAsync(cts.Token);
                await Task.Delay(120,cts.Token);
                check(d.Control.Paused && !worker.IsCompleted && bytes.Length==chunk,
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
                    d.Control.Pause(false);
                    await worker.WaitAsync(cts.Token);
                    check(bytes.ToArray().SequenceEqual(data),"resuming writes every remaining byte exactly once");
                }
            }
            finally
            {
                cts.Cancel();
                d.Control.Pause(false);
            }
        }
    }
    private sealed class ArchiveHandler(byte[] data) : HttpMessageHandler
    {
        public long Start;
        public bool WrongRange;
        public bool FailOneProbe,IgnoreRanges,NoHead;
        public int FullGets,Probes;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
        {
            bool head=req.Method==HttpMethod.Head;
            if(head&&NoHead)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.MethodNotAllowed));
            if(!head && req.Headers.Range?.Ranges.Single().To==0)
            {
                Probes++;
                var one=new HttpResponseMessage(HttpStatusCode.PartialContent){Content=new ByteArrayContent(data,0,1)};
                one.Headers.ETag=new EntityTagHeaderValue("\"abc\"");
                one.Content.Headers.ContentRange=new ContentRangeHeaderValue(0,0,data.Length);
                return Task.FromResult(one);
            }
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
