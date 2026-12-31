namespace Gtnh;

public sealed class Updater(Catalog catalog, Downloads downloads)
{
    public async Task<HistoryEntry> DownloadOnly(Request request, Action<ProgressInfo> report, CancellationToken token)
    {
        var (release, packs) = new Planner(catalog,downloads).Resolve(request,false);
        var items = new List<CompletedTarget>();
        var paths = new List<string>();
        for (int i=0;i<packs.Length;i++)
        {
            var p = packs[i];
            var file = await downloads.Fetch(p,null,true,Scaled(report,i,packs.Length,true),token);
            paths.Add(file.Path);
            items.Add(new(p.Side,"",Path.GetDirectoryName(file.Path)!,"",p.Version,1,file.Bytes,p.FileName,file.Sha256,[],
                [file.FromCache ? "已复核现有安装包。" : "下载与 CRC 校验已完成。"]));
        }
        return new(DateTime.Now,"download","ok",release.Version,items.ToArray(),"官方安装包已就绪。没有修改任何实例。",paths.ToArray());
    }

    public async Task<HistoryEntry> Execute(Plan plan,bool confirmedClosed,Action<ProgressInfo> report,CancellationToken token)
    {
        if (!confirmedClosed) throw new InvalidOperationException("请先确认已正常退出选中的游戏或服务器。");
        if (plan.Sides.Length is <1 or >2) throw new InvalidDataException("迁移预览无效。");
        downloads.Control.Check(token);
        CheckOutputs(plan);
        var prepared = new List<(SidePlan Side,string Stage,CompletedTarget Result)>();
        var published = new List<CompletedTarget>();
        var owned = new HashSet<string>(Format.Names);
        var warnings = new List<string>();
        try
        {
            foreach (var side in plan.Sides)
            {
                report(new("preflight","复核来源与所选文件",side.Source.Side));
                Migration.CheckSource(side,token,downloads.Control);
            }
            for (int i=0;i<plan.Sides.Length;i++)
            {
                token.ThrowIfCancellationRequested();
                var side = plan.Sides[i];
                var progress = Scaled(report,i,plan.Sides.Length,false);
                side.InputZip?.Recheck();
                using var lease=await downloads.Acquire(side.Package,side.Target.LocalZip,false,progress,token);
                var package=lease.File;
                var targetParent = Path.GetDirectoryName(side.Destination)!;
                var stage = Path.Combine(targetParent,".gtnh-stage-"+Guid.NewGuid().ToString("N"));
                downloads.Control.Check(token);
                CheckOutputs(plan);
                Paths.CheckOutput(stage,plan.Sides.Select(s=>s.Source.Root));
                Directory.CreateDirectory(stage);
                owned.Add(stage);
                downloads.Control.Check(token);
                CompletedTarget result;
                using (var archive = PackArchive.Open(lease.Stream,side.Package,downloads.Control,token))
                {
                    Downloads.EnsureSpace(stage,archive.Bytes+side.MigrationBytes);
                    var meter = new ProgressMeter(side.Source.Side,progress);
                    try
                    {
                        archive.Process(stage,(current,max)=>meter.Emit("extract","展开并校验官方文件",current,max),token,downloads.Control);
                    }
                    catch(InvalidDataException error) when(string.IsNullOrWhiteSpace(side.Target.LocalZip))
                    {
                        // A temporary ZIP is structurally checked before staging. An entry
                        // can still fail CRC during extraction. Do not keep reusing it.
                        if(downloads.RemoveTemporary(lease))
                            throw new InvalidDataException(error.Message+" 已清理损坏的临时包，重新预览后可再次下载。",error);
                        throw;
                    }
                    var game = archive.GameFolder.Length==0 ? stage : Paths.Under(stage,archive.GameFolder);
                    token.ThrowIfCancellationRequested();
                    side.DefaultsZip?.Recheck();
                    using var baselineStream = side.DefaultsZip==null ? null : File.OpenRead(side.DefaultsZip.Path);
                    using var baseline = baselineStream == null ? null : PackArchive.Open(baselineStream,
                        new Package(side.Source.Side,side.Source.Java,side.Source.Version,""),downloads.Control,token);
                    result = Migration.Apply(side,stage,game,package,baseline,progress,token,downloads.Control);
                }
                downloads.Control.Check(token);
                prepared.Add((side,stage,result));
                // Delete only a managed, temporary package, never a user-supplied ZIP or an explicit download.
                if (string.IsNullOrWhiteSpace(side.Target.LocalZip))
                {
                    try { downloads.RemoveTemporary(lease); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    { warnings.Add($"临时包未能自动清理：{package.Package.FileName}"); }
                    downloads.Control.Check(token);
                }
            }

            report(new("preflight","最后一次核对来源文件与目标目录",Fraction:0.97));
            foreach (var side in plan.Sides) Migration.CheckSource(side,token,downloads.Control);
            downloads.Control.Check(token);
            CheckOutputs(plan);
            token.ThrowIfCancellationRequested();
            report(new("finalize","保存已验证的新实例",Fraction:0.99));
            // Both sides have passed checks. Rename only the newly built siblings. Never
            // replace, move or clean an existing instance, even on a partial publish.
            foreach (var (side,stage,result) in prepared)
            {
                Paths.CheckOutput(side.Destination,plan.Sides.Select(s=>s.Source.Root));
                Directory.Move(stage,side.Destination);
                owned.Remove(stage);
                published.Add(result);
            }
            report(new("done","新实例已就绪",Fraction:1));
            return new(DateTime.Now,"update","ok",plan.Version,published.ToArray(),
                string.Join(" ",new[]{"已创建并校验新实例。原实例保持不变。"}.Concat(warnings)));
        }
        catch(Exception e)
        {
            var cleanup = new List<string>();
            downloads.Control.Pause(false);
            // Only discard stages owned by this invocation. Never follow links.
            void Discard(string path)
            {
                Paths.Regular(path);
                foreach(var entry in Directory.EnumerateFileSystemEntries(path))
                {
                    Paths.Regular(entry);
                    if(Directory.Exists(entry))Discard(entry);
                    else File.Delete(entry);
                }
                Directory.Delete(path,false);
            }
            foreach (var stage in owned)
            {
                try
                {
                    if (Directory.Exists(stage))
                    {
                        Paths.CheckParents(stage);
                        Discard(stage);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { cleanup.Add(stage); }
            }
            if (cleanup.Count>0 || published.Count>0)
            {
                string completed = published.Count>0 ? " 已生成的新目录保留在 "+string.Join("、",published.Select(r=>r.Destination))+"。" : "";
                string leftover = cleanup.Count>0 ? " 未能清理暂存目录 "+string.Join("、",cleanup)+"。" : "";
                throw new IOException(Format.Error(e)+completed+leftover,e);
            }
            throw;
        }
    }

    private void CheckOutputs(Plan plan) => Planner.ValidateOutputs(plan.Sides.Select(s=>s.Source).ToArray(),
        plan.Sides.Select(s=>s.Destination).ToArray(),downloads.DirectoryPath);

    private static Action<ProgressInfo> Scaled(Action<ProgressInfo> publish,int i,int n,bool downloadOnly) => p =>
    {
        double portion = p.Total>0 ? (double)p.Current/p.Total : 0;
        double stage = p.Phase switch {
            "download"=>portion*(downloadOnly ? .40 : .22),
            "verify"=>downloadOnly ? .40+portion*.60 : .22+portion*.19,
            "extract"=>.41+portion*.26,
            "migrate"=>.67+portion*.33,
            _=>0
        };
        publish(p with { Fraction = Math.Clamp((i+stage)/n*(downloadOnly?1:.965),0,1) });
    };
}
