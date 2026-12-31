using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Gtnh;

// Paths inside an instance are file-system data, never shell commands. Only regular local
// files may cross from an old instance to an empty staging directory.
public static class Paths
{
    [StructLayout(LayoutKind.Sequential)]
    private struct HandleInfo
    {
        public uint Attributes,CreatedLo,CreatedHi,AccessLo,AccessHi,WrittenLo,WrittenHi,
            Serial,LengthHi,LengthLo,Links,IndexHi,IndexLo;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out HandleInfo info);

    internal static bool SameFile(FileStream verified,FileStream current)
    {
        if (!OperatingSystem.IsWindows()) return false;
        return GetFileInformationByHandle(verified.SafeFileHandle,out var a)
            && GetFileInformationByHandle(current.SafeFileHandle,out var b)
            && a.Serial==b.Serial && a.IndexHi==b.IndexHi && a.IndexLo==b.IndexLo;
    }

    // A resumed download is the only pre-existing binary file opened for writing.
    internal static void SingleLink(FileStream file)
    {
        Regular(file.Name);
        if(OperatingSystem.IsWindows() && (!GetFileInformationByHandle(file.SafeFileHandle,out var info) || info.Links!=1))
            throw new IOException("续传文件存在硬链接或无法核实文件身份，已停止写入。");
    }

    private static readonly Regex Reserved = new(@"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])(?:\.|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public static string Full(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)
            || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            throw new InvalidDataException("请选择本地磁盘上的完整路径。");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }
    public static string Relative(string value)
    {
        var parts = value.Replace('\\', '/').Split('/');
        foreach (var part in parts)
        {
            if (string.IsNullOrWhiteSpace(part) || part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.')
                || part.Any(c => c < 32 || "<>:\"|?*".Contains(c)) || Reserved.IsMatch(part))
                throw new InvalidDataException($"不安全或不适用于 Windows 的相对路径：{value}");
        }
        return string.Join('/', parts);
    }

    public static bool Inside(string item, string parent)
    {
        var p = Full(parent);
        var value = Full(item);
        return Format.Names.Equals(value, p) || value.StartsWith(Path.EndsInDirectorySeparator(p) ? p : p + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
    }

    public static bool Overlap(string first, string second) => Inside(first, second) || Inside(second, first);
    public static string Under(string root, string relative)
    {
        var path = Path.GetFullPath(Relative(relative), Full(root));
        if (!Inside(path, root) || Format.Names.Equals(path, Full(root))) throw new InvalidDataException("路径超出允许的实例范围。");
        return path;
    }

    public static void Regular(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"检测到符号链接或目录联接，已停止处理：{path}");
    }

    public static void CheckParents(string path)
    {
        for (var dir = new DirectoryInfo(Full(path)); dir != null; dir = dir.Parent)
        {
            if (dir.Exists) Regular(dir.FullName);
            else if (dir.LinkTarget != null) throw new InvalidDataException($"目录链接不可用：{dir.FullName}");
        }
    }

    public static void CheckOutput(string destination, IEnumerable<string> sources)
    {
        var d = Full(destination);
        var parent = Directory.GetParent(d) ?? throw new IOException("不能用磁盘根目录作为目标。");
        Relative(Path.GetFileName(d));
        CheckParents(d);
        if (sources.Any(root => Overlap(root, d))) throw new IOException("目标不能是原实例、其子目录或上级目录。");
        if (!parent.Exists) throw new DirectoryNotFoundException($"请先选择一个存在的上级文件夹：{parent.FullName}");
        if (File.Exists(d) || Directory.Exists(d)) throw new IOException($"目标已存在，请为新实例换一个名称：{d}");
        OutsideGame(parent.FullName);
    }
    public static void OutsideGame(string folder)
    {
        CheckParents(folder);
        for (var dir = new DirectoryInfo(Full(folder)); dir != null; dir = dir.Parent)
        {
            if (!dir.Exists) continue;
            if (dir.Name.Equals("saves", StringComparison.OrdinalIgnoreCase)
                || File.Exists(Path.Combine(dir.FullName, "level.dat"))
                || File.Exists(Path.Combine(dir.FullName, "level.dat_old"))
                || File.Exists(Path.Combine(dir.FullName, "mmc-pack.json"))
                || File.Exists(Path.Combine(dir.FullName, "instance.cfg"))
                || File.Exists(Path.Combine(dir.FullName, "server.properties"))
                || File.Exists(Path.Combine(dir.FullName, Instances.VersionFile)))
                throw new IOException($"请在游戏、存档或服务器目录之外选择位置：{folder}");
        }
    }

    public static string Suggest(Installation source, string version, string? library=null)
    {
        var folder = Path.GetFileName(source.Root);
        if (folder.Equals(".minecraft",StringComparison.OrdinalIgnoreCase) || folder.Equals("minecraft",StringComparison.OrdinalIgnoreCase)) folder="GTNH";
        var name = source.Version.Length > 0 && folder.Contains(source.Version, StringComparison.OrdinalIgnoreCase)
            ? folder.Replace(source.Version, version, StringComparison.OrdinalIgnoreCase)
            : Regex.IsMatch(folder, CatalogService.VersionPattern, RegexOptions.IgnoreCase)
                ? Regex.Replace(folder, CatalogService.VersionPattern, version, RegexOptions.IgnoreCase)
                : $"{folder} {version}";
        if (!string.IsNullOrWhiteSpace(library) && !Directory.Exists(library)) throw new DirectoryNotFoundException("配置的实例库不存在，请检查设置。");
        var parent = Directory.Exists(library) ? Full(library)
            : Directory.GetParent(source.Root)?.FullName ?? throw new IOException("请选择实例文件夹。");
        string candidate = Path.Combine(parent, name);
        for (int i = 1; Directory.Exists(candidate) || File.Exists(candidate); i++)
            candidate = Path.Combine(parent, $"{name} - 副本{(i > 1 ? $" {i}" : "")}");
        return candidate;
    }
}
