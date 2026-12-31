namespace Gtnh.Desktop;

internal sealed partial class AppWindow
{
    private FrameworkElement SettingsPage()
    {
        var linked=launcher?.Connected==true;
        var profile=launcher?.SupportsInstances==true;
        var prefs=Group(
            Detail("外观","亮色、暗色或跟随 Windows",Themes(true)),
            Toggle("启动时检查版本","只刷新官方版本清单，不会自动安装",settings.CheckOnLaunch,b=>settings=settings with{CheckOnLaunch=b}),
            Toggle("启动时扫描实例库","默认关闭。手动扫描随时可用",settings.AutoScan,b=>settings=settings with{AutoScan=b}));
        var launcherControl=Group(
            Detail((launcher?.Name??"Prism Launcher")+" "+(launcher?.Version??""),launcher?.Exe??
                (settings.LauncherOff?"已断开联动":"没有识别到启动器，可手动指定程序。"),
                linked?Btn("打开",()=>Launch(),"external"):null,"layers"),
            profile?Detail("启动器数据目录",launcher!.DataRoot,Btn("更改",()=>ConfigureLauncher("data"),"folder")):null,
            profile?Detail("启动器使用的实例库",launcher!.InstanceRoot):null,
            Row(Btn("自动检测",()=>ConfigureLauncher("detect"),"scan"),
                Btn("选择程序",()=>ConfigureLauncher("pick"),"folder").Margin(9),
                launcher!=null?Btn("断开",()=>ConfigureLauncher("off"),null,"muted").Margin(8):null).Margin(12,8,10,8));
        var libraries=Group(Both.Select(side=>{
            string saved=side==Side.Client?settings.ClientLibrary:settings.ServerLibrary;
            string effective=Library(side);
            return Detail(Format.SideName(side)+"实例库",effective.Length==0?"默认在旧实例旁创建":effective,
                Row(saved.Length>0?Btn("还原",()=>SetLibrary(side,true),null,"muted"):null,
                    Btn("选择",()=>SetLibrary(side,false),"folder")));
        }).ToArray());
        string path=Cache;
        var store=Group(Detail("安装包目录",path,Row(Btn("打开",()=>{Paths.OutsideGame(path);Directory.CreateDirectory(path);OpenFolder(path);},"folder","muted"),
                Btn("更改",()=>SetCache(false)),settings.Cache!=""?Btn("还原",()=>SetCache(true),null,"muted"):null)),
            Detail("临时下载","仅清理程序标记的临时文件。主动下载及手选文件继续保留。",Btn("检查",CheckCache,"drive")));
        var note=profile?"按实例启动要求新客户端位于启动器实际使用的实例库下。":"可连接 Prism、MultiMC、PolyMC 或其他 EXE。其他启动器仅支持打开程序。";
        return Stack(Heading("设置"),Small("设置只保存在这台电脑上。").Margin(0,5,0,16),prefs,
            LineUp(null,Text("启动器联动",15,null,true),Chip(linked?"已连接":"未连接",!linked)).Margin(0,21,0,10),
            launcherIssue==null?null:Notice(launcherIssue,true).Margin(0,0,0,8),launcherControl,Small(note).Margin(2,8),
            Section("实例库"),libraries,Small("选择存放多个实例的上级目录，不会改写启动器配置。").Margin(2,8),
            Section("下载与存储"),store,Small("一次只处理一个任务。更新完成后清理临时包，仅保留一条任务记录。").Margin(2,8),
            Section("关于"),Group(Detail("GTNH 更新器  v"+AppVersion,"独立社区工具 · Windows x64 · 原生桌面界面",Btn("官网",()=>Site(CatalogService.DownloadPage),"external"))));
    }

    private FrameworkElement Toggle(string title,string subtitle,bool active,Action<bool> update)
        =>Check(active,Stack(Text(title,14,null,true),Small(subtitle).Margin(0,3)),b=>{update(b);Changed();}).Margin(14,13,12,13);

    private void ConfigureLauncher(string action)
    {
        UserSettings next=settings;
        if(action=="detect")next=settings with{LauncherExe="",LauncherData="",LauncherOff=false};
        if(action=="off")next=settings with{LauncherExe="",LauncherData="",LauncherOff=true};
        if(action=="pick")
        {
            var exe=PickPath(this,"选择可信的启动器程序",launcher?.Exe??"","exe");
            if(exe==null)return;
            Paths.OutsideGame(Path.GetDirectoryName(exe)!);
            next=settings with{LauncherExe=exe,LauncherData="",LauncherOff=false};
        }
        if(action=="data"&&launcher!=null)
        {
            var chosen=PickPath(this,"选择含启动器配置文件的目录",launcher.DataRoot);
            if(chosen==null)return;
            var name=Path.GetFileNameWithoutExtension(launcher.Exe)+".cfg";
            if(!File.Exists(Path.Combine(chosen,name)))throw new IOException("这里找不到 "+name+"，请选择启动器的数据根目录。");
            next=settings with{LauncherExe=launcher.Exe,LauncherData=chosen,LauncherOff=false};
        }
        SetLauncher(Launchers.Find(next));
        settings=next;launcherIssue=null;Changed();Render(true);
    }
    private void SetLibrary(Side side,bool reset)
    {
        var folder=reset?"":PickPath(this,"选择包含多个"+Format.SideName(side)+"实例的文件夹",Library(side));
        if(folder==null)return;
        if(!reset)
        {
            folder=Paths.Full(folder);Paths.OutsideGame(folder);
            if(Paths.Overlap(folder,Cache))throw new IOException("请将实例库和下载目录分开。");
        }
        settings=side==Side.Client?settings with{ClientLibrary=folder}:settings with{ServerLibrary=folder};
        Changed();Render(true);
    }
    private void SetCache(bool reset)
    {
        string location="";
        if(!reset)
        {
            var root=PickPath(this,"选择下载位置，程序会创建 GTNH-Packages 子目录",Path.GetDirectoryName(Cache)??"");
            if(root==null)return;
            location=Path.Combine(Paths.Full(root),"GTNH-Packages");
            Paths.OutsideGame(location);
            if(installs.Any(i=>Paths.Overlap(location,i.Root))||Both.Any(k=>Library(k).Length>0&&Paths.Overlap(location,Library(k))))
                throw new IOException("下载目录不能与实例或实例库重叠。");
        }
        settings=settings with{Cache=location};Changed();Render(true);
    }
    private async void CheckCache()
    {
        var path=Cache;
        var files=await RunJob("检查缓存",(control,_,ct)=>{
            control.Check(ct);
            var items=new Downloads(http,path,control).List(catalog);
            return Task.FromResult(items);
        },View.Settings);
        if(files==null||leaving)return;
        var selected=targets.Values.SelectMany(t=>new[]{t.LocalZip,t.BaselineZip})
            .Where(p=>p.Length>0).ToHashSet(Format.Names);
        var scratch=files.Where(f=>f.Temporary&&!selected.Contains(Path.Combine(path,f.Name))).ToArray();
        var msg=$"已管理 {files.Length} 个文件，共 {Format.Bytes(files.Sum(f=>f.Bytes))}。\n可清理的临时文件 {scratch.Length} 个，共 {Format.Bytes(scratch.Sum(f=>f.Bytes))}。";
        if(scratch.Length==0){MessageBox.Show(this,msg,"安装包目录",MessageBoxButton.OK,MessageBoxImage.Information);return;}
        if(Ask(this,msg+"\n\n确认清理这些临时文件？未完成的下载会失去续传进度。"))
        {
            var ok=await RunJob("清理临时下载",async (control,_,ct)=>{
                var deleted=await new Downloads(http,path,control).ClearTemporary(catalog,scratch,ct);
                return deleted==scratch.Length?$"已清理 {deleted} 个临时文件。":
                    $"已清理 {deleted} 个临时文件，另外 {scratch.Length-deleted} 个文件已变化或无法确认，未删除。";
            },View.Settings);
            if(ok!=null&&!leaving){transient=ok;Render(true);}
        }
    }

    private FrameworkElement OptionsPage()
    {
        var k=editing;
        var t=targets[k];
        var choices=Choices.For(k);
        var tabs=Row();
        foreach(var s in Both)tabs.Children.Add(Btn(Format.SideName(s),()=>{editing=s;Render(false);},
            s==Side.Client?"client":"server",k==s?"active":"plain"));
        void Preset(bool recommended)
        {
            targets[k]=t with{Groups=recommended?Choices.Recommended(k):[],Worlds=null,Mods=[],Configs=[]};
            Changed();Render(true);
        }
        var page=Stack(Heading("迁移选项"),Small("为两端分别选择要带到新实例的内容。原实例始终保留。").Margin(0,6,0,19),
            LineUp(Block(tabs,"Soft",10,3,3,false),null,Row(Btn("恢复推荐",()=>Preset(true),"update","muted"),Btn("清空选择",()=>Preset(false),null,"muted"))),
            LineUp(null,Small((Found(k)?.Name??"尚未选择原实例")+$"   ·   已选 {t.Groups.Length} / {choices.Length} 类",true),
                Btn("实例设置",()=>Edit(k),"gear","muted")).Margin(0,10));
        if(!t.Enabled)page.Children.Add(Notice("首页尚未勾选这一端。本页的选择将在勾选后生效。").Margin(0,6));
        foreach(var section in choices.GroupBy(c=>c.Section))
        {
            page.Children.Add(Section(section.Key));
            var rows=new List<UIElement>();
            foreach(var option in section)
            {
                var c=option;
                bool included=t.Groups.Contains(c.Key);
                var change=Check(included,Stack(Text(c.Title,14,null,true),Small(c.Detail).Margin(0,4,10)),b=>{
                    var groups=t.Groups.Where(v=>v!=c.Key).ToList();
                    if(b)groups.Add(c.Key);
                    targets[k]=t with{Groups=groups.ToArray(),Worlds=c.Key=="worlds"&&!b?null:t.Worlds};
                    Changed();Render(true);
                });
                Button? select=null;
                if(c.Key=="worlds")
                {
                    select=Btn(t.Worlds==null?"全部世界":$"已选 {t.Worlds.Length} 个",()=>_ = PickExtras("worlds"),"down");
                    select.IsEnabled=t.Source.Length>0;
                }
                rows.Add(LineUp(null,change,select).Margin(15,13,12,13));
            }
            page.Children.Add(Group(rows.ToArray()));
        }
        Button Extra(string kind,string title,string help,int count)
        {
            var b=Press(Detail(title,help,Row(Small(count==0?"未选择":$"{count} 项"),Glyph("right",16,"Muted").Margin(8))),
                ()=>_ = PickExtras(kind),"plain",true);
            b.IsEnabled=t.Source.Length>0;
            return b;
        }
        page.Children.Add(Section("高级选项"));
        page.Children.Add(Group(Extra("configs","自选模组配置","逐个选择。新版已有配置时按同名键合并。",t.Configs.Length),
            Extra("mods","额外模组","只带入选中的 JAR。可检查重复模组和版本冲突。",t.Mods.Length)));
        page.Children.Add(Small("自选项目需要先指定原实例。日志、崩溃报告与缓存默认跳过。").Margin(2,10));
        Foot(Small("偏好自动保存"),Btn("返回更新",()=>Go(View.Home),"back","primary"));
        return page;
    }

    private async Task PickExtras(string type)
    {
        var k=editing;var t=targets[k];
        var title=type=="worlds"?"选择单人世界":type=="mods"?"选择额外模组":"选择模组配置";
        SourceDetails? loaded=await RunJob("读取可选项目", (control,_,ct)=>{
            var original=Instances.Inspect(t.Source,k);
            var result=type switch {
                "worlds"=>new SourceDetails(Choices.Worlds(original,control,ct),[],[]),
                "configs"=>new SourceDetails([],Choices.Configs(original,control,ct).Order(Format.Names).ToArray(),[]),
                _=>new SourceDetails([],[],ModInventory.Read(original.Game,control,ct))
            };
            return Task.FromResult(result);
        },View.Options);
        if(loaded==null||leaving)return;
        var list=type=="worlds"?loaded.Worlds:type=="mods"?loaded.Mods.Select(m=>m.File).ToArray():loaded.Configs;
        var modMap=loaded.Mods.ToDictionary(m=>m.File,Format.Names);
        var selected=(type=="worlds"?(t.Worlds??list):type=="mods"?t.Mods:t.Configs).Intersect(list,Format.Names).ToHashSet(Format.Names);
        Popup(title,680,690,w=>{
            var search=new TextBox{MaxLength=160};
            var status=Small("");var view=Stack();int page=0;const int size=12;
            void Status()=>status.Text=$"已选 {selected.Count} / {list.Length}";
            void Fill()
            {
                Status();view.Children.Clear();
                string keyword=search.Text.Trim();
                var filtered=list.Where(item=>item.Contains(keyword,StringComparison.OrdinalIgnoreCase) ||
                    modMap.TryGetValue(item,out var m)&&m.Ids.Any(id=>id.Contains(keyword,StringComparison.OrdinalIgnoreCase))).ToArray();
                if(filtered.Length==0)view.Children.Add(Small(list.Length==0?"未发现可选项目。":"没有符合搜索的项目。").Margin(0,10));
                foreach(string item in filtered.Skip(page*size).Take(size))
                {
                    var mod=modMap.GetValueOrDefault(item);
                    string? info=mod==null?null:(mod.Duplicate?"存在多个版本　":"")+string.Join(", ",mod.Ids);
                    var box=Check(selected.Contains(item),Stack(Text(item,13.5),string.IsNullOrWhiteSpace(info)?null:
                        Text(info,12,mod?.Duplicate==true?"Warm":"Muted")));
                    box.Click+=(_,_)=>{
                        if(box.IsChecked==true)
                        {
                            var other=mod==null?null:selected.FirstOrDefault(n=>ModInventory.Conflicts(modMap[n],mod));
                            if(other!=null){box.IsChecked=false;Error("已选择同一模组的其他版本。\n"+other,w);return;}
                            selected.Add(item);
                        }
                        else selected.Remove(item);
                        Status();
                    };
                    view.Children.Add(box.Margin(4,9,2,9));
                }
                if(filtered.Length>size)
                {
                    var prev=Btn("上页",()=>{page--;Fill();},"back");
                    var next=Btn("下页",()=>{page++;Fill();},"arrow");
                    prev.IsEnabled=page>0;next.IsEnabled=(page+1)*size<filtered.Length;
                    view.Children.Add(LineUp(prev,Text($"   第 {page+1} / {(filtered.Length+size-1)/size} 页",13,"Muted"),next).Margin(0,11));
                }
            }
            search.TextChanged+=(_,_)=>{page=0;Fill();};Fill();
            var form=Stack(LineUp(Small("搜索").Margin(0,0,10),search,
                Row(type=="worlds"?Btn("全选",()=>{selected.UnionWith(list);Fill();},null,"muted"):null,
                    Btn("清空",()=>{selected.Clear();Fill();},null,"muted"))),
                type=="mods"?Small("请选择自行添加的模组。新版已有的模组会按名称和 ID 检查冲突。").Margin(0,9):null,view.Margin(0,7));
            void Save()
            {
                var values=selected.Order(Format.Names).ToArray();
                if(type=="worlds")
                {
                    var groups=t.Groups.Where(x=>x!="worlds").ToList();
                    if(values.Length>0)groups.Add("worlds");
                    targets[k]=t with{Groups=groups.ToArray(),Worlds=values.Length==0||values.Length==list.Length?null:values};
                }
                else targets[k]=type=="mods"?t with{Mods=values}:t with{Configs=values};
                Changed();w.Close();Render(true);
            }
            return DialogLayout(title,form,DialogActions(w,"完成",Save,status));
        });
    }
}
