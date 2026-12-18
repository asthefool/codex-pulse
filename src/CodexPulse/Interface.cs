global using System.Windows;
global using System.Windows.Controls;
global using System.Windows.Media;
global using System.Windows.Input;
using System.Windows.Shapes;
using Microsoft.Win32;
using System.Globalization;
namespace CodexPulse;
static class UI
{
    public static bool Dark;
    public static string Slate=>Dark?"#9BA7BA":"#8795A9";
    static readonly FontFamily Chinese=new("Microsoft YaHei UI, Microsoft YaHei");
    public static string Bg => Dark ? "#17191C" : "#F8F9FB"; public static string Surface => Dark ? "#202226" : "#FFFFFF"; public static string Ink => Dark ? "#F4F5F6" : "#141419"; public static string Muted => Dark ? "#B8BBC4" : "#545661"; public static string Line => Dark ? "#383A40" : "#E9EBEE"; public static string Hover => Dark ? "#34373C" : "#F2F4F7"; public static string Teal => Dark ? "#53D9BB" : "#047A67"; public static string Blue => Dark ? "#85B6FF" : "#346AC2"; public static string Amber => Dark ? "#F1BA6B" : "#A55E0D"; public static string Purple => Dark ? "#B8A1FA" : "#7856B5"; public static string Red => Dark ? "#FF8A89" : "#BE4545";
    public static bool IsDark(string mode)
    {
        if(mode!="自动")return mode=="深色";
        try{
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        }
        catch(Exception e) when(e is UnauthorizedAccessException or IOException or System.Security.SecurityException){return false;}
    }
    static readonly Dictionary<string, SolidColorBrush> brushes = [];
    public static SolidColorBrush B(string c)
    {
        if (!brushes.TryGetValue(c, out var b)) { b = new((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); brushes[c] = b; }
        return b;
    }
    public static TextBlock T(string value, double size = 13, string? color = null, bool bold = false, string? tip = null)
    {
        var t = new TextBlock { Text = value, FontSize = size, Foreground = B(color ?? Ink), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
        bool latin=value.All(ch=>ch<128 || ch is '≈' or '×' or '—');
        t.FontFamily=latin?StatusStrip.Face:Chinese;
        t.FontWeight=bold?FontWeights.Bold:latin?FontWeights.Medium:FontWeights.Normal;
        TextOptions.SetTextFormattingMode(t,TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(t,TextRenderingMode.Grayscale);
        System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular); return t;
    }
    public static Border Box(UIElement child, string? color = null, double pad = 12, double radius = 12, bool edge = false)
    {
        return new() { Background = B(color ?? Surface), CornerRadius = new(radius), Padding = new(pad), Child = child, BorderBrush = B(Line), BorderThickness = new(edge ? 1 : 0) };
    }
    public static StackPanel Stack(params UIElement[] elements)
    {
        var p = new StackPanel(); foreach (var e in elements) p.Children.Add(e); return p;
    }
    public static StackPanel Row(params UIElement[] elements)
    {
        var p = Stack(elements); p.Orientation = Orientation.Horizontal; return p;
    }
    public static Border Gap(double h = 10) => new() { Height = h, Width = h };
    public static Border Rule() => new() { Height = 1, Background = B(Line), Margin = new(0, 10, 0, 10) };
    public static Grid Cells(params (double w, UIElement child)[] cells)
    {
        var g = new Grid();
        foreach (var (w, e) in cells)
        {
            g.ColumnDefinitions.Add(new() { Width = w > 0 ? new(w) : w < 0 ? new(-w, GridUnitType.Star) : GridLength.Auto });
            Grid.SetColumn(e, g.Children.Count); g.Children.Add(e);
        }
        return g;
    }
    public static Grid Pair(UIElement left, UIElement right) => Cells((-1, left), (0, right));
    public static string Accent=>Dark?"#A1CFFF":"#216BC8";
    public static string SelectedFill=>Dark?"#243953":"#EBF4FF";
    public static string SelectedHover=>Dark?"#304967":"#DFEDFF";
    public static string SwitchBlue=>Dark?"#478EE8":"#307AE3";
    public static Border Btn(string label, Action act, bool on = false, string? tip = null, string? idle = null,string? hover=null)
    {
        var t = T(label, 12, on ? Accent : Muted, on, tip); t.HorizontalAlignment = HorizontalAlignment.Center;
        var rest=idle??(on?SelectedFill:Surface);
        var b = Box(t, rest, 0, 7); b.Padding = new(9, 5, 9, 5); b.Cursor = Cursors.Hand; b.Focusable = true;
        System.Windows.Automation.AutomationProperties.SetName(b,label);
        Motion.PressFeedback(b);
        b.MouseEnter += (_, _) => Motion.Soft(b,hover??(on?SelectedHover:Hover));
        b.MouseLeave += (_, _) => Motion.Soft(b,rest);
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; act(); };
        b.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { act(); e.Handled = true; } };
        return b;
    }
    // 选中底片使用细描边，文字独立绘制。
    public static Border Plate(double radius)=>new(){
        Background=B(Dark?"#404146":Surface),CornerRadius=new(radius),
        BorderBrush=B(Dark?"#4B4D53":"#10000000"),BorderThickness=new(.6),
        Effect=new System.Windows.Media.Effects.DropShadowEffect{
            Color=Color.FromRgb(32,29,24),BlurRadius=4,ShadowDepth=1,Direction=270,Opacity=Dark?.24:.12}
    };
    // 选中底片独立于文字，切换时只移动底片。
    public static Border Segments(string[] names,int selected,Action<int,double> choose,double from=double.NaN,double itemWidth=60,
        double textSize=12,double itemHeight=24){
        var row=new System.Windows.Controls.Primitives.UniformGrid{Rows=1};
        var backing=new System.Windows.Controls.Primitives.UniformGrid{Rows=1,IsHitTestVisible=false};
        var plate=Plate(7);
        var move=new TranslateTransform();
        plate.RenderTransform=move;
        double Position()=>selected+move.X/Math.Max(1,plate.ActualWidth);
        for(int i=0;i<names.Length;i++){
            int index=i;
            bool active=i==selected;
            backing.Children.Add(active?plate:new Border());
            var button=Btn(names[i],()=>{if(!active)choose(index,Position());},active,null,"#00000000",active?"#00000000":Dark?"#12FFFFFF":"#60FFFFFF");
            button.Padding=new(0);button.Height=itemHeight;
            ((TextBlock)button.Child).FontSize=textSize;
            row.Children.Add(button);
        }
        if(Motion.On && double.IsFinite(from) && from!=selected){
            plate.Loaded+=(_,_)=>{
                move.BeginAnimation(TranslateTransform.XProperty,Motion.Glide((from-selected)*plate.ActualWidth,0,210));
            };
        }
        var rail=Box(new Grid{Width=names.Length*itemWidth,Children={backing,row}},Dark?"#2C2D31":"#F0F1F4",2.5,9);
        rail.VerticalAlignment=VerticalAlignment.Center;
        return rail;
    }
    public static string K(double n) => n >= 1e9 ? $"{n / 1e9:0.##}B" : n >= 1e6 ? $"{n / 1e6:0.##}M" : n >= 1000 ? $"{n / 1000:0.#}k" : $"{n:0}";
    public static string P(double? n) => n >= 0 ? $"{n:0.#}%" : "—";
    public static string Sec(long? n) => n >= 0 ? $"{n / 1000d:0.##}s" : "—";
    public static string Rate(double? n) => n >= 0 ? $"{n:0.0}" : "—";
    public static string TimeLeft(long reset)
    {
        if (reset <= 0 || reset > 253402300799) return "重置时间未知";
        var when = DateTimeOffset.FromUnixTimeSeconds(reset).LocalDateTime; var d = when - DateTime.Now;
        return d.TotalSeconds <= 0 ? "等待新快照" : (d.Days > 0 ? $"{d.Days}天 {d.Hours}小时" : d.Hours > 0 ? $"{d.Hours}小时 {d.Minutes}分" : $"{Math.Ceiling(d.TotalMinutes)}分") + "后重置";
    }
    public static bool Valid(Quota? q) => q != null && q.Reset <= 253402300799 && q.Reset > DateTimeOffset.Now.ToUnixTimeSeconds();
    public static Border Bar(double fraction, string color, double height = 6)
    {
        var g = new Grid { Height = height };
        var f = Math.Clamp(fraction, 0, 1);
        g.ColumnDefinitions.Add(new() { Width = new(f, GridUnitType.Star) }); g.ColumnDefinitions.Add(new() { Width = new(1 - f, GridUnitType.Star) });
        g.Children.Add(new Border { CornerRadius = new(height / 2), Background = B(color) });
        Motion.Grow((FrameworkElement)g.Children[0]); return Box(g, Line, 0, height / 2);
    }
    public static Grid Ring(double pct, string color)
    {
        var g = new Grid { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(new Ellipse { Stroke = B(Line), StrokeThickness = 2.3 });
        var a = Math.Clamp(pct, 0, 99.99) * Math.PI / 50;
        if (a > 0)
        {
            var fig = new PathFigure { StartPoint = new(7, 1.3) };
            fig.Segments.Add(new ArcSegment(new(7 + 5.7 * Math.Sin(a), 7 - 5.7 * Math.Cos(a)), new(5.7, 5.7), 0, a > Math.PI, SweepDirection.Clockwise, true));
            g.Children.Add(new System.Windows.Shapes.Path { Data = new PathGeometry([fig]), Stroke = B(color), StrokeThickness = 2.3, StrokeEndLineCap = PenLineCap.Round });
        }
        return g;
    }
    public static FrameworkElement Spark(IEnumerable<double> series, string color, double h = 28)
    {
        var a = series.Where(v => v >= 0).TakeLast(24).ToArray();
        var canvas = new Canvas { Height = h, ClipToBounds = true };
        canvas.SizeChanged += (_, _) =>
        {
            canvas.Children.Clear(); if (a.Length == 0) return;
            double max = a.Max(), min = a.Min(), span = Math.Max(1, max - min), w = canvas.ActualWidth;
            var line = new Polyline { Stroke = B(color), StrokeThickness = 1.65, StrokeLineJoin = PenLineJoin.Round };
            var fill = new Polygon { Fill = B(color), Opacity = .075 };
            fill.Points.Add(new(2, h)); Point pt = default;
            for (int i = 0; i < a.Length; i++) { pt = new(2 + (w - 6) * i / Math.Max(1, a.Length - 1), h - 4 - (h - 9) * (a[i] - min) / span); line.Points.Add(pt); fill.Points.Add(pt); }
            fill.Points.Add(new(pt.X, h)); canvas.Children.Add(fill); canvas.Children.Add(line);
            var dot = new Ellipse { Width = 5, Height = 5, Fill = B(color) }; Canvas.SetLeft(dot, pt.X - 2.5); Canvas.SetTop(dot, pt.Y - 2.5); canvas.Children.Add(dot);
        }; return canvas;
    }
    sealed class SheetSurface : Border
    {
        static Pen Edge(string color)
        {
            var pen = new Pen(B(color), 1);
            pen.Freeze();
            return pen;
        }
        static readonly Pen LightEdge = Edge("#EAE9E6");
        static readonly Pen DarkEdge = Edge("#30343B");

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (ActualWidth < 1 || ActualHeight < 1) return;
            // 内描边不参与布局，也不会在滚动区域边缘被裁去。
            const double inset = .5;
            dc.DrawRoundedRectangle(null, Dark ? DarkEdge : LightEdge,
                new Rect(inset, inset, ActualWidth - 1, ActualHeight - 1),
                CornerRadius.TopLeft - inset, CornerRadius.TopLeft - inset);
        }
    }
    public static Border Sheet(UIElement content,double padding)=>new SheetSurface{
        Child=content,Padding=new(padding),Background=B(Surface),CornerRadius=new(12)
    };
    public static FrameworkElement Stat(string name,RollingValue value,string caption){
        var small=T(caption,11,Muted);small.VerticalAlignment=VerticalAlignment.Bottom;
        small.Margin=new(5,0,0,3);
        var row=new Viewbox{Height=26,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Left,
            Child=Row(value,small)};
        return Stack(T(name,12,Muted),Gap(4),row);
    }
    public static FrameworkElement Tri(UIElement a, UIElement b, UIElement c) => Cells((-1, a), (8, Gap(1)), (-1, b), (8, Gap(1)), (-1, c));
    public static TextBlock H(string text) => T(text, 13, Ink, true);
    public static string Status(Snapshot? s) => s == null ? "等待会话" : s.Busy ? "进行中" : s.Started != null ? "未确认结束" : "已完成";
    public static string ModelName(string name) => string.IsNullOrEmpty(name)?"未知模型":
        name.Replace("gpt-", "GPT-").Replace("-astra", " Astra").Replace("-sol", " Sol")
            .Replace("-terra"," Terra").Replace("-luna"," Luna");
    public static string Level(string effort)=>effort switch{
        ""=>"未记录","xhigh"=>"XHigh","persistent"=>"持续",
        _=>char.ToUpperInvariant(effort[0])+effort[1..]
    };
    public static string ProfileName(ModelProfile p,bool compact=false)
    {
        string model=ModelName(p.Model);
        if(compact && model.StartsWith("GPT-"))model=model[4..];
        return $"{model} ({Level(p.Effort)})";
    }
    public static string Model(Snapshot? s,bool compact=false)
    {
        var profile=s?.Started!=null?s.ActiveProfile:s?.Latest?.Profile;
        return profile is {} p?ProfileName(p,compact):"Codex";
    }
    public static double Avg(Snapshot s)
    {
        var a = s.Turns.Where(t => t.Duration > 0 && t.Output > 0).ToArray();
        return a.Length > 0 ? 1000d * a.Sum(t => t.Output) / a.Sum(t => t.Duration) : -1;
    }
}
