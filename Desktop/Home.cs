using Microsoft.Win32;
using System.Windows.Input;

namespace Gtnh.Desktop;

internal sealed partial class AppWindow
{
    private FrameworkElement HomePage()
    {
        var r=Chosen;var selected=Selected();
        bool same=r!=null&&selected.Length>0&&selected.All(t=>Found(t.Side)?.Version==r.Version);
        bool ready=selected.Length>0&&r!=null&&!checking&&!Busy;
        var download=Btn("仅下载",DownloadPrompt,"save");download.IsEnabled=ready;
        var preview=Btn(same?"预览新副本":"预览更新",()=>_ = Preview(),"arrow","primary").Margin(9);preview.IsEnabled=ready;
        Foot(LineUp(Glyph("shield",18,"Green").Margin(0,0,7),Small(same?"同版本将创建独立副本":"写入新目录，保留原实例",true),null),download,preview);
        var version=Btn(manual.Length>0?"手动选择版本":"自动选择版本",Versions,"tag");
        version.IsEnabled=!checking;
        version.HorizontalAlignment=HorizontalAlignment.Left;
        var badge=r==null?"无匹配版本":!r.Stable?"测试版":catalog.Offline?"离线清单":manual.Length>0?"稳定版":"最新稳定版";
        var shown=r?.Version??(manual.Length==0?"—":manual);
        var status=Row(Text(shown,shown.Length>7?25:37,"Ink",true),
            Chip(badge,catalog.Offline||r?.Stable!=true).Margin(13));
        var meta=Row(Small(r?.Date.Length>0?"发布于 "+r.Date.Replace('-','.'):"GT: New Horizons"),
            r?.Changelog!=null?Btn("更新日志",()=>Site(r.Changelog),"external","plain").Margin(5):null);
        var visual=Artwork();visual.Height=174;visual.MaxWidth=385;
        var hero=Block(LineUp(Stack(Small("目标版本"),status.Margin(0,3),meta.Margin(0,0,0,9),version).Margin(18,7,0,7),visual,null),
            "Card",16,10,8);
        hero.Background=new LinearGradientBrush(((SolidColorBrush)ColorOf("HeroL")).Color,((SolidColorBrush)ColorOf("HeroR")).Color,0);
        var msg=catalog.Warning??(catalog.Offline&&!checking?"当前使用"+catalog.Source+"，可点击右上角检查最新版本。":null);
        int Count(Target t)=>t.Groups.Length+t.Configs.Length+t.Mods.Length;
        var captions=selected.Select(t=>Format.SideName(t.Side)+" "+Count(t)+" 项").ToArray();
        var groups=selected.SelectMany(t=>Choices.For(t.Side).Where(c=>t.Groups.Contains(c.Key)).Select(c=>c.Title)).ToList();
        var subtitle=groups.Count==0?"为两端分别选择要保留的内容":string.Join("、",groups.Take(3))+(groups.Count>3?"等":"");
        var editOptions=Press(Detail(captions.Length>0?string.Join("　·　",captions):"自定义迁移选项",subtitle,
            Row(Small("自定义"),Glyph("right",15,"Muted").Margin(8)),"sliders",true),()=>Go(View.Options),"plain",true);
        return Stack(LineUp(null,Heading("整合包更新"),Btn("GTNH 官网",()=>Site(CatalogService.DownloadPage),"external","muted")).Margin(0,0,0,17),
            hero,msg==null?null:Notice(msg,catalog.Warning!=null).Margin(0,12),
            LineUp(null,Text("更新对象",15,null,true),Row(Btn(scanning?"扫描中…":"扫描实例",()=>_ = Scan(),"scan","muted"),Small($"已选 {selected.Length} / 2"))).Margin(0,14,0,6),
            Group(SideRow(Side.Client,r),SideRow(Side.Server,r)),Section("迁移内容"),Group(editOptions),
            r==null?Notice(manual.Length>0&&!catalog.Releases.Any(v=>v.Version==manual)
                ?"当前清单中找不到手选的 "+manual+"。请重新检查更新，或点“手动选择版本”更改选择。"
                :"所选版本缺少对应的 Java 包。请更改版本或选择自动匹配。",true).Margin(0,12):null);
    }

    private FrameworkElement SideRow(Side k,Release? r)
    {
        var t=targets[k];var i=Found(k);
        var check=Check(t.Enabled,null,v=>{targets[k]=t with{Enabled=v};Changed();Render(true);})
            .Margin(15,0,3).Hint("更新"+Format.SideName(k));
        var heading=Row(Text(Format.SideName(k),14,null,true),i==null?null:Small(k==Side.Server?"  ·  独立服务端":
            Format.Names.Equals(i.Game,i.Root)?"  ·  独立游戏目录":"  ·  Prism / MultiMC"),
            i?.Busy==true?Chip("占用中",true).Margin(8):null);
        var folder=string.IsNullOrWhiteSpace(t.Source)?"选择本地"+Format.SideName(k)+"目录":t.Source;
        var versions=Row(Text(i?.Version??(t.Source.Length==0?"未选择":"请核对"),13,null,true),
            i!=null&&i.Version!=r?.Version&&t.Enabled&&r!=null?Row(Glyph("arrow",14,"Muted").Margin(7,0,7),Text(r.Version,13,"Green",true)):null);
        versions.HorizontalAlignment=HorizontalAlignment.Right;
        var java=Small((t.LocalZip.Length>0?"本地 ZIP · ":"")+JavaLabel(Java(k),r));java.TextAlignment=TextAlignment.Right;
        var detail=LineUp(Well(k==Side.Client?"client":"server"),Stack(heading,Small(folder,true).Margin(0,4,10)),
            Row(Stack(versions,java.Margin(0,3)),Glyph("right",16,"Muted").Margin(15))).Margin(11,11,12,11);
        if(!t.Enabled)detail.Opacity=.62;
        var edit=Press(detail,()=>Edit(k),"plain",true).Hint("设置"+Format.SideName(k));
        edit.IsEnabled=!scanning;
        return LineUp(check,edit,null);
    }

    private void Popup(string title,double width,double height,Func<Window,FrameworkElement> content)
    {
        var area=SystemParameters.WorkArea;
        var w=new Window{Owner=this,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(width,area.Width-24),Height=Math.Min(height,area.Height-28),
            MinWidth=Math.Min(490,area.Width-24),MinHeight=Math.Min(340,area.Height-28)};
        Configure(w,title);
        w.KeyDown+=(_,e)=>{if(e.Key==Key.Escape)w.Close();};
        w.Content=content(w);
        w.ShowDialog();
    }
    private static FrameworkElement DialogLayout(string title,FrameworkElement body,FrameworkElement? actions=null)
    {
        var dock=new DockPanel {Margin=new Thickness(22,19,22,17)};
        var heading=Text(title,20,null,true).Margin(2,0,0,12);
        DockPanel.SetDock(heading,Dock.Top);dock.Children.Add(heading);
        if(actions!=null)
        {
            var footer=Stack(Divider(),actions.Margin(0,12));
            DockPanel.SetDock(footer,Dock.Bottom);dock.Children.Add(footer);
        }
        dock.Children.Add(Scroll(body.Margin(1,1,7,14)));
        return dock;
    }
    private static FrameworkElement DialogActions(Window w,string label,Action submit,FrameworkElement? left=null)
    {
        var save=Btn(label,submit,null,"primary").Margin(9);
        return LineUp(null,left,Row(Btn("取消",w.Close),save));
    }
    private void ShowNavigation()
    {
        Popup("导航",488,488,w=>{
            var list=Stack();
            foreach(var (view,title,icon) in new[]{(View.Home,"整合包更新","update"),(View.Options,"迁移选项","sliders"),
                (View.History,"最近任务","clock"),(View.Settings,"设置","gear")})
                list.Children.Add(Press(Detail(title,null,null,icon),()=>{w.Close();Go(view);},view==current?"active":"plain",true));
            list.Children.Add(Btn("扫描本地实例",()=>{w.Close();_ = Scan();},"scan").Margin(0,7));
            list.Children.Add(Btn("选择其他实例",()=>{w.Close();PickSide();},"plus").Margin(0,7));
            return DialogLayout("GTNH 更新器",list);
        });
    }
    private void PickSide()
    {
        Popup("选择本地实例",510,345,w=>{
            var choices=Stack();
            foreach(var k in Both)choices.Children.Add(Press(Detail(Format.SideName(k),k==Side.Client?
                "实例根目录、.minecraft 或独立游戏目录":"含 server.properties 的服务端目录",Glyph("right",16,"Muted"),k==Side.Client?"client":"server"),
                ()=>{w.Close();Edit(k);},"plain",true));
            return DialogLayout("选择本地实例",Group(choices));
        });
    }
    private void Versions()
    {
        Popup("选择版本",604,695,w=>{
            var releaseList=Stack();
            var search=new TextBox{ToolTip="输入版本号筛选",MinWidth=120,MaxLength=40};
            var beta=Check(Chosen?.Stable==false,Text("显示测试版",13));
            void Select(string value)
            {
                var before=Chosen?.Version;
                manual=value;
                if(before!=Chosen?.Version && targets.Values.Any(t=>t.Destination.Length>0||t.LocalZip.Length>0))
                {
                    foreach(var side in Both)targets[side]=targets[side] with{Destination="",LocalZip=""};
                    transient="目标版本已切换，本次的输出目录和本地安装包已清空。";
                }
                w.Close();Render(true);
            }
            void Filter()
            {
                releaseList.Children.Clear();
                foreach(var r in catalog.Releases.Where(r=>(r.Stable||beta.IsChecked==true)&&r.Version.Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)))
                {
                    var row=Press(LineUp(Text(r.Version,14,null,true).Margin(4,0,15),Small(Matches(r)?r.Date:"没有匹配的 Java 安装包"),
                        Chip(r.Stable?"稳定版":"测试版",!r.Stable)).Margin(11,7,11,7),()=>Select(r.Version),manual==r.Version?"active":"plain",true);
                    row.IsEnabled=Matches(r);releaseList.Children.Add(row);
                }
                if(releaseList.Children.Count==0)releaseList.Children.Add(Small("没有找到对应的版本。"));
            }
            search.TextChanged+=(_,_)=>Filter();beta.Click+=(_,_)=>Filter();Filter();
            var auto=catalog.Releases.FirstOrDefault(x=>x.Stable&&Matches(x));
            var choose=Press(Detail("自动选择稳定版",auto==null?"暂无匹配版本":"匹配已选端和 Java 类型 · "+auto.Version,
                manual==""?Glyph("check",17,"Green"):null,"update"),()=>Select(""),manual==""?"active":"plain",true);
            return DialogLayout("选择目标版本",Stack(choose,
                LineUp(Text("搜索版本",13,"Muted").Margin(1,0,9),search,beta.Margin(15)).Margin(0,14,0,15),releaseList),
                LineUp(null,Small("清单来源 · "+catalog.Source),Btn("官方清单",()=>Site(CatalogService.GithubSite),"external","muted")));
        });
    }
    private static string? PickPath(Window parent,string label,string value,string kind="folder")
    {
        if(kind is "zip" or "exe")
        {
            var dialog=new OpenFileDialog{Title=label,CheckFileExists=true,Multiselect=false,Filter=kind=="zip"?
                "完整整合包 ZIP|*.zip":"启动器 EXE|*.exe",RestoreDirectory=true};
            if(File.Exists(value))dialog.FileName=value;
            return dialog.ShowDialog(parent)==true?dialog.FileName:null;
        }
        var folder=new OpenFolderDialog{Title=label,Multiselect=false};
        if(Directory.Exists(value))folder.InitialDirectory=value;
        return folder.ShowDialog(parent)==true?folder.FolderName:null;
    }
    private static FrameworkElement Field(Window w,TextBox box,string title,string help,string kind="folder",Func<string,string>? format=null)
    {
        var browse=Btn("",()=>{
            var path=PickPath(w,kind=="parent"?"选择新实例的上级目录":title,box.Text,kind);
            if(path!=null)box.Text=format?.Invoke(path)??path;
        },kind=="zip"?"file":"folder","line","浏览"+title);
        return Stack(Text(title,13.5,null,true).Margin(0,14,0,7),LineUp(null,box,browse.Margin(8)),Small(help).Margin(0,5));
    }

    private static string Clean(string path)=>path.Trim().Trim('"').Trim();
    private void Edit(Side k,Installation? chosen=null)
    {
        if(Busy)return;
        var t=targets[k];
        string header=Format.SideName(k)+"设置";
        Popup(header,676,715,w=>{
            bool differs=chosen!=null&&!Format.Names.Equals(t.Source,chosen.Root);
            var source=new TextBox{Text=chosen?.Root??t.Source};
            var dest=new TextBox{Text=differs?"":t.Destination};
            var zip=new TextBox{Text=t.LocalZip};
            var baseline=new TextBox{Text=differs?"":t.BaselineZip};
            source.TextChanged+=(_,_)=>{dest.Clear();baseline.Clear();};
            var found=installs.Where(s=>s.Side==k).ToArray();
            FrameworkElement? known=null;
            if(found.Length>0)
            {
                var entries=Stack();
                void ShowFound()
                {
                    entries.Children.Clear();
                    foreach(var x in found)
                    {
                        entries.Children.Add(Press(Detail(x.Name+"  ·  "+x.Version,x.Root,null,null,true),()=>{
                            source.Text=x.Root;entries.Children.Clear();},"plain",true));
                    }
                }
                known=Stack(Btn("已识别 "+found.Length+" 个实例    ·    从列表选择",()=>{
                    if(entries.Children.Count==0)ShowFound();else entries.Children.Clear();
                },"list","soft"),entries);
            }
            JavaKind java=t.Java;
            var javaChoices=Row();
            void Modes()
            {
                javaChoices.Children.Clear();
                foreach(var v in new[]{JavaKind.Auto,JavaKind.Legacy,JavaKind.Modern})
                {
                    var mode=v;
                    javaChoices.Children.Add(Btn(JavaLabel(mode,Chosen),()=>{java=mode;Modes();},null,mode==java?"active":"plain"));
                }
            }
            Modes();
            string Suggest(string parent)
            {
                var name=Clean(source.Text);
                if(name.Length==0)return Path.Combine(parent,"GTNH "+(Chosen?.Version??""));
                return Paths.Suggest(Instances.Inspect(name,k),Chosen?.Version??"GTNH",parent);
            }
            var lib=Library(k);
            var body=Stack(known,
                Field(w,source,"原实例目录",k==Side.Client?"选择 Prism 实例根目录或其中的游戏目录。":"选择包含 server.properties 的服务端目录。"),
                Field(w,dest,"新实例目录（可留空）","必须是新目录。留空时"+(lib.Length>0?"使用实例库 "+lib:"在原实例旁创建。"),"parent",Suggest),
                Text("Java 安装包",13.5,null,true).Margin(0,15,0,6),javaChoices,
                Divider().Margin(0,16,0,2),
                Field(w,zip,"本地安装包 ZIP（可选）","留空则自动下载官方整包。","zip"),
                Field(w,baseline,"旧版官方 ZIP（可选）","用于识别旧包默认值，保护新版配置。","zip"));
            void Apply()
            {
                var src=Clean(source.Text);
                var change=t with{Source=src,Java=java,Enabled=true,Destination=Clean(dest.Text),
                    LocalZip=Clean(zip.Text),BaselineZip=Clean(baseline.Text)};
                if(src.Length>0)
                {
                    var install=Instances.Inspect(src,k);
                    change=change with{Source=install.Root};
                    Remember(install);
                }
                else if(change.Destination.Length+change.LocalZip.Length+change.BaselineZip.Length>0)throw new IOException("请先选原实例，或清空本地安装包和新实例目录后使用“仅下载”。");
                if(!Format.Names.Equals(t.Source,change.Source))change=change with{Configs=[],Mods=[],Worlds=null};
                targets[k]=change;editing=k;InvalidatePreview();Changed();w.Close();Render(true);
            }
            return DialogLayout(header,body,DialogActions(w,"保存设置",Apply));
        });
    }
    private void Remember(Installation item)
    {
        installs=installs.Where(i=>!Format.Names.Equals(i.Root,item.Root)).Append(item).OrderBy(i=>i.Side).ThenByDescending(i=>i.LastUsed).ToArray();
    }
}
