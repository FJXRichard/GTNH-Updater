using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gtnh;

public enum Side { Client, Server }
public enum JavaKind { Auto, Modern, Legacy }

public sealed record Installation(Side Side, string Root, string Game, string Name, string Version,
    JavaKind Java, DateTime LastUsed, bool Busy, string? World = null);

public sealed record Target
{
    public Side Side { get; init; }
    public bool Enabled { get; init; } = true;
    public string Source { get; init; } = "";
    public string Destination { get; init; } = "";
    public JavaKind Java { get; init; }
    public string LocalZip { get; init; } = "";
    public string BaselineZip { get; init; } = "";
    public string[] Groups { get; init; } = [];
    public string[] Mods { get; init; } = [];
    public string[] Configs { get; init; } = [];
    public string[]? Worlds { get; init; }
}

public sealed record Request
{
    public string Version { get; init; } = "";
    public Target[] Targets { get; init; } = [];
}

public sealed record UserSettings
{
    public string LauncherExe { get; init; } = "";
    public string LauncherData { get; init; } = "";
    public bool LauncherOff { get; init; }
    public string ClientLibrary { get; init; } = "";
    public string ServerLibrary { get; init; } = "";
    public string Theme { get; init; } = "system";
    public string Cache { get; init; } = "";
    public bool CheckOnLaunch { get; init; } = true;
    public int PaceMiB { get; init; } = 8;
    public bool AutoScan { get; init; }
    public bool SidebarCollapsed { get; init; }
    public Target[] Saved { get; init; } = [];
}

public sealed record ProgressInfo(string Phase, string Text, Side? Side = null,
    long Current = 0, long Total = 0, double Rate = 0, double Fraction = 0);

public sealed record Package(Side Side, JavaKind Java, string Version, string Url)
{
    public string FileName => Path.GetFileName(new Uri(Url).LocalPath);
    [JsonIgnore] public string Label => Side == Side.Client ? "客户端" : "服务端";
}

public sealed record PackageFile(Package Package, string Path, string Sha256, long Bytes, bool FromCache);

public sealed record CompletedTarget(Side Side, string Source, string Destination, string From,
    string To, long Files, long Bytes, string Archive, string Sha256, string[] Groups, string[] Notes)
{
    // Reuse the worker's validation result instead of re-reading the output on the UI thread.
    [JsonIgnore] public Installation? Installed {get;init;}
}

public sealed record HistoryEntry(DateTime Time, string Kind, string Status, string Version,
    CompletedTarget[] Targets, string Message, string[]? Paths = null);

public static class Format
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, false) },
        WriteIndented = false
    };
    public static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    public static string SideName(Side side) => side == Side.Client ? "客户端" : "服务端";
    public static string Bytes(long length)
    {
        var size = (double)length;
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        var index = 0;
        while (size >= 1024 && index < units.Length - 1) { size /= 1024; index++; }
        return $"{size:0.#} {units[index]}";
    }
    public static string Error(Exception e) => e switch {
        OperationCanceledException => "操作已取消。",
        UnauthorizedAccessException => $"没有读写权限，请检查文件占用和文件夹权限。{e.Message}",
        IOException when e.HResult == unchecked((int)0x80070070) => "磁盘空间不足，请更换目标或缓存目录。",
        HttpRequestException => $"无法连接下载源，请检查网络后重试。{e.Message}",
        _ => e.Message
    };
}

public sealed class AppStorage(string home)
{
    public string Home { get; } = Path.GetFullPath(home);
    public string DefaultCache => Path.Combine(Home, "packages");
    public string Catalog => Path.Combine(Home, "versions.json");
    public string Cache(UserSettings settings) =>
        string.IsNullOrWhiteSpace(settings.Cache) ? DefaultCache : Path.GetFullPath(settings.Cache);
    public static AppStorage Local() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GTNH-Updater"));

    public static T? Read<T>(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file), Format.Json) : default; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return default; }
    }

    public static void Write(string file, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, content); File.Move(temp, file, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public static void WriteJson<T>(string path, T value) => Write(path, JsonSerializer.Serialize(value, Format.Json));
    public UserSettings Settings()
    {
        var value=Read<UserSettings>(Path.Combine(Home, "settings.json")) ?? new();
        return value with{ PaceMiB=WorkPace.Normalize(value.PaceMiB), Saved=value.Saved??[] };
    }
    public void Save(UserSettings settings) => WriteJson(Path.Combine(Home, "settings.json"), settings);
    public HistoryEntry[] History() => Read<HistoryEntry[]>(Path.Combine(Home, "last-operation.json")) ?? [];
    public void Record(HistoryEntry entry) => WriteJson(Path.Combine(Home, "last-operation.json"), new[] { entry });
}
