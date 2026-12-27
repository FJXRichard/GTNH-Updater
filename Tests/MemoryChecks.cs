using Gtnh;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

internal static class MemoryChecks
{
    public static async Task Verify()
    {
        int count=0;
        void Assert(bool pass,string name)
        {
            if(!pass)throw new Exception("Failed: "+name);
            Console.WriteLine($"{++count}. {name}");
        }
        void Reject(Action act,string name)
        {
            try{act();}
            catch(Exception e) when(e is OperationCanceledException or InvalidDataException or IOException or ArgumentException)
            {Assert(true,name);return;}
            throw new Exception("Expected rejection: "+name);
        }
        using var raw=typeof(CatalogService).Assembly.GetManifestResourceStream("Gtnh.versions.json")!;
        using var reader=new StreamReader(raw);
        var entries=CatalogService.Parse(reader.ReadToEnd());
        var catalog=new Catalog(entries,"memory",null,true,null);
        var top=catalog.Choose(null,[(Side.Client,JavaKind.Modern),(Side.Server,JavaKind.Modern)]);
        Assert(top.Stable&&top.Version=="2.9.3","both sides have a matching stable version in the embedded fixture");
        Assert(top.Resolve(Side.Server,JavaKind.Legacy).Url.Contains("_Server_Java_8."),"legacy selection");
        Assert(!catalog.Choose("2.9.0-RC-2",[(Side.Client,JavaKind.Modern)]).Stable,"opt-in release candidate");
        Assert(CatalogService.Compare("2.10.0","2.9.3")>0&&CatalogService.Compare("2.9.0","2.9.0-RC-2")>0,"numeric version ordering");
        var cp=top.Resolve(Side.Client,JavaKind.Modern);
        Assert(!CatalogService.Trusted(cp with{Url=cp.Url.Replace("downloads.","other.")}),"unexpected host rejected");
        Assert(!CatalogService.Trusted(cp with{Side=Side.Server}),"wrong package type rejected");
        Assert(WorkPace.Normalize(2048)==8&&new UserSettings().PaceMiB==8,"bounded default I/O policy");
        Assert(!new UserSettings().AutoScan,"automatic scanning disabled by default");
        Assert(WorkPace.BufferSize==65536&&WorkPace.Cost(8,8*1024*1024,false,false)==1000,"64 KiB buffers and a shared 8 MiB/s budget");
        Assert(WorkPace.Cost(4,0,true,false)>=25&&WorkPace.Cost(16,0,false,true)>=6,"tiny files and listings are paced");
        var pace=new WorkPace();
        pace.Pause(true);Assert(pace.Paused,"pause latch");
        Reject(()=>pace.Check(new CancellationToken(true)),"cancellation wins over pause");
        pace.Pause(false);pace.Check(default);Assert(!pace.Paused,"resume");
        pace.RecordLatency(TimeSpan.FromSeconds(2.99));Assert(!pace.SlowDisk,"short sample below stop threshold");
        pace.RecordLatency(TimeSpan.FromSeconds(3));Reject(()=>pace.Scan(default),"slow storage halts further operations");
        var adaptive=new WorkPace(16);
        adaptive.RecordLatency(TimeSpan.FromMilliseconds(499));
        Assert(!adaptive.Throttled && adaptive.EffectiveMiB==16,"normal storage uses the selected budget");
        adaptive.RecordLatency(TimeSpan.FromMilliseconds(500));
        Assert(adaptive.Throttled && adaptive.EffectiveMiB==2 && !adaptive.SlowDisk,"first slow sample reduces the byte budget");
        adaptive.RecordLatency(TimeSpan.FromMilliseconds(640));
        adaptive.RecordLatency(TimeSpan.FromMilliseconds(730));
        bool wrote=false;
        Reject(()=>adaptive.RunIo(()=>wrote=true,default),"three slow samples in thirty seconds trip the storage guard");
        Assert(!wrote && adaptive.SlowDisk,"no new write after repeated slow samples");
        long At(double seconds)=>(long)(seconds*System.Diagnostics.Stopwatch.Frequency);
        var isolated=new WorkPace(8);
        void Good(double begin,int n,double spacing)
        {
            for(int i=0;i<n;i++)isolated.RecordLatency(TimeSpan.FromMilliseconds(2),At(begin+i*spacing));
        }
        isolated.RecordLatency(TimeSpan.FromMilliseconds(510),At(0));
        Good(1,150,.1);
        Assert(isolated.EffectiveMiB==2,"a burst of fast reads cannot immediately undo throttling");
        Good(120,64,1);
        Assert(isolated.EffectiveMiB==2,"idle time cannot recover throughput without enough healthy samples");
        Good(184,64,.1);
        Assert(isolated.EffectiveMiB==4,"one stable minute and 128 samples recover one step");
        Good(191,160,.5);
        Assert(isolated.EffectiveMiB==8&&!isolated.Throttled,"a second stable interval restores the selected limit");
        isolated.RecordLatency(TimeSpan.FromMilliseconds(600),At(280));
        Assert(isolated.EffectiveMiB==2&&!isolated.SlowDisk,"a new slow sample immediately restores protective pacing");
        var sliding=new WorkPace();
        foreach(int second in new[]{0,28,31,34})sliding.RecordLatency(TimeSpan.FromMilliseconds(500),At(second));
        Assert(sliding.SlowDisk,"three slow samples across a former time window boundary still stop processing");
        for(int i=0;i<300;i++)sliding.RecordLatency(TimeSpan.Zero,At(40+i));
        Assert(sliding.SlowDisk,"a hard stop cannot auto-resume");
        Assert(Downloads.CheckpointBytes==64L*1024*1024,"sparse journal checkpoints");
        var now=DateTime.UtcNow;
        foreach(var eventId in new[]{508,510,533})
            Assert(StorageHealth.IsRecentSlowWrite(eventId,now.AddMinutes(-9),now,36,@"C:\Windows\system.db",[@"c:\app",@"D:\new"]),
                "recent slow write on a relevant drive: "+eventId);
        Assert(!StorageHealth.IsRecentSlowWrite(508,now.AddMinutes(-10),now,22,@"C:\test",[@"C:\app"]) &&
               !StorageHealth.IsRecentSlowWrite(533,now,now,36,@"E:\test",[@"C:\app"]) &&
               !StorageHealth.IsRecentSlowWrite(510,now,now,1,@"C:\test",[@"C:\app"]) &&
               !StorageHealth.IsRecentSlowWrite(1002,now,now,40,@"C:\test",[@"C:\app"]),
               "expired, unrelated, short or non-storage events do not block updates");
        foreach(var example in new[]{"../escape","folder/../../world","x:stream","CON.txt","world."})
            Reject(()=>Paths.Relative(example),"blocked path "+example);
        var options=ConfigMerge.Vanilla("key_jump:9\nlang:zh_CN\nlastServer:ignore","lang:en_US\n",["keys"]);
        Assert(options.Contains("key_jump:9")&&options.Contains("en_US")&&!options.Contains("ignore"),"key-only option merge");
        var cfg=ConfigMerge.Scalars("a {\n I:size=7\n B:on=true\n}","a {\n I:size=9\n B:on=false\n}","a {\n I:size=7\n B:on=false\n}",out int changes);
        Assert(changes==1&&cfg.Contains("I:size=9")&&cfg.Contains("B:on=true"),"three-way configuration");
        ConfigMerge.JsonSettings("{\"k\":false,\"a\":[1]}","{\"k\":true,\"a\":[4]}",null,out changes);
        Assert(changes==1,"JSON primitive settings");
        Assert(ModInventory.Conflicts(new("a.jar",["id"],"a",false),new("b.jar",["id"],"b",false)),"overlapping mod IDs");
        Assert(Choices.Recommended(Side.Client).Contains("worlds")&&!Choices.Recommended(Side.Client).Contains("archives"),"backup archives off by default");
        Assert(Choices.Recommended(Side.Server).Contains("world"),"server world selection");
        Assert(!Choices.IsConfig(Instances.VersionFile),"pack version is not an optional config");
        using var ms=new MemoryStream();
        using(var zip=new ZipArchive(ms,ZipArchiveMode.Create,true))
        {
            void Entry(string name,string body)
            {
                using var dst=zip.CreateEntry(name).Open();
                dst.Write(Encoding.UTF8.GetBytes(body));
            }
            Entry("instance.cfg","name=Fixture");
            Entry("mmc-pack.json","{\"lwjgl3\":true}");
            Entry(".minecraft/"+Instances.VersionFile,"S:ModPackVersion="+cp.Version);
            Entry(".minecraft/mods/small-example.jar","non-executable example");
        }
        ms.Position=0;
        using(var archive=new PackArchive(ms,cp))
        {
            archive.Process(null,null,default);
            Assert(archive.Count==4 && ms.Length<2048,"CRC of an in-memory fixture smaller than 2 KiB");
            Reject(()=>archive.Process(null,null,new CancellationToken(true)),"verification cancellation");
        }
        ms.Position=0;Reject(()=>{using var _=new PackArchive(ms,cp with{Side=Side.Server});},"in-memory archive for wrong side rejected");
        var data=ms.ToArray();
        using var handler=new Stub(data);
        using var client=new HttpClient(handler);
        // BaseDirectory is used for path validation only. This code never opens a file.
        var dl=new Downloads(client,AppContext.BaseDirectory);
        var remote=new RemoteInfo(data.Length,"\"fixture\"",true);
        using var sink=new MemoryStream();
        sink.Write(data.AsSpan(0,11));
        int received=0;
        await dl.Transfer(sink,cp,remote,11,n=>received+=n,default);
        Assert(handler.Calls==1&&handler.Start==11&&received==data.Length-11&&sink.ToArray().SequenceEqual(data),
            "one resumable GET, no parallel lanes or disk writes");
        try{await dl.Transfer(Stream.Null,cp,remote,0,_=>{},new CancellationToken(true));}
        catch(OperationCanceledException){ }
        Assert(handler.Calls==1,"no further requests after cancellation");
        Console.WriteLine($"PASS {count} in-memory checks");
    }
    sealed class Stub(byte[] bytes):HttpMessageHandler
    {
        public int Calls;
        public int Start;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
        {
            Calls++;
            var range=req.Headers.Range!.Ranges.Single();
            Start=(int)range.From!.Value;
            if(req.Headers.IfRange?.EntityTag?.Tag!="\"fixture\""||range.To!=bytes.Length-1)throw new InvalidDataException("bad range");
            var response=new HttpResponseMessage(HttpStatusCode.PartialContent){Content=new ByteArrayContent(bytes,Start,bytes.Length-Start)};
            response.Content.Headers.ContentRange=new ContentRangeHeaderValue(Start,bytes.Length-1,bytes.Length);
            return Task.FromResult(response);
        }
    }
}
