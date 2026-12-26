using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Gtnh;

namespace Verification;

public sealed class Sandbox : IDisposable
{
    public string Root { get; }
    public string Client => Path.Combine(Root, "instances", "GTNH Client 2.9.2");
    public string Server => Path.Combine(Root, "servers", "GTNH-2.9.2");
    public string Game => Path.Combine(Client, ".minecraft");
    public string Cache => Storage.DefaultCache;
    public AppStorage Storage { get; }
    public string ClientFile => Path.Combine(Root, "client.zip");
    public string ServerFile => Path.Combine(Root, "server.zip");
    public string Baseline => Path.Combine(Root,"old.zip");
    public IEnumerable<(Side,string)> Roots => [(Side.Client, Path.GetDirectoryName(Client)!), (Side.Server, Path.GetDirectoryName(Server)!)];

    public Sandbox()
    {
        Root = Path.Combine(Path.GetTempPath(), "GTNH-Updater-Test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Storage = new(Path.Combine(Root,"AppData"));
        foreach (var dir in new[] {Game,Server})
        {
            Put(dir,Instances.VersionFile,"modpack {\n S:ModPackVersion=2.9.2\n}\n");
            Put(dir,"mods/CorePack-1.0.jar","synthetic jar");
            Put(dir,"mods/toolbox-2.2.0.jar","old");
            Put(dir,"mods/toolbox-2.2.1.jar","new");
            Put(dir,"config/Example.cfg","a {\n    B:keep=true\n    I:newDefault=1\n}\n");
            Put(dir,"logs/latest.log","do not migrate");
            Put(dir,"backups/snapshot.zip","do not migrate");
            Put(dir,"crash-reports/test.txt","skip");
        }
        Put(Client,"instance.cfg","[General]\nname=GTNH Client 2.9.2\nMinMemAlloc=512\nMaxMemAlloc=12000\nOverrideMemory=true\nOverrideJavaLocation=true\nJavaPath=test.exe\nPreLaunchCommand=bad.exe\nuuid=old-uuid\n");
        Put(Client,"mmc-pack.json","{\"lwjgl3\":true}");
        Put(Game,"options.txt","lang:zh_CN\nmusic:0.3\nkey_jump:57\nkeyModifier_jump:SHIFT\nresourcePacks:[\"my pack.zip\"]\nlastServer:never-copy\n");
        Put(Game,"knownkeys.txt","jump\n");
        Put(Game,"servers.dat","address-book");
        Put(Game,"config/NEI/client.cfg","window\n{\n    theme=dark\n}\n");
        Put(Game,"config/Personal.json","{\"n\":1}");
        Put(Game,"config/Waila.cfg","view {\n B:enabled=true\n}\n");
        Put(Game,"localconfig.cfg","Waila.cfg/view/B:enabled=true\nExample.cfg/a/B:keep=true\nPower.cfg/general/I:size=123\nUnknown.cfg/a/B:x=false\n");
        Put(Game,"journeymap/config/5.2/journeymap.minimap.config","// Old\n{\"size\":35,\"old\":true}");
        Put(Game,"journeymap/data/mp/Server/waypoints/home.json","waypoint");
        Put(Game,"visualprospecting/client/ore.bin","ore");
        Put(Game,"saves/测试世界/level.dat","synthetic world");
        Put(Game,"saves/测试世界/session.lock","skip");
        Put(Game,"saves/测试世界/DIM7/region/r.0.1.mca","region");
        Put(Game,"saves/创造/level.dat","second world");
        Put(Game,"saves/NEI/global/bookmarks.ini","bookmark");
        Put(Game,"saves/NEI/global/favorites.ini.backup-123","skip");
        Put(Game,"saves/archive.zip","do not copy");
        Put(Game,"resourcepacks/my pack.zip","custom resource");
        Put(Game,"resourcepacks/original.zip","old official");
        Put(Game,"shaderpacks/my shader.zip","shader");
        Put(Game,"screenshots/1.png","screen");
        Put(Server,"minecraft_server.1.7.10.jar","jar");
        Put(Server,"java9args.txt","modern");
        Put(Server,"server.properties","level-name=Factory\\u0020\\u4e16\\u754c\nserver-port=25666\nmotd=GT:New Horizons 2.9.2\n");
        Put(Server,"Factory 世界/level.dat","server world");
        Put(Server,"Factory 世界/opencomputers/drive/example.lua","data");
        Put(Server,"Factory 世界/opencomputers/drive/session.lock","user file");
        Put(Server,"Factory 世界/DIM-1/region/r.-1.0.mca","server region");
        Put(Server,"Factory 世界/session.lock","skip");
        Put(Server,"eula.txt","eula=false");
        Put(Server,"ops.json","[\"tester\"]");
        Put(Server,"whitelist.json","[]");
        Put(Server,"serverutilities/server/ranks.txt","rank");
        Put(Server,"startserver-java9.bat","old command");
        Pack(ClientFile,Side.Client);
        Pack(ServerFile,Side.Server);
        Pack(Baseline,Side.Client,"2.9.2");
    }

    public static void Put(string root,string relative,string value)
    {
        var path=Path.Combine(root,relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,value);
    }

    public static void Pack(string path, Side side, string version="2.9.3",bool modern=true,
        Action<ZipArchive,string>? extra=null,bool wrapped=false,bool minecraft=false)
    {
        using var file=File.Create(path);
        using var zip=new ZipArchive(file,ZipArchiveMode.Create);
        string dir=wrapped || side==Side.Client ? "GT New Horizons "+version+"/" : "";
        string game=dir+(side==Side.Client ? (minecraft?"minecraft/":".minecraft/") : "");
        void Put(string name,string value)=>Entry(zip,game+name,value);
        Put(Instances.VersionFile,"pack {\n S:ModPackVersion="+version+"\n}\n");
        Put("mods/CorePack-2.0.jar","new official mod");
        Put("config/Example.cfg","# target comment\na {\n    B:keep=false\n    I:newDefault="+(version=="2.9.2"?"1":"2")+"\n    I:new=5\n}\n");
        if(side==Side.Client)
        {
            Entry(zip,dir+"instance.cfg","InstanceType=OneSix\nname=GTNH "+version+"\nOverrideMemory=false\n");
            Entry(zip,dir+"mmc-pack.json",modern?"{\"components\":[\"lwjgl3\"]}":"{\"components\":[]}");
            if(modern)Entry(zip,dir+"patches/lwjgl3.json","{}");
            Put("config/defaultoptions.txt","lang:en_US\nkey_jump:34\nnewSetting:true\n");
            Put("config/NEI/client.cfg","window\n{\n    theme=light\n    added=1\n}\n");
            Put("config/Waila.cfg","view {\n B:enabled=false\n}\n");
            Put("config/Power.cfg","general {\n I:size=10\n}");
            Put("config/localconfig.txt","Example.cfg/a/*\nWaila.cfg/view/*\nPower.cfg/general/*\n");
            Put("config/modpack-update","restore allowed keys");
            Put("journeymap/config/5.2/journeymap.minimap.config","// New\n{\"size\":40,\"new\":true}");
            Put("resourcepacks/original.zip","fresh official");
        }
        else
        {
            Put("minecraft_server.1.7.10.jar","official");
            if (modern)Put("java9args.txt","new java");
            Put(modern ? "startserver-java9.bat" : "startserver.bat","new command");
            Put("server.properties","level-name=World\nserver-port=25565\nmotd=GT:New Horizons "+version);
            Put("ops.json","[]");
            Put("eula.txt","eula=false");
        }
        extra?.Invoke(zip,game);
    }
    public static void Entry(ZipArchive zip,string name,string text)
    {
        using var output=zip.CreateEntry(name).Open();
        output.Write(Encoding.UTF8.GetBytes(text));
    }
    public Target Target(Side side) => new() {
        Side=side,Source=side==Side.Client ? Client : Server,LocalZip=side==Side.Client ? ClientFile : ServerFile, Groups=Choices.Recommended(side)
    };
    public Request Both()=>new(){ Targets=[Target(Side.Client),Target(Side.Server)] };
    public static string Fingerprint(string source)
    {
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(var path in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories).Order())
        {
            digest.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(source,path)+":"+File.GetLastWriteTimeUtc(path).Ticks));
            digest.AppendData(File.ReadAllBytes(path));
        }
        return Convert.ToHexString(digest.GetHashAndReset());
    }

    public void Dispose()
    {
        if (!Path.GetFileName(Root).StartsWith("GTNH-Updater-Test-")) return;
        if (Directory.Exists(Root)) { Paths.Regular(Root); Directory.Delete(Root,true); }
    }
}
