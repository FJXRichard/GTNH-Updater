using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Gtnh;

public sealed class PackArchive : IDisposable
{
    private readonly ZipArchive zip;
    private readonly Dictionary<string, ZipArchiveEntry> files = new(Format.Names);
    public string GameFolder { get; }
    public long Bytes { get; private set; }
    public int Count => files.Count;
    public IEnumerable<string> Names => files.Keys;
    public static PackArchive Open(Stream source,Package expected,WorkPace pace,CancellationToken token)
    {
        pace.Check(token);
        PackArchive archive;
        using(pace.Measure())archive=new PackArchive(source,expected);
        try { pace.Check(token);return archive; }
        catch { archive.Dispose();throw; }
    }
    public string? ReadConfig(string relative)
    {
        string path = GameFolder.Length > 0 ? GameFolder + "/" + relative : relative;
        if (!files.TryGetValue(path, out var entry) || entry.Length > 4 * 1024 * 1024) return null;
        using var read = new StreamReader(entry.Open(), new UTF8Encoding(false, true));
        return read.ReadToEnd();
    }

    public PackArchive(Stream source, Package expected)
    {
        zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        try
        {
            if (zip.Entries.Count is 0 or > 150000) throw new InvalidDataException("整合包文件数量异常。");
            var items = new List<(string Path, ZipArchiveEntry Entry)>();
            foreach (var e in zip.Entries)
            {
                var path = e.FullName.Replace('\\', '/');
                if ((e.ExternalAttributes & 0x400) != 0 || ((e.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                    throw new InvalidDataException($"安装包包含链接：{path}");
                if (path.EndsWith('/')) { Paths.Relative(path[..^1]); continue; }
                var item = Paths.Relative(path);
                if (e.Length > 3L * 1024 * 1024 * 1024 || (Bytes += e.Length) > 8L * 1024 * 1024 * 1024)
                    throw new InvalidDataException("安装包展开体积异常。");
                items.Add((item, e));
            }
            const string marker = Instances.VersionFile;
            var roots = items.Where(x => x.Path.Equals(marker, StringComparison.OrdinalIgnoreCase)
                || x.Path.EndsWith("/" + marker, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (roots.Length != 1) throw new InvalidDataException("请选择一份完整的 GTNH 官方 ZIP。找不到唯一的整合包版本文件。");
            var prefix = roots[0].Path[..^marker.Length];
            var part = prefix.TrimEnd('/').Split('/').Last();
            bool client = new[] { ".minecraft", "minecraft" }.Contains(part, Format.Names);
            if (client != (expected.Side == Side.Client)) throw new InvalidDataException($"这份 ZIP 不是所选的{expected.Label}安装包。");
            GameFolder = client ? part : "";
            if (client) prefix = prefix[..^(part.Length + 1)];
            foreach (var (path, e) in items)
            {
                if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("ZIP 包含实例目录外的文件。");
                var local = path[prefix.Length..];
                if (!files.TryAdd(local, e))
                {
                    // GTNH 2.9.3 ships identical ru_Ru.lang and ru_RU.lang. Windows
                    // resolves these to one file. Never silently choose different bytes.
                    var previous = files[local];
                    if (previous.Length != e.Length || previous.Crc32 != e.Crc32 || e.Length > 8 * 1024 * 1024)
                        throw new InvalidDataException($"ZIP 存在冲突的同名文件：{local}");
                    using var a = previous.Open();
                    using var b = e.Open();
                    if (!SHA256.HashData(a).AsSpan().SequenceEqual(SHA256.HashData(b)))
                        throw new InvalidDataException($"ZIP 存在冲突的同名文件：{local}");
                    Bytes -= e.Length;
                    files.Remove(local);
                    files.Add(local, e);
                }
            }
            var game = client ? GameFolder + "/" : "";
            if (!files.Keys.Any(p => p.StartsWith(game + "mods/", StringComparison.OrdinalIgnoreCase) && p.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                || (client && (!files.ContainsKey("mmc-pack.json") || !files.ContainsKey("instance.cfg")))
                || (!client && !files.ContainsKey("minecraft_server.1.7.10.jar") && !files.Keys.Any(p => p.StartsWith("startserver", StringComparison.OrdinalIgnoreCase))))
                throw new InvalidDataException("安装包不完整，缺少模组、启动器元数据或服务端核心。");
            var version = Instances.VersionFromText(SmallText(files[game + marker]));
            if (!Format.Names.Equals(version, expected.Version))
                throw new InvalidDataException($"ZIP 的内部版本为 {version}，与所选 {expected.Version} 不符。");
            bool modern = client ? SmallText(files["mmc-pack.json"]).Contains("lwjgl3", StringComparison.OrdinalIgnoreCase)
                || files.Keys.Any(n => n.StartsWith("patches/", StringComparison.OrdinalIgnoreCase) && n.Contains("lwjgl3", StringComparison.OrdinalIgnoreCase))
                : files.ContainsKey("java9args.txt") || files.ContainsKey("lwjgl3ify-forgePatches.jar");
            if (modern != (expected.Java == JavaKind.Modern)) throw new InvalidDataException("安装包的 Java 类型与选项不符。");
        }
        catch { zip.Dispose(); throw; }
    }

    static string SmallText(ZipArchiveEntry entry)
    {
        if (entry.Length > 1024 * 1024) throw new InvalidDataException("安装包元数据过大。");
        using var sr = new StreamReader(entry.Open(), Encoding.UTF8);
        return sr.ReadToEnd();
    }

    // Null destination validates every entry without writing an unpacked copy.
    public void Process(string? destination, Action<long, long>? progress, CancellationToken token,WorkPace? budget=null)
    {
        var pace=budget??new();
        var buffer = ArrayPool<byte>.Shared.Rent(WorkPace.BufferSize);
        long current = 0;
        var created = new HashSet<string>(Format.Names);
        try
        {
            foreach (var (path, entry) in files)
            {
                pace.File(token);
                string? target = destination == null ? null : Paths.Under(destination, path);
                if (target != null)
                {
                    string parent=Path.GetDirectoryName(target)!;
                    if(created.Add(parent))pace.RunIo(()=>Directory.CreateDirectory(parent),token);
                }
                using var input = entry.Open();
                FileStream? opened=null;
                if(target!=null)
                    using(pace.Measure())opened=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None,WorkPace.BufferSize);
                using var output=opened;
                long length = 0;
                uint crc = uint.MaxValue;
                while(true)
                {
                    pace.Check(token);
                    int n;
                    using(pace.Measure()) n=input.Read(buffer,0,WorkPace.BufferSize);
                    if(n==0)break;
                    pace.Take(n*(target==null?1L:2L),token);
                    if ((length += n) > entry.Length) throw new InvalidDataException($"ZIP 内文件长度异常：{path}");
                    for (int i = 0; i < n; i++) crc = Table[(byte)(crc ^ buffer[i])] ^ (crc >> 8);
                    using(pace.Measure()) output?.Write(buffer, 0, n);
                    progress?.Invoke(current += n, Bytes);
                }
                if(output!=null)pace.RunIo(output.Flush,token);
                if (length != entry.Length || ~crc != entry.Crc32) throw new InvalidDataException($"安装包 CRC 校验失败：{path}。请重新下载。");
            }
            pace.Check(token);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(i => {
        uint v = (uint)i;
        for (int n = 0; n < 8; n++) v = (v & 1) != 0 ? 0xedb88320 ^ (v >> 1) : v >> 1;
        return v;
    }).ToArray();

    public void Dispose() => zip.Dispose();

    public static async Task<string> Digest(FileStream input, CancellationToken token, WorkPace pace,Action<long,long> progress)
    {
        input.Position = 0;
        long length=input.Length;
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=ArrayPool<byte>.Shared.Rent(WorkPace.BufferSize);
        try
        {
            while(true)
            {
                pace.Check(token);
                int read;
                using(pace.Measure()) read=await input.ReadAsync(buffer.AsMemory(0,WorkPace.BufferSize),token);
                if(read==0)break;
                pace.Take(read,token);
                digest.AppendData(buffer,0,read);
                progress(input.Position,length);
            }
            pace.Check(token);
            input.Position=0;
            return Convert.ToHexString(digest.GetHashAndReset());
        }
        finally{ArrayPool<byte>.Shared.Return(buffer);}
    }
}
