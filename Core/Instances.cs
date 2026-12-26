using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Gtnh;

public static class Instances
{
    public const string VersionFile = "config/GTNewHorizons/dreamcraft.cfg";
    private static readonly Regex PackVersion = new(@"^\s*S:ModPackVersion\s*=\s*([^\s#]+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
    public static string VersionFromText(string text) => PackVersion.Match(text).Groups[1].Value.Trim('"');
    internal static string Setting(string path, string key)
    {
        if (!File.Exists(path)) return "";
        Paths.Regular(path);
        foreach (var line in File.ReadLines(path))
        {
            var pair = line.Split('=', 2);
            if (pair.Length == 2 && Format.Names.Equals(pair[0].Trim(), key)) return pair[1].Trim().Trim('"');
        }
        return "";
    }

    public static string WorldName(string game)
    {
        var path = Path.Combine(game, "server.properties");
        if (!File.Exists(path)) return "world";
        Paths.Regular(path);
        // server.properties uses java.util.Properties escape rules, including UTF-16 \uXXXX.
        string? value = null;
        foreach (var line in File.ReadLines(path, Encoding.Latin1))
        {
            var m = Regex.Match(line, @"^\s*level-name(?:\s*[:=]\s*|\s+)(.*)$");
            if (m.Success) value = m.Groups[1].Value;
        }
        if (string.IsNullOrWhiteSpace(value)) return "world";
        value = Regex.Replace(value, @"\\(?:u([a-fA-F0-9]{4})|(.))", m =>
            m.Groups[1].Success ? ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber)).ToString() :
                m.Groups[2].Value switch { "n" => "\n", "r" => "\r", "t" => "\t", "f" => "\f", var s => s });
        var name = Paths.Relative(value);
        string[] protectedNames = ["config","mods","scripts","libraries","logs","serverutilities","backups",".minecraft","saves","journeymap","resourcepacks"];
        if (protectedNames.Contains(name.Split('/')[0], Format.Names)) throw new InvalidDataException("世界名与整合包保留目录冲突，请核对 level-name。");
        return name;
    }

    public static bool Busy(string game)
    {
        // A running Log4j writer denies a read-only shared handle on Windows. No process
        // is opened or signalled, and save/session files are never locked.
        foreach (var name in new[] { "logs/latest.log", "logs/fml-client-latest.log", "logs/fml-server-latest.log" })
        {
            var path = Path.Combine(game, name);
            if (!File.Exists(path)) continue;
            try { using var read = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }
        return false;
    }

    public static Installation Inspect(string path, Side side)
    {
        var root = Paths.Full(path);
        Paths.CheckParents(root);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"找不到{Format.SideName(side)}目录：{root}");
        string game = root;
        if (side == Side.Client)
        {
            if (new[] { ".minecraft", "minecraft" }.Contains(Path.GetFileName(root), Format.Names)
                && Directory.GetParent(root) is { } parent &&
                (File.Exists(Path.Combine(parent.FullName,"instance.cfg")) || File.Exists(Path.Combine(parent.FullName,"mmc-pack.json"))))
                root = parent.FullName;
            if (File.Exists(Path.Combine(root,"server.properties")) || File.Exists(Path.Combine(root,"minecraft_server.1.7.10.jar")))
                throw new InvalidDataException("这里是服务端，请选客户端的游戏目录。");
            game = File.Exists(Path.Combine(root,VersionFile)) ? root
                 : Path.Combine(root, Directory.Exists(Path.Combine(root, ".minecraft")) ? ".minecraft" : "minecraft");
        }
        else if (File.Exists(Path.Combine(root, "mmc-pack.json")) ||
                 !(File.Exists(Path.Combine(root, "server.properties")) || File.Exists(Path.Combine(root, "minecraft_server.1.7.10.jar"))
                 || Directory.EnumerateFiles(root, "startserver*").Any()))
            throw new InvalidDataException("请选择包含 server.properties 或启动脚本的 GTNH 服务端目录。");

        var versionPath = Path.Combine(game, VersionFile);
        if (!Directory.Exists(Path.Combine(game, "mods")) || !File.Exists(versionPath))
            throw new InvalidDataException("这里缺少 GTNH 的 mods 或 config/GTNewHorizons/dreamcraft.cfg。");
        Paths.CheckParents(Path.GetDirectoryName(versionPath)!);
        Paths.Regular(versionPath);
        Paths.Regular(Path.Combine(game, "mods"));
        var version = VersionFromText(File.ReadAllText(versionPath));
        if (!Regex.IsMatch(version, "^" + CatalogService.VersionPattern + "$", RegexOptions.IgnoreCase))
        {
            var changelog = Directory.EnumerateFiles(game, "changelog*to*.md")
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            var v = Regex.Match(Path.GetFileName(changelog) ?? "", @" to (" + CatalogService.VersionPattern + @")\.md$", RegexOptions.IgnoreCase);
            if (v.Success) version = v.Groups[1].Value;
        }
        var cfg = Path.Combine(root, "instance.cfg");
        var name = side == Side.Client ? Setting(cfg, "name") : "";
        if (name.Length == 0) name = Path.GetFileName(root);
        var modern = side == Side.Client ? Directory.Exists(Path.Combine(root, "patches"))
            || (game==root && Directory.EnumerateFiles(Path.Combine(game,"mods"),"lwjgl3ify*.jar").Any())
            || File.Exists(Path.Combine(root, "mmc-pack.json")) && File.ReadAllText(Path.Combine(root, "mmc-pack.json")).Contains("lwjgl3", StringComparison.OrdinalIgnoreCase)
            : File.Exists(Path.Combine(root, "java9args.txt")) || File.Exists(Path.Combine(root, "lwjgl3ify-forgePatches.jar"));
        var last = File.GetLastWriteTime(Path.Combine(game, "logs", "latest.log"));
        if (last.Year < 2000) last = File.GetLastWriteTime(versionPath);
        return new(side, root, game, name, version, modern ? JavaKind.Modern : JavaKind.Legacy, last, Busy(game),
            side == Side.Server ? WorldName(game) : null);
    }

    public static IEnumerable<(Side Side, string Root)> CommonRoots()
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var roots = new HashSet<string>(Format.Names);
        foreach (var launcher in new[] { "PrismLauncher", "MultiMC", "PolyMC" })
        {
            var dir = Path.Combine(roaming, launcher);
            roots.Add(Path.Combine(dir, "instances"));
            try
            {
                var path = Setting(Path.Combine(dir, launcher.ToLowerInvariant() + ".cfg"), "InstanceDir");
                if (path.Length > 0) roots.Add(Path.GetFullPath(path.Replace(@"\\", @"\"), dir));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException) { }
        }
        foreach (var root in roots)
        {
            yield return (Side.Client, root);
            if (Directory.GetParent(root) is { } parent) yield return (Side.Server, Path.Combine(parent.FullName, "servers"));
        }
    }

    public static Installation[] Discover(IEnumerable<(Side Side, string Root)> roots, IEnumerable<Target> remembered,CancellationToken token=default)
    {
        var result = new Dictionary<string, Installation>(Format.Names);
        var pace = new WorkPace();
        void Try(string folder, Side kind)
        {
            if (string.IsNullOrWhiteSpace(folder) || result.ContainsKey(folder)) return;
            pace.Scan(token);
            try
            {
                var install = Inspect(folder, kind);
                result.TryAdd(install.Root, install);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        foreach (var saved in remembered) Try(saved.Source, saved.Side);
        foreach (var (side, root) in roots.Distinct())
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                Paths.CheckParents(root);
                foreach (var child in Directory.EnumerateDirectories(root).Take(250))
                {
                    if (Path.GetFileName(child).StartsWith(".gtnh-stage-", StringComparison.OrdinalIgnoreCase)) continue;
                    Try(child, side);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
        return result.Values.OrderBy(x => x.Side).ThenByDescending(x => x.LastUsed).ToArray();
    }
}
