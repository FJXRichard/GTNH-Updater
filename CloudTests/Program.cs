using Gtnh;
using Verification;

// This executable is not part of the desktop application or the local test suite.
// No input paths, download URLs, launchers or game processes are accepted.
static string? Env(string name) => Environment.GetEnvironmentVariable(name);
if (args.Length != 0 || !OperatingSystem.IsWindows() || Env("GITHUB_ACTIONS") != "true"
    || Env("GITHUB_EVENT_NAME") != "workflow_dispatch" || Env("GTNH_TEST_HOST") != "github-hosted"
    || Env("RUNNER_TEMP") is not string temp || !Format.Names.Equals(Paths.Full(temp), Paths.Full(Path.GetTempPath())))
    throw new InvalidOperationException("Use the manual Windows cloud test on a GitHub-hosted runner.");

var java = Env("GTNH_TEST_PACKS") switch {
    "modern" => JavaKind.Modern, "java8" => JavaKind.Legacy,
    _ => throw new InvalidOperationException("Select a package type in the workflow.")
};
int count=0;
void Check(bool condition, string label)
{
    if(!condition) throw new InvalidDataException("FAIL " + label);
    Console.WriteLine($"OK {++count}. {label}");
}
// A complete pair can take over an hour when running at the protective 2 MiB/s
// ceiling. This outer deadline applies only to the disposable runner.
using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(115));
using var box = new Sandbox();
using var http = CatalogService.CreateClient();
var token = stop.Token;
var clientBefore = Sandbox.Fingerprint(box.Client);
var serverBefore = Sandbox.Fingerprint(box.Server);
var catalog = await new CatalogService(http, box.Storage).Refresh(token);
Check(!catalog.Offline, "live release list from the official website or GitHub");
var downloads = new Downloads(http, box.Cache);
var targets = box.Both().Targets.Select(t => t with {
    LocalZip = "", Java = java, Worlds = t.Side == Side.Client ? ["测试世界"] : null
}).ToArray();
string last = "";
int reportedLimit=0;
void Report(ProgressInfo p)
{
    var current=downloads.Pace.EffectiveMiB;
    if(current!=reportedLimit)
    {
        Console.WriteLine($"I/O budget {current} MiB/s during {p.Side} {p.Phase}");
        reportedLimit=current;
    }
    var phase = $"{p.Side} {p.Phase}" + (p.Total>0 ? $" {p.Current*10/p.Total*10}%" : "");
    if(last!=phase) Console.WriteLine(last=phase);
}
var plan = await new Planner(catalog,downloads).Preview(new Request{Targets=targets},Report,token);
Check(plan.Stable && plan.Sides.Length==2 && plan.Sides.All(p=>!p.Local && p.Package.Java==java &&
    CatalogService.Trusted(p.Package) && Paths.Inside(p.Destination,box.Root) && !Directory.Exists(p.Destination)),
    $"matched {plan.Version} {java} official client and server, outputs isolated");
foreach (var side in plan.Sides)
    Console.WriteLine($"{side.Package.FileName} ({side.DownloadBytes} bytes expected)");

var result = await new Updater(catalog,downloads).Execute(plan,true,Report,token);
Check(result.Status=="ok" && result.Targets.Length==2,"paired install completed");
foreach (var target in result.Targets)
{
    var side = target.Side;
    var instance = Instances.Inspect(target.Destination,side);
    Check(instance.Version==plan.Version && instance.Java==java && target.Sha256.Length==64,
        $"{side} version, Java type and archive SHA-256");
    int jars = Directory.EnumerateFiles(Path.Combine(instance.Game,"mods"),"*.jar").Count();
    Check(jars>0,$"{side} contains {jars} mod JARs");
    var world = Path.Combine(instance.Game,side==Side.Client ? "saves/测试世界" : "Factory 世界");
    string Read(string file) => File.ReadAllText(Path.Combine(world,file));
    Check(Read("level.dat")== (side==Side.Client?"synthetic world":"server world") &&
          !File.Exists(Path.Combine(world,"session.lock")), $"{side} selected world and no stale lock");
    if(side==Side.Client)
    {
        Check(Read("DIM7/region/r.0.1.mca")=="region" &&
            !Directory.Exists(Path.Combine(instance.Game,"saves/创造")), "only the selected world was copied");
        Check(File.ReadAllText(Path.Combine(instance.Game,"options.txt")).Contains("key_jump:57") &&
            File.Exists(Path.Combine(instance.Game,"saves/NEI/global/bookmarks.ini")), "client keys and NEI bookmarks");
    }
    else
    {
        Check(instance.World=="Factory 世界" && Read("opencomputers/drive/example.lua")=="data" &&
            File.ReadAllText(Path.Combine(instance.Game,"server.properties")).Contains("server-port=25666"),
            "server Unicode world name, OpenComputers data and custom port");
    }
    // Writes target only the newly created, synthetic world in this disposable VM.
    File.WriteAllText(Path.Combine(world,"level.dat"),"new progress");
}
Check(Sandbox.Fingerprint(box.Client)==clientBefore && Sandbox.Fingerprint(box.Server)==serverBefore,
    "source contents and timestamps unchanged after writing both new copies");
Check(!Directory.EnumerateFileSystemEntries(box.Cache).Any(), "temporary archives and receipts removed");
Check(box.Roots.All(pair=>!Directory.EnumerateDirectories(pair.Item2,".gtnh-stage-*").Any()), "no leftover staging directories");
Console.WriteLine($"PASS {count} cloud checks for GTNH {plan.Version} {java}");
