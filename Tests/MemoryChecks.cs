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
        Assert(!CatalogService.KnownVersion("2.9.3-nightly") && !CatalogService.KnownVersion("2.9") &&
            CatalogService.KnownVersion("2.9.3-rc-2"),"a version prefix alone cannot authorize world migration");
        Assert(ServerProperties.World("level-name=Old\nmotd=Text\\\n level-name=Ignored\n")=="Old",
            "fake world name in a continued MOTD is ignored");
        Assert(ServerProperties.World("#level-name=ignored\n level-name: One\nlevel\\u002dname \t= New\\\r\n  \\ World\\u4e16")=="New World世",
            "logical properties use the last escaped key and its continued value");
        Assert(ServerProperties.World("level-name=Build\\\\\nother=1")=="Build\\",
            "an even number of trailing escapes does not start a continuation");
        Reject(()=>ServerProperties.World("level-name=world\\u12ZZ"),"refuse malformed world escapes");
        var propertyText=ServerProperties.Rewrite("level-name=Old\\\n  World\nmotd=Hi\\\n  level-name=not-a-key\n", "工厂 1",null,"2.9.3");
        Assert(ServerProperties.World(propertyText)=="工厂 1" && !propertyText.Contains("  World") &&
            propertyText.Contains("level-name=not-a-key"),"update the whole logical entry and preserve unrelated lines");
        var cp=top.Resolve(Side.Client,JavaKind.Modern);
        Assert(!CatalogService.Trusted(cp with{Url=cp.Url.Replace("downloads.","other.")}),"unexpected host rejected");
        Assert(!CatalogService.Trusted(cp with{Side=Side.Server}),"wrong package type rejected");
        Assert(!new UserSettings().AutoScan,"automatic scanning disabled by default");
        var previous=System.Text.Json.JsonSerializer.Deserialize<UserSettings>(
            "{\"theme\":\"dark\",\"paceMiB\":4,\"autoScan\":true}",Format.Json)!;
        Assert(previous.Theme=="dark" && previous.AutoScan &&
            !System.Text.Json.JsonSerializer.Serialize(previous,Format.Json).Contains("paceMiB"),
            "earlier preferences load without persisting the removed limit");
        var control=new UpdateControl();
        control.Pause(true);Assert(control.Paused,"pause latch");
        Reject(()=>control.Check(new CancellationToken(true)),"cancellation wins over pause");
        control.Pause(false);control.Check(default);Assert(!control.Paused,"resume");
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
