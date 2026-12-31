using System.IO.Compression;
using System.Text.RegularExpressions;

namespace Gtnh;

public record Choice(string Key, string Section, string Title, string Detail, bool Recommended, params string[] Paths);
public record ModChoice(string File, string[] Ids, string Family, bool Duplicate);
public record SourceDetails(string[] Worlds, string[] Configs, ModChoice[] Mods);
public static class Choices
{
    public static readonly Choice[] Client = [
        new("worlds","世界与记录","单人世界","saves 下的游戏世界，包含维度、任务、玩家和机器数据",true),
        new("bookmarks","世界与记录","NEI 书签与收藏","全局、单人和联机收藏，独立于世界选择",true,"saves/NEI"),
        new("maps","世界与记录","JourneyMap 地图与路标","保留探索记录与自定义图标",true,"journeymap/data","journeymap/icon"),
        new("veins","世界与记录","矿脉与节点","VisualProspecting 记录、TCNodeTracker 节点",true,"visualprospecting","TCNodeTracker"),
        new("utility","世界与记录","规划器与个人数据","GTNHPlanner、投影蓝图、植物魔法及个人模组数据",true,
            "gtnhplanner","blueprints","schematics","BotaniaVars.dat","LootBagStorage","betterquesting","ESM","pinin","localdata",
            "serverutilities/client","config/gtnhplanner.cfg","config/gtnhplanner-settings.properties","config/gtnhplanner-machine-picks.properties",
            "config/gtnhplanner-setting-memory.properties","config/gtnhterminal.cfg"),
        new("game","游戏与操作","画面、声音与语言","迁移 options.txt 个人选项，忽略最近连接地址",true,"optionsnf.txt","optionsof.txt"),
        new("keys","游戏与操作","按键绑定","含模组快捷键与修饰键，独立于画面设置",true,"knownkeys.txt"),
        new("servers","游戏与操作","多人服务器列表","服务器地址簿 servers.dat",true,"servers.dat"),
        new("launcher","游戏与操作","启动器偏好","保留 Prism / MultiMC 内存和窗口参数，Java 类型一致时沿用运行时",true),
        new("prefs","模组偏好","界面与地图配置","按同名键合并 NEI、GT、Waila、Angelica 等配置，保留新版字段",true,
            "config/NEI/client.cfg","config/GregTech/Client.cfg","config/GregTech/Goggles.cfg","config/Waila.cfg",
            "config/MouseTweaks.cfg","config/Schematica.cfg","config/gtnhlib-number-formatting.cfg","config/angelica-options.json",
            "config/angelica.cfg","config/ClientTweaks.cfg","journeymap/config"),
        new("defaults","模组偏好","整合包记住的其他偏好","交给新版 Default Configs 按官方许可清单在首次启动时恢复",true,"localconfig.cfg"),
        new("resources","资源与附件","资源包与启用顺序","补入自定义资源包、字体和材质，保留新版同名资源",true,
            "resourcepacks","texturepacks","fonts"),
        new("shaders","资源与附件","光影包","shaderpacks 文件夹",false,"shaderpacks"),
        new("shots","资源与附件","截图","screenshots 文件夹",false,"screenshots"),
        new("archives","资源与附件","历史备份与存档压缩包","backups 和 saves 下的压缩包，可能占用大量空间",false,"backups")
    ];
    public static readonly Choice[] Server = [
        new("world","世界与记录","服务器世界","读取 level-name，保留所有维度、玩家、任务、机器及 OpenComputers 数据",true),
        new("serverData","世界与记录","服务器附加数据","矿脉、蓝图、战利品和服务器侧模组数据",true,
            "visualprospecting","blueprints","LootBagStorage","ESM","fmusic_server","journeymap/data"),
        new("permissions","世界与记录","权限与名单","管理员、白名单、封禁记录及 ServerUtilities 的玩家与等级",true,
            "ops.json","whitelist.json","banned-players.json","banned-ips.json","serverutilities/server"),
        new("properties","服务器设置","服务器参数与图标","保留 server.properties 的端口、在线模式、难度等设置及图标",true,
            "server.properties","server-icon.png"),
        new("eula","服务器设置","已有的 EULA 文件","仅复制已有 eula.txt，绝不替你接受条款",true,"eula.txt"),
        new("su","服务器设置","ServerUtilities 配置","合并同名设置，保留新版的新增字段和注释",true,
            "serverutilities/serverutilities.cfg","serverutilities/aurora.cfg"),
        new("archives","资源与附件","历史备份","backups 文件夹，可能占用大量空间",false,"backups")
    ];
    public static Choice[] For(Side side) => side == Side.Client ? Client : Server;
    public static string[] Recommended(Side side) => For(side).Where(c=>c.Recommended).Select(c=>c.Key).ToArray();

    public static string[] Worlds(Installation source,UpdateControl? control=null,CancellationToken token=default)
    {
        if (source.Side != Side.Client) return [];
        var saves = Path.Combine(source.Game, "saves");
        if (!Directory.Exists(saves)) return [];
        Paths.Regular(saves);
        var result = new List<string>();
        foreach (var dir in Directory.EnumerateDirectories(saves))
        {
            control?.Check(token);
            Paths.Regular(dir);
            if (IsWorld(dir))
                result.Add(Path.GetFileName(dir));
        }
        return result.Order(Format.Names).ToArray();
    }

    internal static bool IsWorld(string folder) =>
        File.Exists(Path.Combine(folder,"level.dat")) || File.Exists(Path.Combine(folder,"level.dat_old"));

    public static bool IsConfig(string relative)
    {
        if (!relative.StartsWith("config/", StringComparison.OrdinalIgnoreCase)
            || Format.Names.Equals(relative, Instances.VersionFile)
            || Regex.IsMatch(relative, @"^config/(txloader|betterquesting|ztones|defaultconfigs|cofh/world|gtnewhorizons)/", RegexOptions.IgnoreCase))
            return false;
        return new[] {".cfg",".properties",".ini",".json",".conf"}.Contains(Path.GetExtension(relative), Format.Names);
    }
    public static IEnumerable<string> Configs(Installation source, UpdateControl? control=null,CancellationToken token=default)
    {
        var root = Path.Combine(source.Game,"config");
        var dirs = new Stack<string>();
        dirs.Push(root);
        while (dirs.TryPop(out var current))
        {
            control?.Check(token);
            Paths.Regular(current);
            foreach (var child in Directory.EnumerateDirectories(current))
            {
                if (new[] {"txloader","betterquesting","GTNewHorizons"}.Contains(Path.GetFileName(child), Format.Names)) continue;
                dirs.Push(child);
            }
            foreach (var file in Directory.EnumerateFiles(current))
            {
                control?.Check(token);
                var relative = Path.GetRelativePath(source.Game,file).Replace('\\','/');
                if (IsConfig(relative) && new FileInfo(file).Length <= 4 * 1024 * 1024)
                {
                    Paths.Regular(file);
                    yield return relative;
                }
            }
        }
    }
}

public static class ModInventory
{
    private static readonly Regex ModId = new("\"modid\"\\s*:\\s*\"([^\"\\r\\n]{1,100})\"", RegexOptions.IgnoreCase);
    private static readonly Regex Suffix = new(@"(?:[-_+ ](?:v?\d|rv\d|r\d|mc\d|build\d|beta\d|alpha\d)).*$", RegexOptions.IgnoreCase);
    public static string Family(string name) => Suffix.Replace(Path.GetFileNameWithoutExtension(name),"").ToLowerInvariant();

    public static string[] Ids(string jar)
    {
        try
        {
            using var zip = ZipFile.OpenRead(jar);
            var entry = zip.GetEntry("mcmod.info");
            if (entry is null || entry.Length > 512 * 1024) return [];
            using var reader = new StreamReader(entry.Open());
            var data = reader.ReadToEnd();
            return ModId.Matches(data).Select(m => m.Groups[1].Value.Trim())
                .Where(s => s.Length > 0 && !s.Contains('$') && !s.Contains('@')).Distinct(Format.Names).ToArray();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return []; }
    }
    public static ModChoice[] Read(string game,UpdateControl? taskControl=null,CancellationToken token=default,string[]? only=null)
    {
        var control=taskControl??new();
        var root = Path.Combine(game,"mods");
        Paths.Regular(root);
        var mods = Directory.EnumerateFiles(root,"*.jar").Where(path=>only==null||only.Contains(Path.GetFileName(path),Format.Names)).Select(path => {
            control.Check(token);
            Paths.Regular(path);
            var name = Path.GetFileName(path);
            string[] ids=Ids(path);
            return new ModChoice(name, ids, Family(name), false);
        }).OrderBy(m => m.File, Format.Names).ToArray();
        var families = mods.GroupBy(m=>m.Family,Format.Names).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(Format.Names);
        var ids = mods.SelectMany(m=>m.Ids).GroupBy(x=>x,Format.Names).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(Format.Names);
        return mods.Select(m=>m with {Duplicate=families.Contains(m.Family)||m.Ids.Any(ids.Contains)})
            .OrderByDescending(m=>m.Duplicate).ThenBy(m=>m.File,Format.Names).ToArray();
    }

    public static bool Conflicts(ModChoice a, ModChoice b) => Format.Names.Equals(a.Family,b.Family) || a.Ids.Intersect(b.Ids, Format.Names).Any();
}
