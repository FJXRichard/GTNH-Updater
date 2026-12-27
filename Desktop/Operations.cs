using System.Windows.Threading;

namespace Gtnh.Desktop;

internal sealed partial class AppWindow
{
    private CancellationTokenSource? running;
    private WorkPace? budget;
    private ProgressInfo? latest;
    private string workTitle="";
    private TextBlock? phase,description,metrics,percent;
    private Border? progressFill;
    private Button? pauseTask,cancelTask;

    private async Task<T?> RunJob<T>(string title,Func<WorkPace,Action<ProgressInfo>,CancellationToken,Task<T>> action,
        View back,string? kind=null,string version="") where T:class
    {
        if(Busy||leaving)return null;
        persist.Stop();
        var paths=JobPaths();
        using var tokenSource=new CancellationTokenSource();
        var pace=new WorkPace(settings.PaceMiB);
        running=tokenSource;budget=pace;workTitle=title;
        latest=null;transient=null;current=View.Working;Render(false);
        var clock=new DispatcherTimer(DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromMilliseconds(300)};
        clock.Tick+=(_,_)=>PaintProgress();clock.Start();
        T? result=null;Exception? error=null;
        try
        {
            await saving.WaitAsync(tokenSource.Token);
            result=await Task.Run(async()=>{
                guard.Check(paths,pace,tokenSource.Token);
                return await action(pace,p=>Volatile.Write(ref latest,p),tokenSource.Token);
            },tokenSource.Token);
        }
        catch(Exception ex){error=ex;}
        if(pace.SlowDisk)guard.Hold();
        current=back;
        if(kind!=null)
        {
            last=result as HistoryEntry??new HistoryEntry(DateTime.Now,kind,error is OperationCanceledException?"cancelled":"failed",
                version,[],error==null?"任务未完成。":Format.Error(error));
            if(!guard.Held && !pace.SlowDisk)
            {
                var entry=last;
                Volatile.Write(ref latest,new ProgressInfo("finalize","保存最近一次任务",Fraction:1));
                pace.Pause(false);
                PaintProgress();
                try{await Task.Run(()=>pace.RunIo(()=>storage.Record(entry),default));}
                catch(Exception e)
                {
                    if(pace.SlowDisk)guard.Hold();
                    last=entry with{Message=entry.Message+"\n最近一次任务未能写入磁盘。"+Format.Error(e)};
                }
            }
            else last=last with{Message=last.Message+"\n已暂停额外写入。本次结果仅在窗口内显示。"};
            current=View.Done;
        }
        clock.Stop();running=null;budget=null;latest=null;
        pauseTask=cancelTask=null;phase=description=metrics=percent=null;progressFill=null;
        if(dirty&&!guard.Held)persist.Start();
        if(leaving){Close();return null;}
        if(kind==null)
        {
            Render(true);
            if(error!=null&&error is not OperationCanceledException)Error(Format.Error(error),this);
        }
        else Render(false);
        return result;
    }

    private FrameworkElement ProgressPage()
    {
        phase=Text("准备中…",16,null,true);
        percent=Text("0%",16,null,true);
        description=Text("正在检查任务参数",13,"Muted",false,true);
        metrics=Small("单连接 · 顺序处理 · "+settings.PaceMiB+" MiB/s");
        progressFill=Block(null,"Green",4,0,0,false).HeightOf(7);
        progressFill.HorizontalAlignment=HorizontalAlignment.Left;progressFill.Width=0;
        var track=Block(progressFill,"Line",4,0,0,false).HeightOf(7).Margin(0,18,0,13);
        pauseTask=Btn("暂停",()=>{
            if(budget==null)return;
            budget.Pause(!budget.Paused);PaintProgress();
        });
        cancelTask=Btn("取消任务",CancelTask).Margin(9);
        Foot(Small("更新期间请保持所选游戏或服务器关闭。"),pauseTask,cancelTask);
        var box=Block(Stack(LineUp(null,phase,percent),track,description,metrics.Margin(0,14)),"Card",14,22,22);
        return Stack(Heading(workTitle),box.Margin(0,22),Small("使用小块读写，优先减少对电脑上其他程序的影响。").Margin(2,12));
    }
    private void CancelTask()
    {
        running?.Cancel();budget?.Pause(false);
        PaintProgress();
    }
    private void PaintProgress()
    {
        if(running==null||budget==null||phase==null||progressFill==null||pauseTask==null||cancelTask==null)return;
        var p=Volatile.Read(ref latest);
        bool stop=running.IsCancellationRequested;
        bool paused=budget.Paused;
        bool stalled=budget.SlowDisk;
        bool final=stalled||p?.Phase is "done" or "finalize";
        pauseTask.IsEnabled=!stop&&!final;cancelTask.IsEnabled=!stop&&!final;
        pauseTask.Content=paused?"继续":"暂停";
        var stage=p?.Phase switch {
            "preview"=>"统计所选内容","preflight"=>"复核源文件","download"=>"下载官方安装包","verify"=>"校验安装包",
            "extract"=>"展开并校验","migrate"=>"复制与合并","finalize"=>"最终核对","done"=>"完成",_=>"准备中"
        };
        phase.Text=stalled?"磁盘响应异常，正在停止…":stop?"正在安全停止…":paused?"已暂停":(p?.Side is Side k?Format.SideName(k)+" · ":"")+stage;
        description!.Text=stalled?"等待 Windows 返回当前操作，不会继续批量写入或清理。":
            stop?"等待当前文件关闭并清理本次暂存目录。":p?.Text??"正在读取必要信息…";
        double fraction=Math.Clamp(p?.Fraction??0,0,1);
        percent!.Text=fraction>0?fraction.ToString("P0"):"";
        progressFill.Width=fraction*((progressFill.Parent as FrameworkElement)?.ActualWidth??0);
        var numbers=p is{Total:>0}?Format.Bytes(p.Current)+" / "+Format.Bytes(p.Total)+"    ":"";
        var speed=p is{Rate:>0}?Format.Bytes((long)p.Rate)+"/s    ":"";
        metrics!.Text=numbers+speed+(budget.Throttled?"存储延迟升高，已降速至 ":"工作限速 ")+budget.EffectiveMiB+" MiB/s";
    }

    private void DownloadPrompt()
    {
        var release=Chosen;
        if(release==null||Busy||checking)return;
        // Download-only always uses the official package, never a local ZIP or a world.
        var request=new Request{Version=release.Version,Targets=Selected().Select(t=>new Target{Side=t.Side,Java=Java(t.Side)}).ToArray()};
        var names=request.Targets.Select(t=>release.Resolve(t.Side,t.Java).FileName);
        if(!Ask(this,"只下载以下官方安装包？\n\n"+string.Join("\n",names)+"\n\n保存到 "+Cache+"\n下载完成后保留 ZIP，不安装或迁移。"))return;
        _ = RunJob("仅下载安装包",(pace,report,ct)=>{
            var engine=new Updater(catalog,new Downloads(http,Cache,pace));
            return engine.DownloadOnly(request,report,ct);
        },View.Home,"download",release.Version);
    }
    private async Task Preview()
    {
        if(Busy||checking||Chosen==null)return;
        var selection=Selected();
        foreach(var t in selection)
        {
            if(string.IsNullOrWhiteSpace(t.Source)){Edit(t.Side);return;}
        }
        var request=new Request{Version=Chosen.Version,Targets=selection};
        string client=Library(Side.Client),server=Library(Side.Server);
        var result=await RunJob("预览更新",(pace,report,ct)=>{
            var planner=new Planner(catalog,new Downloads(http,Cache,pace),client,server);
            return planner.Preview(request,report,ct);
        },View.Home);
        if(result==null||leaving)return;
        plan=result;
        Go(View.Review);
    }
    private async Task Execute(bool acknowledged)
    {
        if(plan==null||!acknowledged||Busy||plan.Busy)return;
        var approved=plan;
        plan=null;
        var result=await RunJob("更新 GTNH "+approved.Version,(pace,report,token)=>{
            var engine=new Updater(catalog,new Downloads(http,Cache,pace));
            return engine.Execute(approved,true,report,token);
        },View.Home,"update",approved.Version);
        if(result==null||leaving)return;
        foreach(var completed in result.Targets)
        {
            var side=completed.Side;
            targets[side]=targets[side] with{Source=completed.Destination,Destination="",LocalZip="",BaselineZip="",Mods=[],Configs=[],Worlds=null};
            if(completed.Installed is { } installed)Remember(installed);
            else transient="新目录已生成，需要重新扫描以刷新版本显示。";
        }
        Changed();Render(false);
    }
    private FrameworkElement ReviewPage()
    {
        var p=plan!;
        var migration=p.Sides.Sum(s=>s.MigrationBytes);
        var need=p.Sides.Where(s=>!s.Local).ToArray();
        string net=need.Any(s=>s.DownloadBytes==0)?"大小待确认":Format.Bytes(need.Sum(s=>s.DownloadBytes));
        var view=Stack(Heading("更新预览"),
            Text($"GTNH {p.Version}    ·    下载 {net}    ·    迁移 {Format.Bytes(migration)}    ·    {p.Sides.Sum(s=>s.FileCount):N0} 个文件",14,"Muted").Margin(0,6,0,16),
            Notice("仅在新目录创建实例。迁移大小不含安装包和解压后的整合包。"));
        foreach(var matching in p.Sides.Where(s=>Format.Names.Equals(s.Source.Version,p.Version)))
            view.Children.Add(Notice(Format.SideName(matching.Source.Side)+"版本相同。继续会为这一端创建独立副本，如无需复制可返回取消勾选。",true).Margin(0,8));
        foreach(var note in p.Sides.SelectMany(s=>s.Notes).Distinct())view.Children.Add(Notice(note,true).Margin(0,8));
        foreach(var side in p.Sides)
        {
            var k=side.Source.Side;
            var data=Stack(LineUp(Well(k==Side.Client?"client":"server"),Text(Format.SideName(k),16,null,true),
                Text(side.Source.Version+"    →    "+side.Package.Version,14,"Green",true)),Divider().Margin(0,12,0,6));
            void Add(string label,string value)
            {
                var name=Small(label);name.Width=88;
                data.Children.Add(LineUp(name,Text(value,13.5),null).Margin(0,6));
            }
            Add("原实例",side.Source.Root);Add("新实例",side.Destination);
            Add("安装包",side.Target.LocalZip.Length>0?side.Target.LocalZip:side.Package.FileName+(side.Local?"（已下载）":""));
            if(k==Side.Server&&side.Target.Groups.Contains("world"))Add("世界",side.Source.World!);
            Add("目标盘可用",Format.Bytes(side.FreeSpace));
            if(k==Side.Client&&launcher?.SupportsInstances==true&&!CanLaunch(side.Destination))
                data.Children.Add(Notice("新目录不在启动器的实例库内，完成后需手动导入。",true).Margin(0,8));
            var list=Stack();
            foreach(var total in side.Totals)
                list.Children.Add(LineUp(null,Text(total.Name,13),Small($"{total.Files:N0} 个文件   ·   {Format.Bytes(total.Bytes)}")).Margin(0,5));
            var picked=(side.Target.Worlds??[]).Concat(side.Target.Mods).Concat(side.Target.Configs).ToArray();
            foreach(string item in picked.Take(100))list.Children.Add(Small(item).Margin(2,4));
            if(picked.Length>100)list.Children.Add(Small("其余项目可返回迁移选项查看。"));
            var toggle=Btn($"迁移明细   ·   {side.FileCount:N0} 个文件   ·   {Format.Bytes(side.MigrationBytes)}",
                ()=>list.Visibility=list.IsVisible?Visibility.Collapsed:Visibility.Visible,"down","soft").Margin(0,11);
            list.Visibility=Visibility.Collapsed;
            data.Children.Add(toggle);data.Children.Add(list.Margin(6,7,6));
            view.Children.Add(Block(data,"Card",14,20,17).Margin(0,14));
        }
        var check=Check(false,Text("我已正常关闭选中的游戏或服务器",13));
        check.IsEnabled=!p.Busy;
        var confirm=Btn(p.Busy?"重新检查":p.Same?"创建新副本":"开始更新",()=>{
            if(p.Busy)_ = Preview();else _ = Execute(check.IsChecked==true);
        },"arrow","primary").Margin(9);
        confirm.IsEnabled=p.Busy;
        check.Click+=(_,_)=>confirm.IsEnabled=check.IsChecked==true;
        Foot(check,Btn("返回",()=>Go(View.Home)),confirm);
        return view;
    }
    private FrameworkElement ResultPage()
    {
        var r=last;
        Foot(Small("只保留最近一次任务记录"),Btn("返回更新",()=>Go(View.Home),"back","primary"));
        if(r==null)return Stack(Heading("最近任务"),Notice("暂无任务。完成一次更新或下载后，可以在这里查看结果。").Margin(0,17));
        bool ok=r.Status=="ok",download=r.Kind=="download";
        string title=ok?download?"安装包已下载":"新实例已就绪":r.Status=="cancelled"?"任务已取消":"任务未完成";
        var page=Stack(Heading(title),Small(r.Time.ToString("yyyy.MM.dd HH:mm")+"    ·    GTNH "+r.Version).Margin(0,6,0,18),
            Notice(r.Message,!ok));
        if(ok&&!download)page.Children.Add(Small("下次更新默认使用新实例。再次迁移额外模组或自选配置时，请重新勾选。").Margin(0,12));
        if(!ok)page.Children.Add(Small("已保留原实例。未完成的下载可在下次续传，或从设置中清理。").Margin(0,12));
        foreach(var item in r.Targets)
        {
            var actions=Row(Btn("打开目录",()=>OpenFolder(item.Destination),"folder"),
                !download&&item.Side==Side.Client&&CanLaunch(item.Destination)?Btn("启动新客户端",()=>Launch(item.Destination),"arrow","primary").Margin(9):null);
            var detail=Stack(LineUp(null,Text(Format.SideName(item.Side)+" "+item.To,16,null,true),actions),
                Text(item.Destination,13.5).Margin(0,13),
                Small((download?"安装包":$"已处理 {item.Files:N0} 个文件")+"    ·    "+Format.Bytes(item.Bytes)).Margin(0,4),
                Divider().Margin(0,14,0,6),Small(item.Archive),Text("SHA-256   "+item.Sha256,12,"Muted").Margin(0,4));
            foreach(var note in item.Notes)detail.Children.Add(Text(note,13,"Muted").Margin(0,8));
            page.Children.Add(Block(detail,"Card",14,18,16).Margin(0,15));
        }
        return page;
    }
}
