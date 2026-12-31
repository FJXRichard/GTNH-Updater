using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Gtnh;
using Verification;

// With no arguments the runner uses only memory. Its optional tiny synthetic
// fixture suite never accepts installation paths or starts external programs.
if (args.Length==0){await MemoryChecks.Verify();return;}
if (args is not ["--small-fixtures"]) throw new ArgumentException("Only synthetic checks are supported.");
int count=0;
void Check(bool ok,string text)
{
    if(!ok) throw new Exception("FAIL "+text);
    Console.WriteLine($"  {++count}. {text}");
}
void Reject(Action fn,string text)
{
    try { fn(); }
    catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
    { Check(true,text); return; }
    throw new Exception("Should reject "+text);
}
async Task RejectAsync(Func<Task> fn,string text)
{
    try { await fn(); }
    catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or ArgumentException or OperationCanceledException)
    { Check(true,text); return; }
    throw new Exception("Should reject "+text);
}
static string Read(string root,string relative)=>File.ReadAllText(Path.Combine(root,relative));
static bool Exists(string root,string relative)=>File.Exists(Path.Combine(root,relative));
static void Silent(ProgressInfo _){}
using var s = new Sandbox();
using var http = new HttpClient(new RejectAll());
var catalog = new CatalogService(http,s.Storage).Local();
var downloads = new Downloads(http,s.Cache);
var planner = new Planner(catalog,downloads);
var updater = new Updater(catalog,downloads);
var packs=catalog.Releases.Single(r=>r.Version=="2.9.3");
var cp=packs.Resolve(Side.Client,JavaKind.Modern);
var sp=packs.Resolve(Side.Server,JavaKind.Modern);
Task<Plan> Preview(params Target[] ts) => planner.Preview(new Request{Targets=ts,Version="2.9.3"},Silent,default);
var client=s.Target(Side.Client);
var server=s.Target(Side.Server);
string originalC=Sandbox.Fingerprint(s.Client), originalS=Sandbox.Fingerprint(s.Server);
void Unchanged(string scope)=>Check(Sandbox.Fingerprint(s.Client)==originalC && Sandbox.Fingerprint(s.Server)==originalS,scope+" • source tree hashes and timestamps unchanged");
void NoStage()=>Check(!Directory.EnumerateDirectories(s.Root,".gtnh-stage-*",SearchOption.AllDirectories).Any(),"no leftover staging directories");
void Validate(string path,Package p)
{
    using var file=File.OpenRead(path);
    using var zip=new PackArchive(file,p);
    zip.Process(null,null,default);
}
Console.WriteLine("Catalog and discovery");
Check(catalog.Offline && catalog.Releases.Length>=35,"bundled offline catalog");
Check(catalog.Choose(null,[(Side.Client,JavaKind.Modern),(Side.Server,JavaKind.Modern)]).Stable,"auto stable pair");
Check(!catalog.Choose("2.9.0-rc-1",[(Side.Client,JavaKind.Legacy)]).Stable,"manual release candidate");
Check(CatalogService.Compare("2.10.0","2.9.3")>0 && CatalogService.Compare("2.9.0-RC-2","2.9.0-beta-11")>0 && CatalogService.Compare("2.9.0","2.9.0-RC-2")>0,"numeric release/RC/beta ordering");
var stable=packs with {Version="2.9.4",Packages=[cp]};
var fake = new Catalog([stable,packs],"unit",DateTime.Now,false,null);
Check(fake.Choose(null,[(Side.Client,JavaKind.Modern),(Side.Server,JavaKind.Modern)]).Version=="2.9.3","skips incomplete release pairs");
Check(!CatalogService.Trusted(cp with{Url=cp.Url.Replace("downloads.","evil.")}) && !CatalogService.Trusted(cp with{Url=sp.Url}),"reject untrusted URL and wrong side");
var offline=await new CatalogService(http,s.Storage).Refresh(default);
Check(offline.Offline && offline.Warning!=null,"failed endpoints have a visible offline fallback");
var lookup = Instances.Discover(s.Roots,[]);
Check(lookup.Length==2 && lookup.All(i=>i.Java==JavaKind.Modern && i.Version=="2.9.2"),"auto discovery for Prism and server");
Check(Instances.Inspect(s.Game,Side.Client).Root==s.Client,".minecraft selection resolves launcher root");
var legacy=Path.Combine(s.Root,"Legacy");
Sandbox.Put(legacy,Instances.VersionFile,"S:ModPackVersion=2.9.2");
Sandbox.Put(legacy,"mods/pack.jar","jar");
Sandbox.Put(legacy,"patches/ordinary.json","{}");
Check(Instances.Inspect(legacy,Side.Client).Java==JavaKind.Legacy,"a patches folder alone does not imply Java 17");
var plain=Path.Combine(s.Root,"Standalone Game");
Sandbox.Put(plain,Instances.VersionFile,"S:ModPackVersion=2.9.2");
Sandbox.Put(plain,"mods/lwjgl3ify-1.0.jar","mod");
var rawGame=Instances.Inspect(plain,Side.Client);
Check(rawGame.Game==rawGame.Root && rawGame.Java==JavaKind.Modern,"manual independent game directory");
var imported=await Preview(client with{Source=plain,Groups=[]});
var library=Path.Combine(s.Root,"Custom Library");
Directory.CreateDirectory(library);
var directed=await new Planner(catalog,downloads,library).Preview(new(){Targets=[client with{Source=plain,Groups=[]}],Version="2.9.3"},Silent,default);
Check(Path.GetDirectoryName(directed.Sides[0].Destination)==library && !Paths.Overlap(plain,imported.Sides[0].Destination),
    "manual library takes priority over default sibling");
Check(Instances.WorldName(s.Server)=="Factory 世界","escaped Java world names");
Check(Choices.Worlds(lookup.Single(i=>i.Side==Side.Client)).Length==2,"world listing excludes NEI and backups");
var details=new SourceDetails([],Choices.Configs(lookup.Single(i=>i.Side==Side.Client)).ToArray(),ModInventory.Read(s.Game));
Check(details.Mods.Count(m=>m.Duplicate)==2,"duplicate mod families detected");
Check(!details.Configs.Contains(Instances.VersionFile),"version marker never selectable");
Reject(()=>Instances.Inspect(s.Server,Side.Client),"wrong instance type");

Console.WriteLine("Archive integrity and validation");
Validate(s.ClientFile,cp);Validate(s.ServerFile,sp);
Check(true,"standard ZIP layouts");
Reject(()=>Validate(s.ClientFile,sp),"reject wrong ZIP side");
Reject(()=>Validate(s.ClientFile,cp with{Version="2.9.2"}),"reject wrong embedded version");
Reject(()=>Validate(s.ClientFile,cp with{Java=JavaKind.Legacy}),"reject wrong Java generation");
foreach(var side in new[]{Side.Client,Side.Server})
{
    var file=Path.Combine(s.Root,"legacy.zip");
    Sandbox.Pack(file,side,modern:false,wrapped:true,minecraft:true);
    Validate(file,packs.Resolve(side,JavaKind.Legacy));
    Check(true,"Java 8 wrapped "+side);
}
string bad=Path.Combine(s.Root,"bad.zip");
foreach(var invalid in new[]{"../escape","x/../../escape","C:/escape","/tmp/secret","con.txt",@"C:\foo","data:other","space. ","config/X.jar."})
    Reject(()=>Paths.Relative(invalid),"block "+invalid);
Sandbox.Pack(bad,Side.Server,extra:(z,g)=>Sandbox.Entry(z,g+"../escape","x"));
Reject(()=>Validate(bad,sp),"ZIP traversal");
Sandbox.Pack(bad,Side.Server,extra:(z,g)=>{ var e=z.CreateEntry("bad"); e.ExternalAttributes=unchecked((int)0xA1FF0000); });
Reject(()=>Validate(bad,sp),"ZIP symlink");
Sandbox.Pack(bad,Side.Client,extra:(z,g)=>{Sandbox.Entry(z,g+"ru_Ru.lang","a"); Sandbox.Entry(z,g+"ru_RU.lang","a");});
Validate(bad,cp);Check(true,"case-only duplicate localization with identical content");
Sandbox.Pack(bad,Side.Client,extra:(z,g)=>{Sandbox.Entry(z,g+"ru_Ru.lang","a"); Sandbox.Entry(z,g+"ru_RU.lang","b");});
Reject(()=>Validate(bad,cp),"different case-folded duplicate content");
var corrupt=File.ReadAllBytes(s.ClientFile);
var pos=corrupt.AsSpan().IndexOf(new byte[]{80,75,1,2});
corrupt[pos+16]^=1;
File.WriteAllBytes(bad,corrupt);
Reject(()=>Validate(bad,cp),"incorrect ZIP CRC");
string oldCfg="general {\n a {\n  I:rate=7\n }\n b {\n  I:rate=4\n }\n S:list <\nold\n >\n}\n";
string newCfg="general {\n a {\n  I:rate=2\n }\n b {\n  I:rate=10\n }\n S:list <\nnew\n >\n}\n";
var merged=ConfigMerge.Scalars(oldCfg,newCfg,oldCfg.Replace("I:rate=7","I:rate=8"),out int fields);
Check(fields==1 && merged.Contains("rate=7") && merged.Contains("rate=10") && merged.Contains("new\n"),"three-way Forge merge respects categories, stock values and lists");
var json=ConfigMerge.JsonSettings("{\"a\":1,\"b\":false,\"c\":[2]}","// fresh\n{\"a\":\"1\",\"b\":true,\"c\":[3],\"d\":4}",null,out fields);
Check(fields==1 && json.Contains("// fresh") && json.Contains("false") && json.Contains("\"d\": 4"),"typed JSON scalar merge leaves arrays and comments");
var keyOnly=ConfigMerge.Vanilla(Read(s.Game,"options.txt"),"lang:en_US\n",["keys"]);
Check(keyOnly.Contains("key_jump:57") && keyOnly.Contains("keyModifier_jump:SHIFT") && keyOnly.Contains("en_US") && !keyOnly.Contains("resourcePacks")&&!keyOnly.Contains("lastServer"),"keybindings independent of video, addresses and packs");

Console.WriteLine("Read-only preview and refusal paths");
await RejectAsync(()=>Preview(client with{Destination=s.Client}),"destination equals input");
await RejectAsync(()=>Preview(client with{Destination=Path.Combine(s.Game,"saves","copy")}),"destination under saves");
await RejectAsync(()=>Preview(client with{Destination=s.Server}),"destination exists");
await RejectAsync(()=>Preview(client with{Destination=s.Cache}),"target coincides with download directory");
await RejectAsync(()=>new Planner(catalog,new Downloads(http,s.Game)).Preview(new(){Targets=[client]},Silent,default),"cache coincides with the source");
var archived=Path.Combine(s.Root,"other-world");
Sandbox.Put(archived,"level.dat_old","protected");
await RejectAsync(()=>Preview(client with{Destination=Path.Combine(archived,"new-output")}),"unrelated world with only level.dat_old is off limits");
await RejectAsync(()=>new Planner(catalog,new Downloads(http,Path.Combine(archived,"downloads"))).Preview(new(){Targets=[client]},Silent,default),
    "preview rejects cache under another world");
Check(!Directory.Exists(Path.Combine(archived,"downloads"))&&!Directory.Exists(s.Cache),"unsafe preview created no cache");
await RejectAsync(()=>Preview(client with{Destination=Path.Combine(s.Root,"new")},server with{Destination=Path.Combine(s.Root,"new")}),"both sides point at one destination");
await RejectAsync(()=>Preview(client with{Mods=["toolbox-2.2.0.jar","toolbox-2.2.1.jar"]}),"no duplicate extra mod versions");
await RejectAsync(()=>Preview(client with{Configs=[Instances.VersionFile]}),"cannot overwrite a pack identity");
await RejectAsync(()=>Preview(client with{BaselineZip=s.ClientFile}),"wrong version of old baseline");
await RejectAsync(()=>Preview(client with{Worlds=["missing"]}),"selected world disappeared");
await RejectAsync(()=>planner.Preview(new(){Version="2.8.4",Targets=[client]},Silent,default),"no world downgrade");
var only=await Preview(client with{Groups=["bookmarks"]});
Check(only.Sides.Single().Files.All(f=>f.Relative.StartsWith("saves/NEI")),"NEI standalone selection");
var selected=client with{Worlds=["测试世界"],Configs=["config/Example.cfg","config/Personal.json"],Mods=["toolbox-2.2.1.jar","CorePack-1.0.jar"],BaselineZip=s.Baseline};
var plan=await Preview(selected,server);
Check(plan.Sides[0].Worlds.SequenceEqual(new[]{"测试世界"}) && plan.Sides[1].Worlds.SequenceEqual(new[]{"Factory 世界"}) &&
    plan.Sides.All(x=>x.ExpandedBytes>0),"preview identifies actual worlds and local ZIP expanded sizes");
Check(plan.Sides.All(p=>!Directory.Exists(p.Destination) && p.FileCount>0 && p.MigrationBytes>0),"preview has exact sizes with no writes");
Check(!JsonSerializer.Serialize(plan,Format.Json).Contains("r.0.1.mca"),"preview payload never sends world file lists to the UI");
Unchanged("preview");
await RejectAsync(()=>updater.Execute(plan,false,Silent,default),"explicit stopped confirmation required");
using(var locked=File.Open(Path.Combine(s.Server,"logs","latest.log"),FileMode.Open,FileAccess.Write,FileShare.ReadWrite))
{
    Check(Instances.Busy(s.Server),"active writer detection");
    await RejectAsync(()=>updater.Execute(plan,true,Silent,default),"busy source blocked");
}
Directory.CreateDirectory(plan.Sides[0].Destination);
Sandbox.Put(plan.Sides[0].Destination,"keep","sentinel");
await RejectAsync(()=>updater.Execute(plan,true,Silent,default),"target created after preview");
Check(Read(plan.Sides[0].Destination,"keep")=="sentinel","existing data never overwritten");
plan=await Preview(selected,server);
using var cts=new CancellationTokenSource();
try
{
    await updater.Execute(plan,true,p=>{if(p.Side==Side.Server && p.Phase=="migrate")cts.Cancel();},cts.Token);
    throw new Exception("Expected cancellation while preparing the second side");
}
catch(OperationCanceledException ex) when(cts.IsCancellationRequested && ex.CancellationToken==cts.Token)
{
    Check(true,"cancel while preparing second side");
}
Check(plan.Sides.All(p=>!Directory.Exists(p.Destination)),"publish waits for both sides");
NoStage();Unchanged("cancellation");
var failed=await Preview(selected,server);
var oldWrite=File.GetLastWriteTimeUtc(s.ServerFile);
File.SetLastWriteTimeUtc(s.ServerFile,oldWrite.AddMinutes(-5));
await RejectAsync(()=>updater.Execute(failed,true,Silent,default),"server package changed since preview even if it still parses");
File.SetLastWriteTimeUtc(s.ServerFile,oldWrite);
File.WriteAllText(s.ServerFile,"invalid");
await RejectAsync(()=>updater.Execute(failed,true,Silent,default),"server archive damaged after preview");
Check(failed.Sides.All(p=>!Directory.Exists(p.Destination)),"no first-side partial publish");
NoStage();Unchanged("archive failure");
Sandbox.Pack(s.ServerFile,Side.Server);
plan=await Preview(selected,server);
Sandbox.Put(s.Game,"saves/测试世界/new.dat","external change");
await RejectAsync(()=>updater.Execute(plan,true,Silent,default),"source changed after preview");
File.Delete(Path.Combine(s.Game,"saves/测试世界/new.dat"));
Unchanged("external simulated change");

Console.WriteLine("Full paired update using synthetic data");
var result=await updater.Execute(plan,true,Silent,default);
var cc=result.Targets.Single(r=>r.Side==Side.Client);
var cs=result.Targets.Single(r=>r.Side==Side.Server);
var dst=Path.Combine(cc.Destination,".minecraft");
Check(result.Status=="ok" && result.Targets.Length==2,"paired output committed");
Check(cc.Installed?.Root==cc.Destination && cc.Installed.Game==dst && cs.Installed?.Game==cs.Destination,
    "worker supplies correctly rebased instance metadata with no UI rescan");
Check(Instances.Inspect(cc.Destination,Side.Client).Version=="2.9.3" && Instances.Inspect(cs.Destination,Side.Server).Version=="2.9.3","new pack markers retained");
Check(Read(dst,"saves/测试世界/DIM7/region/r.0.1.mca")=="region" && !Exists(dst,"saves/创造/level.dat")&&!Exists(dst,"saves/测试世界/session.lock"),"world subset and no stale lock");
Check(!Exists(dst,"saves/archive.zip")&&!Exists(dst,"logs/latest.log")&&!Exists(dst,"crash-reports/test.txt")&&!Exists(cs.Destination,"backups/snapshot.zip"),"skip logs, archives, crash reports and backup trees");
Check(Exists(dst,"saves/NEI/global/bookmarks.ini")&&!Exists(dst,"saves/NEI/global/favorites.ini.backup-123"),"NEI records without histories");
var launcher=Read(cc.Destination,"instance.cfg");
Check(launcher.Contains("MaxMemAlloc=12000") && !launcher.Contains("old-uuid") && !launcher.Contains("bad.exe"),"launcher preferences without commands or duplicate UUID");
Check(Read(dst,"config/Example.cfg").Contains("newDefault=2") && Read(dst,"config/Example.cfg").Contains("keep=true") && Exists(dst,"config/Personal.json"),"three-way baseline and extra config selection");
Check(Read(dst,"localconfig.cfg").Trim()=="Power.cfg/general/I:size=123","Default Configs filtered by new rules");
Check(Read(dst,"config/NEI/client.cfg").Contains("theme=dark") && Read(dst,"config/NEI/client.cfg").Contains("added=1"),"new NEI schema preserved");
Check(Read(dst,"journeymap/config/5.2/journeymap.minimap.config").Contains("35") && Exists(dst,"journeymap/data/mp/Server/waypoints/home.json"),"JourneyMap preferences and data");
Check(Read(dst,"resourcepacks/original.zip")=="fresh official" && Exists(dst,"resourcepacks/my pack.zip"),"resources fill gaps without replacing new files");
Check(!Exists(dst,"mods/CorePack-1.0.jar") && Exists(dst,"mods/toolbox-2.2.1.jar") && !Exists(dst,"mods/toolbox-2.2.0.jar"),"mod conflicts skipped, only explicit extras copied");
Check(Read(cs.Destination,"server.properties").Contains("port=25666") && Read(cs.Destination,"server.properties").Contains("2.9.3"),"preserve server settings and update stock MOTD");
Check(Exists(cs.Destination,"Factory 世界/opencomputers/drive/example.lua") && !Exists(cs.Destination,"Factory 世界/session.lock"),"custom server level name, OC and no stale lock");
Check(Read(cs.Destination,"Factory 世界/opencomputers/drive/session.lock")=="user file","only the world root's session lock is skipped");
Check(Read(cs.Destination,"ops.json").Contains("tester") && Read(cs.Destination,"eula.txt")=="eula=false" && Read(cs.Destination,"startserver-java9.bat")=="new command","player lists, EULA unchanged, fresh launch scripts");
Check(File.Exists(s.ClientFile)&&File.Exists(s.ServerFile),"user-provided ZIPs preserved");
// Deliberately non-executable markers. Only inspect ProcessStartInfo, never start a process.
var portable=Path.Combine(s.Root,"启动器 Portable");
Sandbox.Put(portable,"prismlauncher.exe","synthetic marker");
Sandbox.Put(portable,"prismlauncher.cfg","[General]\nInstanceDir=../instances\n");
var prism=Launcher.Resolve(Path.Combine(portable,"prismlauncher.exe"),s.Root);
Check(prism.Connected && prism.Automatic && prism.DataRoot==portable &&
    prism.InstanceRoot==Path.GetDirectoryName(cc.Destination),"portable Prism resolves its relative instance library");
var command=Launcher.Command(prism,cc.Destination);
Check(!command.UseShellExecute && command.FileName==prism.Exe &&
    command.ArgumentList.SequenceEqual(new[]{"--dir",portable,"--launch",Path.GetFileName(cc.Destination)}),
    "Prism uses the exact new folder ID as one argument, with no world or server");
Check(Launcher.Command(prism).ArgumentList.SequenceEqual(new[]{"--dir",portable}),"opening Prism alone selects no instance");
Reject(()=>Launcher.Command(prism,cs.Destination),"reject server outside the launcher's library");
var custom=Path.Combine(s.Root,"Manual Data");
Sandbox.Put(custom,"prismlauncher.cfg","InstanceDir=../instances\n");
var manual=Launcher.Resolve(prism.Exe,s.Root,custom,false);
Check(!manual.Automatic && Launcher.Command(manual,cc.Destination).ArgumentList[1]==custom,"manual Prism data directory override");
Sandbox.Put(custom,"prismlauncher.cfg","InstanceDir=../elsewhere\n");
Reject(()=>Launcher.Command(manual,cc.Destination),"a changed library must be rechecked before launch");
Sandbox.Put(portable,"alternative.exe","synthetic marker");
var other=Launcher.Resolve(Path.Combine(portable,"alternative.exe"),s.Root,"",false);
Check(Launcher.Command(other).ArgumentList.Count==0,"unrecognized executable receives no launch arguments");
Reject(()=>Launcher.Command(other,cc.Destination),"unrecognized launchers cannot start an instance directly");
File.WriteAllText(Path.Combine(dst,"saves/测试世界/level.dat"),"simulate later use");
Unchanged("new-world independence");
var standalone=await Preview(server with{Groups=["world"]});
var stand=await updater.Execute(standalone,true,Silent,default);
Check(Instances.WorldName(stand.Targets[0].Destination)=="Factory 世界" && Read(stand.Targets[0].Destination,"server.properties").Contains("25565"),"world setting follows world when other parameters disabled");
s.Storage.Record(result);s.Storage.Record(stand);
Check(s.Storage.History().Length==1 && s.Storage.History()[0].Targets.Length==1,"only one operation record");
NoStage();
await NetworkTests.Run(s,catalog,Check,RejectAsync);
await VerifyWorldSelection();
Console.WriteLine($"PASS {count} checks");

async Task VerifyWorldSelection()
{
    using var box=new Sandbox();
    var source=box.Target(Side.Server);
    var player=box.Target(Side.Client);
    Sandbox.Put(box.Server,"server.properties","level-name=blueprints/Real\\\n    World\nserver-port=23456");
    Sandbox.Put(box.Server,"blueprints/keep.txt","template");
    Sandbox.Put(box.Server,"blueprints/RealWorld/level.dat_old","nested level");
    Sandbox.Put(box.Server,"blueprints/RealWorld/session.lock","lock");
    Sandbox.Put(box.Server,"blueprints/RealWorld/logs/payload.old","world data");
    Sandbox.Put(box.Game,"saves/NEI/level.dat","an actual world");
    Sandbox.Put(box.Game,"saves/NEI/session.lock","lock");
    string originalServer=Sandbox.Fingerprint(box.Server), originalClient=Sandbox.Fingerprint(box.Client);
    var excluded=await Preview(source with{Groups=["serverData"]},player with{Groups=["bookmarks"]});
    var first=await updater.Execute(excluded,true,Silent,default);
    Check(Read(first.Targets[0].Destination,"blueprints/keep.txt")=="template" &&
        !Directory.Exists(Path.Combine(first.Targets[0].Destination,"blueprints/RealWorld")),
        "server data cannot silently select a nested world");
    Check(!Directory.Exists(Path.Combine(first.Targets[1].Destination,".minecraft/saves/NEI")),
        "bookmarks alone cannot select a real world named NEI");
    var included=await Preview(source,player with{Worlds=["NEI"]});
    var second=await updater.Execute(included,true,Silent,default);
    var serverOut=second.Targets[0].Destination;
    var clientOut=second.Targets[1].Destination;
    Check(Instances.WorldName(serverOut)=="blueprints/RealWorld" && Read(serverOut,"blueprints/RealWorld/logs/payload.old")=="world data" &&
        !Exists(serverOut,"blueprints/RealWorld/session.lock"),"nested server world copied exactly once with world rules");
    Check(Read(clientOut,".minecraft/saves/NEI/level.dat")=="an actual world" &&
        !Exists(clientOut,".minecraft/saves/NEI/session.lock"),"a real world named NEI follows world selection");
    Check(Sandbox.Fingerprint(box.Server)==originalServer && Sandbox.Fingerprint(box.Client)==originalClient,
        "unusual world names leave both source instances untouched");
    Sandbox.Put(box.Game,Instances.VersionFile,"S:ModPackVersion=2.9.2-experimental");
    Sandbox.Put(box.Game,"changelog from 2.9.1 to 2.9.2.md","old changelog");
    await RejectAsync(()=>Preview(player),"unknown source builds cannot use an old changelog to permit world migration");
}

internal sealed class RejectAll : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => throw new HttpRequestException("No network is allowed in fixture tests");
}
