using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Xml.Linq;
using Microsoft.Win32;
using ShapePath=System.Windows.Shapes.Path;

namespace Gtnh.Desktop;

internal static class Ui
{
    public static bool Dark {get;private set;}
    public static Brush ColorOf(string key)=>(Brush)Application.Current.Resources[key];
    static SolidColorBrush Solid(string hex)
    {
        var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
    public static void Palette(string theme)
    {
        Dark=theme=="dark" || theme=="system" &&
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is 0;
        void Set(string key,string light,string dark)=>Application.Current.Resources[key]=Solid(Dark?dark:light);
        Set("Surface","#FFFFFF","#1D1D1D"); Set("Rail","#F7F7F8","#171717");
        Set("Card","#FFFFFF","#232323"); Set("Ink","#1E2021","#F1F2F3");
        Set("Muted","#686F78","#ACAFB6"); Set("Soft","#F5F6F6","#2D2D2D");
        Set("Active","#E9EAEA","#303132"); Set("Line","#E1E4E6","#3B3C3E");
        Set("Green","#08795A","#7CE7B9"); Set("Tint","#E4F6ED","#183B31");
        Set("Warm","#97500D","#F0BA7B"); Set("Sand","#FFF4E4","#3D2F21");
        Set("HeroL","#FCFCFB","#242424"); Set("HeroR","#EDF5F1","#22302C");
    }
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle,int attr,ref int val,int size);
    public static void TitleBar(Window window)
    {
        var handle=new WindowInteropHelper(window).Handle;
        if(handle==IntPtr.Zero)return;
        int enabled=Dark?1:0;
        DwmSetWindowAttribute(handle,20,ref enabled,4);
    }

    public static void Configure(Window w,string caption)
    {
        w.Title=caption;
        w.FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI, Microsoft YaHei");
        w.FontSize=14;
        w.UseLayoutRounding=true;
        w.SnapsToDevicePixels=true;
        TextOptions.SetTextFormattingMode(w,TextFormattingMode.Display);
        w.SetResourceReference(Control.ForegroundProperty,"Ink");
        w.SetResourceReference(Control.BackgroundProperty,"Surface");
        w.SourceInitialized+=(_,_)=>TitleBar(w);
    }
    public static void Error(string error,Window? owner=null)
    {
        if(owner is {IsVisible:true})MessageBox.Show(owner,error,"GTNH 更新器",MessageBoxButton.OK,MessageBoxImage.Information);
        else MessageBox.Show(error,"GTNH 更新器",MessageBoxButton.OK,MessageBoxImage.Information);
    }
    public static bool Ask(Window owner,string msg)=>MessageBox.Show(owner,msg,"GTNH 更新器",MessageBoxButton.YesNo,
        MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    public static T Margin<T>(this T element,double left=0,double top=0,double right=0,double bottom=0) where T:FrameworkElement
    { element.Margin=new Thickness(left,top,right,bottom);return element; }
    public static T Hint<T>(this T element,string? info) where T:FrameworkElement
    {
        if(!string.IsNullOrEmpty(info)){element.ToolTip=info;AutomationProperties.SetName(element,info);}
        return element;
    }
    public static TextBlock Text(string? s,double size=14,string? tone=null,bool bold=false,bool trim=false)
    {
        var t=new TextBlock{Text=s??"",FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
            VerticalAlignment=VerticalAlignment.Center,TextWrapping=trim?TextWrapping.NoWrap:TextWrapping.Wrap,
            TextTrimming=trim?TextTrimming.CharacterEllipsis:TextTrimming.None};
        if(tone!=null)t.SetResourceReference(TextBlock.ForegroundProperty,tone);
        if(trim && !string.IsNullOrEmpty(s))t.ToolTip=s;
        return t;
    }
    public static TextBlock Small(string? s,bool trim=false)=>Text(s,12.5,"Muted",false,trim);
    public static TextBlock Heading(string s)=>Text(s,25,"Ink",true);
    public static TextBlock Section(string s)=>Text(s,15,"Ink",true).Margin(0,22,0,11);
    public static Border Space(double h=10)=>new(){Height=h};
    public static StackPanel Stack(params UIElement?[] items)
    {
        var stack=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        foreach(var item in items)if(item!=null)stack.Children.Add(item);
        return stack;
    }
    public static StackPanel Row(params UIElement?[] items)
    {
        var p=Stack(items);
        p.Orientation=Orientation.Horizontal;
        return p;
    }
    public static Grid LineUp(UIElement? left,UIElement? flexible,UIElement? right)
    {
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        void Put(UIElement? item,int i){if(item!=null){ Grid.SetColumn(item,i);grid.Children.Add(item); }}
        Put(left,0);Put(flexible,1);Put(right,2);return grid;
    }
    public static Border Block(UIElement? element,string fill="Card",double radius=13,double x=16,double y=14,bool border=true)
    {
        var box=new Border{Child=element,Padding=new Thickness(x,y,x,y),CornerRadius=new CornerRadius(radius),
            BorderThickness=new Thickness(border?1:0)};
        box.SetResourceReference(Border.BackgroundProperty,fill);
        box.SetResourceReference(Border.BorderBrushProperty,"Line");
        return box;
    }
    public static Border Divider()=>Block(null,"Line",0,0,0,false).HeightOf(1);
    public static T HeightOf<T>(this T t,double h) where T:FrameworkElement {t.Height=h;return t;}
    public static Border Group(params UIElement?[] items)
    {
        var list=Stack();
        foreach(var item in items)if(item!=null)
        {
            if(list.Children.Count>0)list.Children.Add(Divider());
            list.Children.Add(item);
        }
        return Block(list,"Card",14,4,4);
    }
    public static Border Chip(string text,bool warn=false)
    {
        var tag=Block(Row(Text("●",8,warn?"Warm":"Green").Margin(0,0,5),Text(text,12,warn?"Warm":"Green",true)),
            warn?"Sand":"Tint",12,9,4,false);
        tag.VerticalAlignment=VerticalAlignment.Center;
        return tag;
    }
    public static Border Notice(string msg,bool warn=false)
    {
        string tone=warn?"Warm":"Green";
        return Block(LineUp(Glyph(warn?"alert":"info",17,tone).Margin(0,0,10),Text(msg,13,tone),null),
            warn?"Sand":"Tint",10,14,11,false);
    }
    public static FrameworkElement Detail(string title,string? sub,UIElement? right=null,string? icon=null,bool trim=false)
        =>LineUp(icon==null?null:Well(icon),Stack(Text(title,14,null,true,trim),string.IsNullOrEmpty(sub)?null:
            Small(sub,trim).Margin(0,4,8)),right).Margin(13,12,11,12);
    public static Border Well(string name)=>Block(Glyph(name,18),"Soft",10,11,11,false).Margin(0,0,13);
    public static Button Btn(string caption,Action action,string? icon=null,string mode="line",string? hint=null)
    {
        var glyph=icon==null?null:Glyph(icon,16);
        var label=string.IsNullOrEmpty(caption)?null:Text(caption,13.5,null,mode=="primary"||mode=="active");
        if(glyph!=null&&label!=null)glyph.Margin=new Thickness(0,0,8,0);
        var b=Press(Row(glyph,label),action,mode);
        if(label==null)b.Padding=new Thickness(7);
        return b.Hint(hint??caption);
    }
    public static Button Press(UIElement content,Action action,string mode="plain",bool whole=false)
    {
        var b=new Button{Content=content,HorizontalContentAlignment=whole?HorizontalAlignment.Stretch:HorizontalAlignment.Center,
            VerticalContentAlignment=VerticalAlignment.Center,Padding=whole?new Thickness(0):new Thickness(12,7,12,7),
            VerticalAlignment=VerticalAlignment.Center};
        if(mode=="primary")
        {
            b.SetResourceReference(Control.BackgroundProperty,"Ink");
            b.SetResourceReference(Control.ForegroundProperty,"Surface");
            b.Padding=new Thickness(16,9,16,9);
        }
        else if(mode=="active")b.SetResourceReference(Control.BackgroundProperty,"Active");
        else if(mode=="line")b.SetResourceReference(Control.BorderBrushProperty,"Line");
        else if(mode=="soft")b.SetResourceReference(Control.BackgroundProperty,"Soft");
        else if(mode=="muted")b.SetResourceReference(Control.ForegroundProperty,"Muted");
        b.Click+=(_,_)=>{try{action();}catch(Exception e){Error(Format.Error(e),Window.GetWindow(b));}};
        return b;
    }
    public static CheckBox Check(bool value,UIElement? caption,Action<bool>? act=null)
    {
        var b=new CheckBox{IsChecked=value,Content=caption,Padding=new Thickness(caption==null?0:12,0,0,0),
            VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Stretch};
        if(act!=null)b.Click+=(_,_)=>act(b.IsChecked==true);
        return b;
    }
    public static ScrollViewer Scroll(UIElement view)=>new(){Content=view,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        HorizontalContentAlignment=HorizontalAlignment.Stretch,CanContentScroll=false};

    static Stream Asset(string name)=>typeof(Ui).Assembly.GetManifestResourceStream("Gtnh.Desktop.Art."+name)
        ??throw new InvalidDataException("内置图形资源缺失。");
    private static readonly Lazy<Dictionary<string,string>> PathsData=new(()=>{
        using var stream=Asset("paths.json");
        return JsonSerializer.Deserialize<Dictionary<string,string>>(stream)!;
    });
    private static readonly Dictionary<string,Geometry> icons=new();
    public static FrameworkElement Glyph(string key,double size=18,string? tone=null)
    {
        if(!icons.TryGetValue(key,out var geo))
        {
            geo=Geometry.Parse(PathsData.Value.GetValueOrDefault(key,PathsData.Value["package"]));
            geo.Freeze(); icons[key]=geo;
        }
        var shape=new ShapePath{Data=geo,StrokeThickness=1.7,StrokeLineJoin=PenLineJoin.Round,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,Width=24,Height=24};
        if(tone!=null)shape.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,tone);
        else shape.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,new System.Windows.Data.Binding {
            RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor,typeof(Control),1),
            Path=new PropertyPath(Control.ForegroundProperty)});
        return new Viewbox{Width=size,Height=size,Child=shape,VerticalAlignment=VerticalAlignment.Center};
    }
    public static Viewbox Logo()
    {
        var c=new Canvas{Width=64,Height=64};
        c.Children.Add(new Border{Width=64,Height=64,CornerRadius=new(15),Background=Solid("#1C2222")});
        void Piece(string d,string color)=>c.Children.Add(new ShapePath{Data=Geometry.Parse(d),Fill=Solid(color)});
        Piece("M32 10 54 22 32 34 10 22Z","#ACEDCB");
        Piece("M10 28 29 38 29 55 10 44Z","#F6F9F8");
        Piece("M54 28 35 38 35 55 54 44Z","#86ADA1");
        return new Viewbox{Child=c,Width=30,Height=30};
    }

    // Compile the static, embedded artwork into a single frozen drawing. No browser,
    // scripts, external SVGs, animation loop, shaders or disk cache.
    private static readonly Lazy<DrawingImage> plant=new(DrawPlant);
    public static Image Artwork()
    {
        var image=new Image{Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Right};
        try{image.Source=plant.Value;}
        catch(Exception e) when(e is InvalidDataException or FormatException or System.Xml.XmlException or ArgumentException)
        { image.Visibility=Visibility.Hidden; }
        return image;
    }
    private static DrawingImage DrawPlant()
    {
        using var stream=Asset("factory.svg");
        var root=XDocument.Load(stream).Root!;
        var picture=new DrawingGroup();
        using(var dc=picture.Open())
        {
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,460,225));
            var pen=new Pen(Solid("#506F9788"),.8){DashStyle=DashStyles.Dash};
            var dot=Solid("#396FA08B");
            for(int y=10;y<225;y+=14)for(int x=9;x<460;x+=14)dc.DrawEllipse(dot,null,new Point(x,y),.65,.65);
            foreach(var el in root.Descendants())
            {
                var name=el.Name.LocalName;
                string A(string key)=>el.Attribute(key)?.Value??"";
                double N(string key,double fallback=0)=>double.TryParse(A(key),NumberStyles.Float,CultureInfo.InvariantCulture,out var v)?v:fallback;
                var opacity=N("opacity",1);
                if(el.Parent?.Attribute("opacity")!=null)opacity*=double.Parse(el.Parent.Attribute("opacity")!.Value,CultureInfo.InvariantCulture);
                if(name is not ("polygon" or "ellipse" or "polyline" or "path"))continue;
                dc.PushOpacity(opacity);
                Brush? fill=A("fill").StartsWith('#')?Solid(A("fill")):null;
                Pen? stroke=A("stroke").StartsWith('#')?new Pen(Solid(A("stroke")),N("stroke-width",1))
                    {LineJoin=PenLineJoin.Round,StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round}:null;
                if(name=="path")dc.DrawGeometry(fill,fill==null?pen:null,Geometry.Parse(A("d")));
                else if(name=="ellipse")dc.DrawEllipse(fill,stroke,new Point(N("cx"),N("cy")),N("rx"),N("ry"));
                else dc.DrawGeometry(fill,stroke,Geometry.Parse("M"+A("points")+(name=="polygon"?"Z":"")));
                dc.Pop();
            }
        }
        picture.Freeze();
        var img=new DrawingImage(picture);img.Freeze();return img;
    }
}
