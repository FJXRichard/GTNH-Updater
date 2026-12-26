using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace Gtnh;

internal static class Migration
{
    public static void CheckSource(SidePlan plan,CancellationToken token,WorkPace pace)
    {
        var now = Instances.Inspect(plan.Source.Root,plan.Source.Side);
        if (now.Busy) throw new IOException($"{plan.Package.Label}日志仍被占用。请先正常退出游戏或停服，再重新预览。");
        if (now.Version != plan.Source.Version || now.World != plan.Source.World || now.Game != plan.Source.Game || now.Java != plan.Source.Java)
            throw new IOException("来源实例信息发生变化，请重新预览。");
        var files = Planner.Collect(now,plan.Target,_=>{},token,pace);
        if (!files.SequenceEqual(plan.Files)) throw new IOException($"{plan.Package.Label}文件自预览后发生变化，请保持游戏关闭并重新预览。");
    }

    public static CompletedTarget Apply(SidePlan plan,string stage,string game,PackageFile pack,PackArchive? baseline,
        Action<ProgressInfo> progress,CancellationToken token,WorkPace pace)
    {
        var notes = new List<string>();
        var meter = new ProgressMeter(plan.Source.Side,progress);
        long processed = 0, copied = 0, bytes = 0;
        int changed = 0, conflicts = 0;
        var selectedMods = plan.Files.Any(f=>f.Action==FileAction.Mod);
        var packMods = selectedMods ? ModInventory.Read(game,pace,token) : [];
        var oldMods = selectedMods ? ModInventory.Read(plan.Source.Game,pace,token,plan.Target.Mods) : [];
        var worlds = plan.Files.Where(f=>f.Group=="worlds").Select(f=>string.Join('/',f.Relative.Split('/').Take(2))).Distinct(Format.Names).ToList();
        if (plan.Target.Groups.Contains("world") && plan.Source.World != null) worlds.Add(plan.Source.World);
        foreach (var folder in worlds)
        {
            string dir = Paths.Under(game,folder);
            if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any())
                throw new InvalidDataException($"新包已包含同名世界，停止合并：{folder}");
        }
        var buffer = ArrayPool<byte>.Shared.Rent(WorkPace.BufferSize);
        var checkedDirectories = new HashSet<string>(Format.Names);
        try
        {
            foreach (var file in plan.Files)
            {
                pace.File(token);
                var target = Paths.Under(file.Action==FileAction.Launcher ? stage : game,file.Relative);
                var sourceFolder=Path.GetDirectoryName(file.Source)!;
                if (checkedDirectories.Add(sourceFolder)) Paths.CheckParents(sourceFolder);
                Paths.Regular(file.Source);
                using(pace.Measure())Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                bool included = true;
                if(file.Action is FileAction.Config or FileAction.Vanilla or FileAction.LocalConfig or FileAction.Launcher)
                {
                    if(file.Bytes>4*1024*1024) throw new InvalidDataException("单个配置文件超过 4 MiB，请取消相应选项："+file.Relative);
                    pace.Take(file.Bytes*2,token);
                }
                switch (file.Action)
                {
                    case FileAction.Launcher:
                        // Written once below, even when no preferences were selected.
                        break;
                    case FileAction.Config:
                        changed += ConfigMerge.MergeFile(file,target,baseline,notes);
                        break;
                    case FileAction.LocalConfig:
                        ConfigMerge.LocalConfig(plan,game,file.Source,target);
                        included = File.Exists(target);
                        break;
                    case FileAction.Vanilla:
                        string defaults = File.Exists(target) ? target : Path.Combine(game,"config","defaultoptions.txt");
                        var input = File.ReadAllText(file.Source,new UTF8Encoding(false,true));
                        var vanilla = ConfigMerge.Vanilla(input,File.Exists(defaults)?File.ReadAllText(defaults):"",plan.Target.Groups);
                        if (vanilla.Trim().Length>0) File.WriteAllText(target,vanilla); else included=false;
                        break;
                    default:
                        if (file.Action == FileAction.Resource && File.Exists(target))
                        {
                            conflicts++;
                            included = false;
                            break;
                        }
                        if (file.Action == FileAction.Mod)
                        {
                            var old = oldMods.Single(m=>Format.Names.Equals(m.File,Path.GetFileName(file.Relative)));
                            var conflict = packMods.FirstOrDefault(m=>ModInventory.Conflicts(old,m));
                            if (conflict != null)
                            {
                                notes.Add($"保留整合包的 {conflict.File}，跳过 {old.File}。");
                                included=false;
                                break;
                            }
                        }
                        CopyChecked(file,target,buffer,n=>meter.Emit("migrate",file.Relative,processed+n,plan.MigrationBytes),token,pace);
                        break;
                }
                processed+=file.Bytes;
                if (included) { copied++; bytes+=file.Bytes; }
                meter.Emit("migrate",file.Relative,processed,plan.MigrationBytes);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }

        pace.Check(token);
        if (plan.Source.Side==Side.Client) ConfigMerge.Launcher(plan,stage);
        else ConfigMerge.Properties(plan,game);
        if (changed>0) notes.Add($"已合并 {changed:N0} 项模组设置或配置文件。");
        if (conflicts>0) notes.Add($"已保留新版的 {conflicts:N0} 个同名资源文件。");
        if (plan.Source.Side == Side.Server) notes.Add("启动前检查新版脚本的 Java、内存、端口和外部服务路径。旧启动脚本不会自动执行。");
        var installed = Instances.Inspect(stage,plan.Source.Side);
        if (!Format.Names.Equals(installed.Version,plan.Package.Version)) throw new InvalidDataException("迁移后整合包版本发生变化。");
        return new(plan.Source.Side,plan.Source.Root,plan.Destination,plan.Source.Version,plan.Package.Version,
            copied,bytes,plan.Package.FileName,pack.Sha256,plan.Totals.Select(g=>g.Name).ToArray(),notes.ToArray());
    }

    // One real copy. Never create hard links, junctions or writable handles to source files.
    private static void CopyChecked(TransferFile file,string path,byte[] buffer,Action<long> report,CancellationToken token,WorkPace pace)
    {
        using var input = new FileStream(file.Source,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete,65536,FileOptions.SequentialScan);
        using var original = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
        using (var output = new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.None,65536,FileOptions.SequentialScan))
        {
            while(true)
            {
                pace.Check(token);
                int n;
                using(pace.Measure()) n=input.Read(buffer,0,WorkPace.BufferSize);
                if (n==0) break;
                pace.Take(n*2,token);
                if ((total+=n)>file.Bytes) throw new IOException($"复制时源文件发生变化：{file.Relative}");
                original.AppendData(buffer,0,n);
                using(pace.Measure())output.Write(buffer,0,n);
                report(total);
            }
        }
        if (total!=file.Bytes || File.GetLastWriteTimeUtc(file.Source).Ticks!=file.Modified)
            throw new IOException($"复制时源文件发生变化：{file.Relative}");
        using (var check = File.OpenRead(path))
        using (var verified = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            while(true)
            {
                pace.Check(token);
                int n;
                using(pace.Measure()) n=check.Read(buffer,0,WorkPace.BufferSize);
                if (n==0) break;
                pace.Take(n,token);
                verified.AppendData(buffer,0,n);
            }
            if (!original.GetHashAndReset().AsSpan().SequenceEqual(verified.GetHashAndReset()))
                throw new IOException($"副本校验失败：{file.Relative}");
        }
        pace.Check(token);
        File.SetLastWriteTimeUtc(path,new DateTime(file.Modified,DateTimeKind.Utc));
    }
}
