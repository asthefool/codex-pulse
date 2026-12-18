using System.Windows.Media.Animation;
using static CodexPulse.UI;
namespace CodexPulse;

// 与反重力的状态栏保持同一字族。字体仅随应用加载，不安装到 Windows。
sealed class StatusStrip : StackPanel
{
    internal static readonly FontFamily Face = new(new Uri("pack://application:,,,/"), "./#Google Sans Flex, ./#Google Sans Flex Medium, Segoe UI");
    readonly Dictionary<string, (StackPanel group, Border divider, TextBlock number)> parts = [];
    readonly bool dark = Dark;
    const double Em = 12;
    static string InkColor => Dark ? "#E3E3E9" : "#3F3F46";
    internal enum Tone { Normal, Fast, Good, Warning, Danger }
    // 首字用秒，上下文用百分数。按原始读数判档，显示时才舍入。
    internal static Tone Stage(string key, double? value)
    {
        if(value is not double n || !double.IsFinite(n) || n<0) return Tone.Normal;
        return key switch {
            "速度" when n>0 => n switch { >=60=>Tone.Fast, >=35=>Tone.Good, >=20=>Tone.Warning, _=>Tone.Danger },
            "首字" => n switch { >=30=>Tone.Danger, >=18=>Tone.Warning, _=>Tone.Normal },
            "上下文" => n switch { >=88=>Tone.Danger, >=70=>Tone.Warning, _=>Tone.Normal },
            _ => Tone.Normal
        };
    }
    internal static string FirstToken(long? ms)=>ms>=0?$"{ms/1000d:0.0}s":"—";
    internal static string Percent(double? n)=>n>=0?$"{n:0}%":"—";
    internal static string ColorFor(Tone tone)=>tone switch {
            Tone.Fast=>Dark?"#58D68B":"#26AB5D",
            Tone.Good=>Dark?"#5ACBFD":"#159FD5",
            Tone.Warning=>Dark?"#FFB64F":"#E1890E",
            Tone.Danger=>Dark?"#FF8279":"#E53E33",
            _=>InkColor
        };
    internal static void Tint(TextBlock label, Tone tone)
    {
        var target=B(ColorFor(tone));
        if(Equals(label.Tag,target.Color)) return;
        label.Tag=target.Color;
        if(!label.IsLoaded || !Motion.On) { label.Foreground=target; return; }
        var from=((SolidColorBrush)label.Foreground).Color;
        var brush=target.Clone();
        label.Foreground=brush;
        brush.BeginAnimation(SolidColorBrush.ColorProperty,new ColorAnimation(from,target.Color,TimeSpan.FromMilliseconds(140)){FillBehavior=FillBehavior.Stop});
    }
    static string Hairline => Dark ? "#52525A" : "#C9C9CB";

    static TextBlock Label()
    {
        var t = T("", Em, InkColor);
        t.FontFamily = Face;
        t.FontWeight = FontWeights.Medium;
        t.LayoutTransform = new ScaleTransform(1.055,1);
        t.RenderTransform = new TranslateTransform(0, .8);
        t.TextTrimming = TextTrimming.None;
        t.TextWrapping = TextWrapping.NoWrap;
        t.VerticalAlignment = VerticalAlignment.Center;
        t.TextAlignment = TextAlignment.Center;
        return t;
    }
    public StatusStrip()
    {
        Orientation = Orientation.Horizontal;
        Height = 25;
        VerticalAlignment = VerticalAlignment.Center;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        TextOptions.SetTextHintingMode(this, TextHintingMode.Animated);
    }
    static (StackPanel, Border, TextBlock) Build(string key)
    {
        var sep = new Border { Background=B(Hairline), Width=1, Height=12,
            VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(9,0,9,0) };
        var val=Label();
        // 为常见读数留出稳定宽度，避免数字切换时分隔线来回移动。
        val.MinWidth = key switch { "速度"=>46, "首字"=>33, "上下文"=>23, _=>0 };
        return (Row(sep,val),sep,val);
    }
    string? focus;
    public string? MetricAt(double x){
        foreach(var (key,p) in parts){
            if(p.group.Parent!=this || p.number.ActualWidth<=0)continue;
            double start=p.number.TranslatePoint(new Point(),this).X;
            if(x>=start-7 && x<=start+p.number.ActualWidth+7)return key;
        }
        return null;
    }
    public double Center(string key){
        if(parts.TryGetValue(key,out var p) && p.group.Parent==this)
            return p.number.TranslatePoint(new Point(p.number.ActualWidth/2,0),this).X;
        return ActualWidth/2;
    }
    TipStage? motion;
    public void Follow(TipStage? stage){
        if(stage==null && motion==null)return;
        motion=stage;
        InvalidateVisual();
    }
    public void Highlight(string? key){
        if(focus==key)return;
        focus=key;InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc){
        base.OnRender(dc);
        if(focus==null || !parts.TryGetValue(focus,out var p) || p.group.Parent!=this)return;
        double center=Center(focus),r=p.number.ActualWidth/2+5;
        if(motion is {} stage){
            double x=0,radius=0,total=0;
            foreach(var (key,part) in parts){
                double weight=stage.Weight(key);
                if(weight<=0 || part.group.Parent!=this)continue;
                x+=weight*Center(key);
                radius+=weight*(part.number.ActualWidth/2+5);
                total+=weight;
            }
            if(total>0){center=x/total;r=radius/total;}
        }
        double left=Math.Max(0,center-r),right=Math.Min(ActualWidth,center+r);
        if(right>left && ActualHeight>2)dc.DrawRoundedRectangle(B(dark?"#23FFFFFF":"#10000000"),null,new Rect(left,1,right-left,ActualHeight-2),6,6);
    }
    public bool MatchesTheme => dark == Dark;
    public void Update(IEnumerable<string> slots, Snapshot? s, Readout? stream, double available)
    {
        var last=s?.Messages.LastOrDefault();var turn=s?.Turns.LastOrDefault();
        var speed=stream?.Rate??last?.Speed;
        var selected=new List<StackPanel>();
        int width=0;
        foreach(var key in slots.Where(Panels.Metrics.Contains).Distinct().Take(6)){
            if(!parts.TryGetValue(key,out var part))parts[key]=part=Build(key);
            string text=key switch{
                "速度"=>(stream==null?"":"≈")+Rate(speed)+" t/s",
                "首字"=>FirstToken(turn?.Ttft),
                "上下文"=>Percent(s?.Context),
                "5 小时"=>"5h "+(Valid(s?.Short)?P(s!.Short!.Left):"—"),
                "周额度"=>"周 "+(Valid(s?.Week)?P(s!.Week!.Left):"—"),
                "命中率"=>"缓存 "+P(s?.Total.Hit),
                "会话"=>"累计 "+(s!=null?K(s.Total.Total):"—"),
                _=>Model(s)
            };
            Tint(part.number,Stage(key,key switch { "速度"=>speed, "首字"=>turn?.Ttft/1000d, "上下文"=>s?.Context, _=>null }));
            if(part.number.Text!=text){
                part.number.Text=text;
                if(part.number.IsLoaded && Motion.On)
                    part.number.BeginAnimation(OpacityProperty,Motion.Ease(.89,1,145));
            }
            part.divider.Visibility=width==0 ? Visibility.Collapsed : Visibility.Visible;
            part.group.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            int need=(int)Math.Ceiling(part.group.DesiredSize.Width)+1;
            if(width+need>available)continue;
            selected.Add(part.group);width+=need;
        }
        if(selected.Count==0){
            if(!parts.TryGetValue("overflow",out var tiny)){
                tiny=Build("overflow");tiny.divider.Visibility=Visibility.Collapsed;
                tiny.number.Text="…";parts["overflow"]=tiny;
            }
            selected.Add(tiny.group);
        }
        if(focus!=null)InvalidateVisual();
        if(!Children.Cast<UIElement>().SequenceEqual(selected)){
            Children.Clear();
            foreach(var group in selected)Children.Add(group);
        }
    }
}
