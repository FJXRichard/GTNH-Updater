using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Gtnh;

public enum FileAction { Copy, Config, Vanilla, Launcher, Mod, Resource, LocalConfig }
public sealed record TransferFile(string Group, string Source, string Relative, FileAction Action, long Bytes, long Modified);
public sealed record GroupTotal(string Key, string Name, int Files, long Bytes);
public sealed record SidePlan(Target Target, Installation Source, string Destination, Package Package, long DownloadBytes,
    bool Local, long FreeSpace, GroupTotal[] Totals, string[] Notes, [property:JsonIgnore] TransferFile[] Files)
{
    public long MigrationBytes => Totals.Sum(t => t.Bytes);
    public int FileCount => Files.Length;
    public string[] Worlds {get;init;}=[];
    public long? ExpandedBytes {get;init;}
    internal FileSnapshot? InputZip {get;init;}
    internal FileSnapshot? DefaultsZip {get;init;}
}

internal sealed record FileSnapshot(string Path,long Bytes,long Modified)
{
    internal static FileSnapshot Read(string path)
    {
        var full=Paths.Full(path);
        Paths.CheckParents(System.IO.Path.GetDirectoryName(full)!);
        Paths.Regular(full);
        var file=new FileInfo(full);
        return new(full,file.Length,file.LastWriteTimeUtc.Ticks);
    }
    internal void Recheck()
    {
        if(Read(Path)!=this)throw new IOException($"ZIP 自预览后已变化，请重新预览：{Path}");
    }
}

public sealed record Plan(string Id, string Version, bool Stable, SidePlan[] Sides)
{
    public bool Busy => Sides.Any(s => s.Source.Busy);
    public bool Same => Sides.All(s => Format.Names.Equals(s.Source.Version, Version));
}

public sealed class Planner(Catalog catalog, Downloads downloads, string? clientLibrary=null, string? serverLibrary=null)
{
    static bool Has(Target t, string key) => t.Groups.Contains(key, Format.Names);
    static void Validate(Target[] targets)
    {
        if (targets.Length is < 1 or > 2 || targets.DistinctBy(t => t.Side).Count() != targets.Length)
            throw new ArgumentException("请至少选中一端，每种类型只能选一个实例。");
    }

    public (Release Release, Package[] Packages) Resolve(Request request, bool requireSource)
    {
        Validate(request.Targets);
        var wanted = request.Targets.Select(t => {
            JavaKind java = t.Java;
            if (java == JavaKind.Auto)
            {
                java = !requireSource && string.IsNullOrWhiteSpace(t.Source) ? JavaKind.Modern : Instances.Inspect(t.Source, t.Side).Java;
            }
            return (t.Side, java);
        }).ToArray();
        var release = catalog.Choose(request.Version, wanted);
        return (release, wanted.Select(w => release.Resolve(w.Side, w.java)).ToArray());
    }

    public async Task<Plan> Preview(Request request, Action<ProgressInfo> report, CancellationToken token)
    {
        var control=downloads.Control;
        control.Check(token);
        Validate(request.Targets);
        var sources = request.Targets.Select(t => {
            Installation source=Instances.Inspect(t.Source,t.Side);
            control.Check(token);
            return source;
        }).ToArray();
        var (release, packs) = Resolve(request with { Targets = request.Targets.Select((t,i) =>
            t.Java==JavaKind.Auto?t with{Java=sources[i].Java}:t).ToArray() }, true);
        var destinations = request.Targets.Select((t,i) => string.IsNullOrWhiteSpace(t.Destination)
            ? Paths.Suggest(sources[i], release.Version,t.Side==Side.Client?clientLibrary:serverLibrary) : Paths.Full(t.Destination)).ToArray();
        ValidateOutputs(sources,destinations,downloads.DirectoryPath);
        var sides = new List<SidePlan>();
        for (int i = 0; i < sources.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var (t, input, p) = (request.Targets[i], sources[i], packs[i]);
            var notes = new List<string>();
            if (t.Groups.Any(g => !Choices.For(t.Side).Any(c => c.Key == g))) throw new InvalidDataException("存在无法识别的迁移选项。");
            if (Has(t, "world") || Has(t, "worlds"))
            {
                if (!CatalogService.KnownVersion(input.Version) || CatalogService.Compare(input.Version,release.Version) > 0)
                    throw new InvalidOperationException("不能向旧版或版本未知的环境迁移世界。可先取消勾选世界，或仅下载安装包。");
            }
            if (!release.Stable) notes.Add("你选择了测试版。请先检查模组和存档兼容性。");
            if (catalog.Offline) notes.Add("当前使用离线版本清单，未确认线上最新版本。");
            if (input.Busy) notes.Add($"{p.Label}仍在运行或日志被占用。请正常退出后重新预览。");
            if (input.Java != p.Java) notes.Add("Java 类型已变化，旧启动器的 Java 路径不会迁移。");
            if (t.Mods.Length > 0) notes.Add("额外模组将检查名称和模组 ID 冲突，仍需自行确认兼容性与两端要求。");
            if (t.Configs.Length > 0) notes.Add("自选配置合并同名键。整合包中不存在的自选文件会整份复制。");
            FileSnapshot? defaultsZip=null;
            if (!string.IsNullOrWhiteSpace(t.BaselineZip))
            {
                var baselineFile = Paths.Full(t.BaselineZip);
                if (sources.Any(src=>Paths.Inside(baselineFile,src.Root))) throw new InvalidDataException("请从实例外选择旧版官方 ZIP。");
                defaultsZip=FileSnapshot.Read(baselineFile);
                using var baselineStream = File.OpenRead(baselineFile);
                using var archive = PackArchive.Open(baselineStream,new(p.Side,input.Java,input.Version,""),control,token);
                notes.Add("已核对旧版官方 ZIP。配置合并时会跳过能确认的旧版默认值。");
            }
            if (t.Side == Side.Server && !Has(t,"world")) notes.Add("未选择服务器世界。首次启动时将创建新世界。");
            if (t.Side == Side.Server && !Has(t,"properties")) notes.Add("未选择服务器参数。将使用新版默认参数，迁移世界时保留原世界名。");
            if (t.Side == Side.Client && Has(t,"worlds") && t.Worlds is {Length:0}) throw new InvalidDataException("请至少勾选一个世界，或取消单人世界迁移。");
            bool manual = !string.IsNullOrWhiteSpace(t.LocalZip);
            bool local = manual || downloads.Cached(p)!=null;
            long size = 0;
            long? expanded=null;
            FileSnapshot? inputZip=null;
            if (local)
            {
                var file = manual ? Paths.Full(t.LocalZip) : Paths.Under(downloads.DirectoryPath,p.FileName);
                if (sources.Any(src => Paths.Inside(file,src.Root))) throw new InvalidDataException("请在实例之外选择官方 ZIP。");
                inputZip=FileSnapshot.Read(file);
                using var stream = File.OpenRead(file);
                using var zip = PackArchive.Open(stream,p,control,token);
                size = stream.Length;
                expanded=zip.Bytes;
            }
            else
            {
                report(new("preview","获取官方包大小",t.Side));
                try { size = (await downloads.Probe(p,token)).Bytes; }
                catch (Exception e) when (e is IOException or HttpRequestException or InvalidDataException or OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    notes.Add("暂时无法获取安装包大小，执行时会重新连接。");
                }
            }
            report(new("preview","统计所选文件",t.Side));
            var files = Collect(input,t,report,token,downloads.Control);
            if (Has(t,"worlds") && !files.Any(f=>f.Group=="worlds")) notes.Add("没有找到含 level.dat 的单人世界，未计入存档。");
            var totals = files.GroupBy(f=>f.Group).Select(g=>new GroupTotal(g.Key, Choices.For(t.Side).FirstOrDefault(c=>c.Key==g.Key)?.Title
                ?? (g.Key == "mods" ? "额外模组" : "自选模组配置"),g.Count(),g.Sum(f=>f.Bytes))).ToArray();
            var disk = new DriveInfo(Path.GetPathRoot(destinations[i])!);
            sides.Add(new(t,input,destinations[i],p,size,local,disk.AvailableFreeSpace,totals,notes.ToArray(),files) {
                InputZip=inputZip,DefaultsZip=defaultsZip,ExpandedBytes=expanded,
                Worlds=t.Side==Side.Server ? (Has(t,"world") ? [input.World!] : []) :
                    files.Where(f=>f.Group=="worlds").Select(f=>f.Relative.Split('/',3)[1]).Distinct(Format.Names).ToArray()
            });
        }
        return new(Guid.NewGuid().ToString("N"), release.Version, release.Stable, sides.ToArray());
    }

    public static void ValidateOutputs(Installation[] sources, string[] destinations, string cache)
    {
        Paths.OutsideGame(cache);
        for (int i = 0; i < destinations.Length; i++)
        {
            Paths.CheckOutput(destinations[i],sources.Select(s => s.Root));
            if (destinations.Take(i).Any(other=>Paths.Overlap(destinations[i],other))) throw new IOException("两端的目标目录必须相互独立。");
            if (Paths.Overlap(cache,destinations[i]) || Paths.Overlap(cache,sources[i].Root)) throw new IOException("下载缓存必须与新旧实例目录分开。");
            if (sources.Take(i).Any(other=>Paths.Overlap(other.Root,sources[i].Root))) throw new IOException("两端的来源目录不能互相包含。");
        }
    }

    internal static TransferFile[] Collect(Installation source, Target t, Action<ProgressInfo> report, CancellationToken token,UpdateControl control)
    {
        var files = new Dictionary<string,TransferFile>(Format.Names);
        var root = source.Game;
        var serverWorld=source.World==null?null:Paths.Under(root,source.World);
        var choose = Choices.For(t.Side).Where(c=>Has(t,c.Key)).ToArray();
        var seen = new HashSet<string>(Format.Names);
        void Add(string key, string rel, FileAction action, bool required = false)
        {
            control.Check(token);
            string path = Paths.Under(action == FileAction.Launcher ? source.Root : root, rel);
            if (!File.Exists(path))
            {
                if (required) throw new FileNotFoundException($"找不到已选文件：{rel}");
                return;
            }
            Paths.Regular(path);
            var info = new FileInfo(path);
            files[rel] = new TransferFile(key,path,rel,action,info.Length,info.LastWriteTimeUtc.Ticks);
            control.Check(token);
            if ((files.Count % 1000) == 0) report(new("preview",$"已统计 {files.Count:N0} 个文件",source.Side));
        }

        static bool Skip(string file, bool isWorld, bool worldRoot)
        {
            if (isWorld) return worldRoot && Format.Names.Equals(file,"session.lock");
            return Regex.IsMatch(file,@"(?:^\.DS_Store$|^Thumbs\.db$|\.(?:log(?:\.\d+)?(?:\.gz)?|lck|tmp|bak|old|backup)(?:[-.].*)?$)",RegexOptions.IgnoreCase);
        }

        void Visit(string key,string relative,FileAction action,bool isWorld = false)
        {
            string full = Paths.Under(root,relative);
            if (!File.Exists(full) && !Directory.Exists(full)) return;
            // A custom server world may be a whole data group or nested inside it.
            // Only the explicit world pass may enter it, even if other groups are on.
            if (!isWorld && serverWorld!=null && Paths.Inside(full,serverWorld)) return;
            Paths.CheckParents(Path.GetDirectoryName(full)!);
            if (File.Exists(full)) { Add(key,relative,action); return; }
            var stack = new Stack<string>();
            stack.Push(full);
            while (stack.TryPop(out var folder))
            {
                control.Check(token);
                Paths.Regular(folder);
                if (!isWorld && (Format.Names.Equals(folder,serverWorld) ||
                    (key!="archives" && Choices.IsWorld(folder)))) continue;
                if (!seen.Add(folder)) continue;
                foreach (var child in Directory.EnumerateFileSystemEntries(folder))
                {
                    token.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(child);
                    if (Skip(name,isWorld,Format.Names.Equals(folder,full))) continue;
                    var attributes = File.GetAttributes(child);
                    if ((attributes & FileAttributes.ReparsePoint)!=0) throw new InvalidDataException($"请选择不含链接的目录：{child}");
                    if ((attributes & FileAttributes.Directory)!=0)
                    {
                        if (isWorld || !new[] {"logs","cache","crash-reports","temp"}.Contains(name,Format.Names)) stack.Push(child);
                        continue;
                    }
                    string rel = Path.GetRelativePath(root,child).Replace('\\','/');
                    Add(key,rel,action,true);
                }
            }
        }

        foreach (var group in choose)
        {
            foreach (var rel in group.Paths)
            {
                var action = group.Key switch {
                    "prefs" or "su" => FileAction.Config,
                    "defaults" => FileAction.LocalConfig,
                    "resources" or "shaders" => FileAction.Resource,
                    _ when Choices.IsConfig(rel) => FileAction.Config,
                    _ => FileAction.Copy
                };
                Visit(group.Key,rel,action);
            }
        }

        if (Has(t,"worlds"))
        {
            var worlds = Choices.Worlds(source,control,token);
            var selected = t.Worlds ?? worlds;
            foreach (var world in selected)
            {
                if (!worlds.Contains(world, Format.Names)) throw new IOException($"选中的世界不可用：{world}");
                Visit("worlds","saves/" + world,FileAction.Copy,true);
            }
        }
        if (Has(t,"world"))
        {
            var relative = source.World ?? throw new InvalidDataException("找不到服务器世界名。");
            var world = Paths.Under(root,relative);
            Paths.CheckParents(world);
            if (!Choices.IsWorld(world))
                throw new InvalidDataException($"无法找到世界 {relative} 的 level.dat，请核对 level-name 或取消迁移世界。");
            Visit("world",relative,FileAction.Copy,true);
        }
        if (t.Side == Side.Client)
        {
            if (Has(t,"archives") && Directory.Exists(Path.Combine(root,"saves")))
            {
                Paths.Regular(Path.Combine(root,"saves"));
                foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "saves")))
                    if (Regex.IsMatch(file,@"\.(?:zip|7z|rar|tar|tar\.gz)$",RegexOptions.IgnoreCase))
                        Add("archives","saves/"+Path.GetFileName(file),FileAction.Copy);
            }
            string? owner = new[]{"game","keys","resources"}.FirstOrDefault(c=>Has(t,c));
            if (owner != null) Add(owner,"options.txt",FileAction.Vanilla);
            if (Has(t,"launcher")) Add("launcher","instance.cfg",FileAction.Launcher);
        }
        if (t.Configs.Length != 0)
        {
            var valid = Choices.Configs(source,control,token).ToHashSet(Format.Names);
            foreach (var relative in t.Configs)
            {
                if (!valid.Contains(relative)) throw new InvalidDataException($"不能作为自选配置迁移：{relative}");
                Add("configs",relative,FileAction.Config,true);
            }
        }
        if (t.Mods.Length != 0)
        {
            var mods = ModInventory.Read(source.Game,control,token,t.Mods);
            var selected = new List<ModChoice>();
            foreach (var name in t.Mods)
            {
                var mod = mods.FirstOrDefault(m => Format.Names.Equals(m.File,name)) ?? throw new FileNotFoundException($"找不到所选模组：{name}");
                var duplicate = selected.FirstOrDefault(m => ModInventory.Conflicts(m,mod));
                if (duplicate != null) throw new InvalidDataException($"同一模组只可选一份：{duplicate.File} 和 {mod.File}");
                selected.Add(mod);
                Add("mods","mods/"+mod.File,FileAction.Mod,true);
            }
        }
        return files.Values.OrderBy(f=>f.Relative,Format.Names).ToArray();
    }
}
