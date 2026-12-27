global using System.IO;
global using System.Net.Http;
global using System.Windows;
global using System.Windows.Controls;
global using System.Windows.Media;
global using static Gtnh.Desktop.Ui;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Gtnh.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // No background service, GUI automation, update-on-login or test command line.
        if (args.Length!=0)return 2;
        using var guard=new Mutex(true,@"Local\GTNHUpdater.Desktop.v1",out var unique);
        if(!unique){ Error("GTNH 更新器已经打开。");return 0; }
        try
        {
            RenderOptions.ProcessRenderMode=RenderMode.SoftwareOnly;
            var app=new Application {ShutdownMode=ShutdownMode.OnMainWindowClose};
            app.Resources=new ResourceDictionary{Source=new Uri("/GTNH-Updater;component/Theme.xaml",UriKind.Relative)};
            using var http=CatalogService.CreateClient();
            var storage=AppStorage.Local();
            Paths.OutsideGame(storage.Home);
            var window=new AppWindow(storage,http);
            return app.Run(window);
        }
        catch(Exception e){ Error("无法打开更新器。\n"+Format.Error(e)); return 1; }
    }
}

internal enum View { Home,Options,History,Settings,Review,Working,Done }

internal sealed partial class AppWindow : Window
{
    private readonly AppStorage storage;
    private readonly HttpClient http;
    private readonly CatalogService service;
    private readonly DispatcherTimer persist;
    private readonly StorageGuard guard=new();
    private Task saving=Task.CompletedTask;
    private bool closingSave;
    private string detectedLibrary="";
    private readonly CancellationTokenSource lifetime=new();
    private readonly Dictionary<Side,Target> targets=new();
    private static readonly Side[] Both=[Side.Client,Side.Server];
    private UserSettings settings;
    private Catalog catalog;
    private LauncherInfo? launcher;
    private Installation[] installs=[];
    private string? launcherIssue;
    private string manual="";
    private readonly Grid shell=new();
    private readonly Border rail=new(),bar=new(),bottom=new();
    private readonly ScrollViewer main=Scroll(new Border());
    private readonly ColumnDefinition railWidth=new();
    private bool checking,scanning,dirty,leaving,initialized;
    private bool compact;
    private View current;
    private Side editing;
    private Plan? plan;
    private HistoryEntry? last;
    private string? transient;

    public AppWindow(AppStorage store,HttpClient client)
    {
        storage=store;http=client;settings=store.Settings();
        service=new(http,store);catalog=service.Local();last=storage.History().FirstOrDefault();
        Palette(settings.Theme);Configure(this,"GTNH 更新器");
        var bounds=SystemParameters.WorkArea;
        Width=Math.Min(1190,Math.Max(720,bounds.Width-26));
        Height=Math.Min(824,Math.Max(490,bounds.Height-26));
        MinWidth=Math.Min(788,Width);MinHeight=Math.Min(560,Height);
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        foreach(var side in Both)
        {
            var previous=settings.Saved.FirstOrDefault(t=>t!=null && t.Side==side);
            targets[side]=previous is {Source:not null,Groups:not null,Configs:not null,Mods:not null}
                ?previous with{Destination="",BaselineZip="",LocalZip=""}:Empty(side);
        }
        editing=Selected().FirstOrDefault()?.Side??Side.Client;
        Connect(false);
        persist=new(DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromMilliseconds(1100)};
        persist.Tick+=(_,_)=>Flush();
        shell.ColumnDefinitions.Add(railWidth);
        shell.ColumnDefinitions.Add(new ColumnDefinition());
        shell.Children.Add(rail);
        var body=new DockPanel();
        DockPanel.SetDock(bar,Dock.Top);DockPanel.SetDock(bottom,Dock.Bottom);
        body.Children.Add(bar);body.Children.Add(bottom);body.Children.Add(main);
        Grid.SetColumn(body,1);shell.Children.Add(body);Content=shell;
        compact=Width<980;
        rail.SetResourceReference(Border.BackgroundProperty,"Rail");
        rail.SetResourceReference(Border.BorderBrushProperty,"Line");
        rail.BorderThickness=new(0,0,1,0);
        SourceInitialized+=(_,_)=>SystemEvents.UserPreferenceChanged+=PreferencesChanged;
        Closing+=OnClosing;
        Closed+=(_,_)=>{SystemEvents.UserPreferenceChanged-=PreferencesChanged;lifetime.Cancel();};
        SizeChanged+=(_,e)=>{
            bool small=e.NewSize.Width<980;
            if(small!=compact&&initialized){compact=small;RefreshRail();RefreshBar();}
        };
        KeyDown+=(_,e)=>{
            if(running!=null||scanning)return;
            if(e.Key==Key.F5){e.Handled=true;_ = RefreshCatalog();}
            if(e.Key==Key.OemComma&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;Go(View.Settings);}
            if(e.Key==Key.Escape&&current!=View.Home){e.Handled=true;Go(View.Home);}
        };
        Loaded+=async(_,_)=>{
            initialized=true;
            if(settings.Saved.Any(t=>!string.IsNullOrWhiteSpace(t?.Source))||settings.AutoScan)
                await Scan(settings.AutoScan,false);
            if(settings.CheckOnLaunch&&!leaving)await RefreshCatalog();
        };
        Go(View.Home);
    }
    private static Target Empty(Side side)=>new(){Side=side,Enabled=side==Side.Client,Groups=Choices.Recommended(side)};
    private bool Folded=>compact||settings.SidebarCollapsed;
    private bool Busy=>running!=null||scanning;
    private Target[] Selected()=>Both.Select(k=>targets[k]).Where(t=>t.Enabled).ToArray();
    private Installation? Found(Side k)=>installs.FirstOrDefault(x=>x.Side==k&&Format.Names.Equals(x.Root,targets[k].Source));
    private JavaKind Java(Side k)=>targets[k].Java!=JavaKind.Auto?targets[k].Java:Found(k)?.Java??JavaKind.Modern;
    private static string JavaLabel(JavaKind kind,Release? r)=>kind==JavaKind.Legacy?"Java 8":
        kind==JavaKind.Auto?"自动识别":r?.MaxJava>0?$"Java 17–{r.MaxJava}":"Java 17+";
    private bool Matches(Release r)=>Selected().All(t=>r.Packages.Any(p=>p.Side==t.Side&&p.Java==Java(t.Side)));
    private Release? Chosen=>catalog.Releases.FirstOrDefault(r=>(manual.Length==0?r.Stable:r.Version==manual)&&Matches(r));
    private string Library(Side k)=>k==Side.Server?settings.ServerLibrary:!string.IsNullOrEmpty(settings.ClientLibrary)
        ?settings.ClientLibrary:detectedLibrary;
    private bool CanLaunch(string path)=>launcher is {Connected:true,SupportsInstances:true} &&
        Format.Names.Equals(Path.GetDirectoryName(path),launcher.InstanceRoot);
    private string Cache=>storage.Cache(settings);
    private void Changed()
    {
        dirty=true;
        persist.Stop();persist.Start();
    }
    private void Flush()
    {
        persist.Stop();
        if(!dirty||guard.Held||running!=null)return;
        if(!saving.IsCompleted){persist.Start();return;}
        settings=settings with{Saved=Both.Select(k=>targets[k] with{Destination="",BaselineZip="",LocalZip=""}).ToArray()};
        dirty=false;
        saving=SaveSnapshot(settings);
    }
    private async Task SaveSnapshot(UserSettings snapshot)
    {
        var pace=new WorkPace();
        try
        {
            await Task.Run(()=>{
                guard.Check([storage.Home],pace,default);
                pace.RunIo(()=>storage.Save(snapshot),default);
            });
        }
        catch(Exception e)
        {
            dirty=true;
            if(pace.SlowDisk)guard.Hold();
            if(!leaving && !Busy)
            {
                transient="偏好未写入，当前选择在窗口内保留。"+Format.Error(e);
                Render(true);
            }
        }
    }
    private async Task CloseAfterSave()
    {
        await Task.Yield();
        await saving;
        Flush();
        await saving;
        closingSave=false;
        Close();
    }
    private string[] JobPaths()
    {
        return new[]{storage.Home,Cache,settings.ClientLibrary,settings.ServerLibrary,detectedLibrary}
            .Concat(targets.Values.SelectMany(t=>new[]{t.Source,t.Destination,t.LocalZip,t.BaselineZip}))
            .Where(path=>!string.IsNullOrWhiteSpace(path)).ToArray();
    }
    private void OnClosing(object? sender,CancelEventArgs e)
    {
        if(running!=null)
        {
            e.Cancel=true;
            if(!leaving && Ask(this,"还有任务正在运行，取消并在安全停止后退出？"))
            {leaving=true;CancelTask();}
            return;
        }
        if(closingSave){e.Cancel=true;return;}
        if(leaving){lifetime.Cancel();return;}
        leaving=true;lifetime.Cancel();persist.Stop();
        if(!saving.IsCompleted || (dirty&&!guard.Held))
        {
            e.Cancel=true;closingSave=true;IsEnabled=false;
            _=CloseAfterSave();
        }
    }
    private void PreferencesChanged(object sender,UserPreferenceChangedEventArgs args)
    {
        if(settings.Theme=="system")Dispatcher.BeginInvoke(()=>{
            if(!leaving&&!Busy&&IsLoaded&&settings.Theme=="system"&&
                Dark!=(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is 0))
                ChangeTheme("system",false);
        });
    }
    private void ChangeTheme(string theme,bool save=true)
    {
        settings=settings with{Theme=theme};Palette(theme);TitleBar(this);
        if(save)Changed();
        Render(true);
    }
    private void Connect(bool notify)
    {
        launcherIssue=null;
        try{SetLauncher(Launchers.Find(settings));}
        catch(Exception ex){SetLauncher(null);launcherIssue=Format.Error(ex);}
        if(notify)transient=launcher?.Connected==true?$"已连接 {launcher.Name}。":launcherIssue??"未找到启动器，请在设置中选择。";
    }

    private void SetLauncher(LauncherInfo? info)
    {
        launcher=info;
        detectedLibrary=info is {SupportsInstances:true,Connected:true} && Directory.Exists(info.InstanceRoot)?info.InstanceRoot:"";
    }
    private async Task Scan(bool discover=true,bool notify=true)
    {
        if(Busy||leaving)return;
        scanning=true;
        transient=null;
        if(discover)Render(true);
        try
        {
            var snapshot=settings with{Saved=targets.Values.ToArray()};
            var paths=JobPaths();
            var results=await Task.Run(()=>{
                var pace=new WorkPace();
                guard.Check(paths,pace,lifetime.Token);
                return Launchers.Scan(snapshot,launcher,discover,lifetime.Token);
            },lifetime.Token);
            if(leaving)return;
            installs=results;
            if(discover)
            {
                bool initial=targets.Values.All(t=>string.IsNullOrEmpty(t.Source));
                foreach(var k in Both)
                {
                    if(targets[k].Source.Length>0)continue;
                    var lib=Library(k);
                    var match=results.FirstOrDefault(x=>x.Side==k&&Format.Names.Equals(Path.GetDirectoryName(x.Root),lib))
                        ??results.FirstOrDefault(x=>x.Side==k);
                    if(match!=null)targets[k]=targets[k] with{Source=match.Root,Enabled=initial||targets[k].Enabled};
                    else if(initial&&results.Length>0)targets[k]=targets[k] with{Enabled=false};
                }
                if(notify)transient=$"已找到 {results.Length} 个 GTNH 实例。请核对需要更新的目录。";
            }
        }
        catch(Exception e){if(!leaving)transient="扫描未完成。"+Format.Error(e);}
        finally{scanning=false;if(!leaving)Render(true);}
    }
    private async Task RefreshCatalog()
    {
        if(checking||Busy||leaving)return;
        checking=true;transient=null;Render(true);
        try
        {
            var result=await Task.Run(async()=>{
                var pace=new WorkPace();
                guard.Check([storage.Home],pace,lifetime.Token);
                return await service.Refresh(lifetime.Token,pace);
            },lifetime.Token);
            if(leaving)return;
            catalog=result;
            if(manual.Length>0&&!result.Releases.Any(r=>r.Version==manual))manual="";
        }
        catch(Exception e)
        {
            if(e is SlowStorageException && !guard.Held)guard.Hold();
            if(!leaving)transient=Format.Error(e);
        }
        finally{checking=false;if(!leaving)Render(true);}
    }
    private void Launch(string? path=null)
    {
        if(launcher==null||Busy)return;
        if(path!=null&&(!CanLaunch(path)||!Ask(this,$"使用 {launcher.Name} 启动新客户端？\n\n{path}\n\n不会自动进入世界或连接服务器。")))return;
        var command=Launcher.Command(launcher,path);
        using var process=Process.Start(command)??throw new IOException("无法打开启动器。");
        transient="已请求打开 "+launcher.Name+"。";Render(true);
    }
    private static void Site(string url)
    {
        var uri=new Uri(url);
        if(uri.Scheme!="https"||uri.Host is not ("github.com" or "www.gtnewhorizons.com" or "dotnet.microsoft.com"))
            throw new InvalidDataException("未知链接。");
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});
    }
    private static void OpenFolder(string path)
    {
        var folder=Paths.Full(path);
        if(!Directory.Exists(folder))throw new IOException("目录不存在。");
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"))
            {UseShellExecute=false,ArgumentList={folder}});
    }
    private void Go(View page)
    {
        if(Busy&&page!=View.Working)return;
        if(page!=View.Review)plan=null;
        transient=null;current=page;
        if(page==View.Options&&!targets[editing].Enabled)editing=Selected().FirstOrDefault()?.Side??editing;
        Render(false);
    }
    private void Render(bool keep)
    {
        if(leaving)return;
        double old=keep?main.VerticalOffset:0;
        RefreshRail();RefreshBar();
        main.IsEnabled=!scanning;
        bottom.Child=null;
        var page=current switch{
            View.Options=>OptionsPage(),View.Settings=>SettingsPage(),View.Review=>ReviewPage(),
            View.History or View.Done=>ResultPage(),View.Working=>ProgressPage(),_=>HomePage()
        };
        var content=Stack(transient!=null?Notice(transient).Margin(0,0,0,14):null,page);
        content.VerticalAlignment=VerticalAlignment.Top;
        content.MaxWidth=860;
        main.Content=content.Margin(30,22,30,28);
        main.ScrollToVerticalOffset(old);
    }
    private void Foot(UIElement? left,params UIElement[] buttons)
    {
        var frame=LineUp(null,left,Row(buttons));
        frame.MaxWidth=860;
        bottom.Child=Block(Stack(Divider(),frame.Margin(0,13,0,14)),"Surface",0,30,0,false);
    }
    private void RefreshBar()
    {
        var label=current switch{View.Options=>"迁移选项",View.Settings=>"设置",View.History=>"最近任务",
            View.Review=>"更新预览",View.Working=>"正在处理",View.Done=>"任务结果",_=>"整合包更新"};
        var toggle=Btn("",
            ()=>{if(compact){ShowNavigation();return;}settings=settings with{SidebarCollapsed=!settings.SidebarCollapsed};Changed();RefreshRail();},
            "panel","plain",compact?"展开导航":"收起或展开侧栏");
        var time=checking?"正在检查版本…":catalog.Offline?catalog.Source:"上次检查 "+catalog.Checked?.ToString("HH:mm");
        var update=Btn("检查更新",()=>_ = RefreshCatalog(),"update","muted");
        update.IsEnabled=!checking && !Busy;
        var head=LineUp(Row(toggle,Text("│",12,"Muted").Margin(10,0,10),Text(label,13.5,null,true)),null,
            Busy?null:current==View.Home?Row(Small(time),update.Margin(6)):Btn("GTNH 官网",()=>Site(CatalogService.DownloadPage),"external","muted"));
        head.IsEnabled=!Busy;
        bar.Child=head.Margin(21,9,17,7);
    }
    private void RefreshRail()
    {
        railWidth.Width=new GridLength(Folded?66:222);
        var nav=new DockPanel{Margin=new Thickness(Folded?10:12,18,Folded?10:12,13),IsEnabled=!Busy};
        var top=Stack(Folded?Logo().Margin(0,2,0,18):Row(Logo(),Text("GTNH 更新器",16,"Ink",true).Margin(11)).Margin(9,3,0,22));
        Button Item(string text,string key,Action act,bool selected=false,string? hint=null)
        {
            var b=Press(Folded?Glyph(key,18):LineUp(Glyph(key).Margin(0,0,11),Text(text,13.5,null,selected,true),null),
                act,selected?"active":"plain",!Folded);
            b.Padding=new Thickness(Folded?5:11,8,Folded?5:10,8);b.Margin=new Thickness(0,1,0,1);
            b.HorizontalAlignment=HorizontalAlignment.Stretch;
            return b.Hint(hint??text);
        }
        top.Children.Add(Item("整合包更新","update",()=>Go(View.Home),current is View.Home or View.Review or View.Done or View.Working));
        top.Children.Add(Item("迁移选项","sliders",()=>Go(View.Options),current==View.Options));
        top.Children.Add(Item("最近任务","clock",()=>Go(View.History),current==View.History));
        var scan=Btn("",()=>_ = Scan(),"scan","muted","扫描本地实例");
        top.Children.Add(Folded?scan.Margin(0,14):LineUp(null,Small("本地实例"),scan).Margin(11,20,1,5));
        DockPanel.SetDock(top,Dock.Top);nav.Children.Add(top);
        bool active=launcher?.Connected==true;
        var lower=Stack(Item(active?launcher!.Name:"连接启动器",active?"layers":"plus",()=>{
            if(active)Launch();else Go(View.Settings);}),
            Item("设置","gear",()=>Go(View.Settings),current==View.Settings),Divider().Margin(4,10,4,10),
            Folded?Btn("",()=>ChangeTheme(Dark?"light":"dark"),Dark?"sun":"moon","plain","切换明暗"):
                LineUp(Themes(false),null,Text("v"+AppVersion,11.5,"Muted").Margin(0,0,6)));
        DockPanel.SetDock(lower,Dock.Bottom);nav.Children.Add(lower);
        var found=Stack();
        if(!Folded)foreach(var inst in installs)
            found.Children.Add(Item(inst.Name,inst.Side==Side.Client?"client":"server",()=>Edit(inst.Side,inst),false,inst.Root));
        found.Children.Add(Item("选择其他实例","plus",PickSide));
        if(installs.Length==0&&!Folded)found.Children.Add(Small(settings.AutoScan?"可以手动选择实例目录":"按需扫描，无后台监控").Margin(12,7,4,6));
        nav.Children.Add(Scroll(found));
        rail.Child=nav;
    }
    private static string AppVersion=>typeof(AppWindow).Assembly.GetName().Version!.ToString(3);
    private FrameworkElement Themes(bool labels)
    {
        var strip=Row();
        foreach(var (key,icon,name) in new[]{("system","auto","跟随系统"),("light","sun","亮色"),("dark","moon","暗色")})
        {
            var b=Btn(labels?name:"",()=>ChangeTheme(key),icon,settings.Theme==key?"active":"plain",name);
            b.Padding=new Thickness(labels?10:7,5,labels?10:7,5);strip.Children.Add(b);
        }
        return Block(strip,"Soft",10,3,3,false);
    }
}
