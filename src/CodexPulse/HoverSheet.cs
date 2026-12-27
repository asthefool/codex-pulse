using System.Windows.Media.Effects;
using System.Windows.Media.Animation;
using static CodexPulse.UI;
namespace CodexPulse;

// 悬停面板和详情概览共用读数与图形。实时刷新只替换数值与曲线，不重放入场动画。
sealed partial class HoverSheet : Grid
{
    static readonly FontFamily Chinese = new("Microsoft YaHei UI, Microsoft YaHei");
    readonly Dictionary<string,TextBlock> fields=[];
    readonly Dictionary<string,RollingValue> counters=[];
    readonly SpeedTrace plot;
    readonly Dictionary<string,Border> bars=[];
    Turn[]? averaged;
    double average;
    readonly bool dark=Dark;
    readonly PanelLayout layout;
    readonly Border dot=new(){Width=6,Height=6,CornerRadius=new(3),VerticalAlignment=VerticalAlignment.Center};

    public bool Matching => dark==Dark;
    internal bool Matches(PanelLayout other)=>Matching && (layout==other || layout.SamePage(other,4));
    TextBlock Field(string key,double size=12,string? color=null,bool latin=false,bool title=false){
        var t=T("",size,color??Muted);
        t.FontFamily=latin?(!wide && size>=14?StatusStrip.Face:ReadingFace):Chinese;
        if(!latin && !wide)TextOptions.SetTextFormattingMode(t,TextFormattingMode.Display);
        t.FontWeight=title?FontWeights.Bold:latin && size>=14?FontWeights.Medium:FontWeights.Normal;
        if(key is "speed" or "ttft" or "percent")t.Name=key;
        fields[key]=t;
        return t;
    }
    TextBlock Caption(string text,double size=11.5,bool heading=false){
        var t=Field(text,size,heading?Ink:Muted,false,heading);t.Text=text;return t;
    }
    static Border Divider(double v=14)=>new(){Background=B(Line),Height=1,Margin=new(0,v,0,v)};

    FrameworkElement Metric(string key,string name,HorizontalAlignment align){
        var label=Caption(name);var value=Field(key,16,Ink,true);
        label.HorizontalAlignment=value.HorizontalAlignment=align;
        return Stack(label,Gap(4),value);
    }
    FrameworkElement Meter(string key,string color,double height){
        var fill=bars[key]=new Border{CornerRadius=new(height/2),Background=B(color),Width=0,HorizontalAlignment=HorizontalAlignment.Left};
        var track=new Border{Child=fill,Background=B(Line),CornerRadius=new(height/2),Height=height,VerticalAlignment=VerticalAlignment.Center};
        track.SizeChanged+=(_,e)=>{
            fill.BeginAnimation(WidthProperty,null);
            fill.Width=e.NewSize.Width*(fill.Tag is double fraction?fraction:0);
        };
        return track;
    }
    FrameworkElement Allowance(string key,string name,bool showReset=true){
        var remaining=Field(key,wide?14:13.2,Ink,true);remaining.TextAlignment=TextAlignment.Right;
        var reset=showReset?Field(key+"Time",wide?11.5:12):null;
        if(reset!=null)reset.TextAlignment=TextAlignment.Right;
        if(wide){
            remaining.FontWeight=FontWeights.SemiBold;
            remaining.Foreground=B(Accent);
            var title=Caption(name,12.5);
            var gauge=Stack(reset!=null?Pair(Row(title,Gap(7),remaining),reset):Pair(title,remaining),
                Gap(6),Meter(key,UsageTrend.Cache,5.5));
            gauge.Background=Brushes.Transparent;
            return gauge;
        }
        return Cells((49,Caption(name,12)),(-1,Meter(key,Slate,4)),(55,remaining),(126,reset!));
    }
    readonly bool wide;
    public HoverSheet(bool wide=false,PanelLayout? layout=null){
        this.layout=layout??new();
        this.wide=wide;plot=new SpeedTrace{Mini=wide,ZeroBased=wide};
        TextOptions.SetTextRenderingMode(this,TextRenderingMode.Grayscale);
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Ideal);
        TextOptions.SetTextHintingMode(this,TextHintingMode.Fixed);
        if(wide){Overview(this.layout);return;}
        Width=412;var paper=new Border{Padding=new(20,16,20,18),CornerRadius=new(17)};
        paper.Background=B(Surface);paper.BorderBrush=B(Line);paper.BorderThickness=new(1);
        Margin=new(14,12,14,16);Cursor=Cursors.Hand;
        var shadow=new Border{Background=paper.Background,CornerRadius=paper.CornerRadius,IsHitTestVisible=false};
        Children.Add(shadow);Children.Add(paper);
        shadow.Effect=new DropShadowEffect{Color=Color.FromRgb(13,22,37),BlurRadius=20,Direction=270,ShadowDepth=3,Opacity=Dark?.36:.14};
        var arrow=new System.Windows.Shapes.Path{Data=Geometry.Parse("M1 5.5 H10 M6 1.5 L10 5.5 6 9.5"),Stroke=B(Muted),StrokeThickness=1.2,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,Width=12,Height=11,VerticalAlignment=VerticalAlignment.Center};
        var action=Caption("详情",11.5);
        var move=new TranslateTransform();arrow.RenderTransform=move;
        MouseEnter+=(_,_)=>{if(Motion.On){move.X=2;move.BeginAnimation(TranslateTransform.XProperty,Motion.Ease(0,2,175));}};
        MouseLeave+=(_,_)=>{if(Motion.On){move.X=0;move.BeginAnimation(TranslateTransform.XProperty,Motion.Ease(2,0,145));}};
        var model=Field("model",14,Ink,true);model.MaxWidth=215;
        var head=Pair(Row(model,Gap(11),dot,Gap(5),Field("state",11)),Row(action,Gap(5),arrow));
        var body=Stack(head);
        string? previous=null;
        foreach(var id in this.layout.Visible("hover")){
            FrameworkElement section=id switch{
                "hero"=>HoverSpeed(),
                "metrics"=>Cells((-1,Metric("ttft","上轮首字",HorizontalAlignment.Left)),(6,Gap(1)),
                    (-1.2,Metric("turn","本轮均速",HorizontalAlignment.Center)),(6,Gap(1)),
                    (-1,Metric("avg","会话均速",HorizontalAlignment.Right))),
                "context"=>Stack(Pair(Row(Caption("上下文",12.5,true),Gap(8),Field("percent",14,Ink,true)),
                    Field("window",12,Muted,true)),Gap(9),Meter("context",Ink,5),
                    Gap(8),Pair(Row(Caption("本次输入"),Gap(6),Field("input",12,Ink,true)),
                        Row(Caption("缓存命中"),Gap(6),Field("hit",12,Ink,true)))),
                "quota"=>Stack(Pair(SectionHeading("M1 8 H4 L6 2 L9 14 L11 8 H15","剩余额度"),Field("stamp",11)),
                    Gap(10),Allowance("short","5 小时"),Gap(10),Allowance("week","每周")),
                _=>throw new ArgumentOutOfRangeException(nameof(id))
            };
            body.Children.Add(previous==null?Gap(20):previous=="hero" && id=="metrics"?Gap(18):Divider(15));
            body.Children.Add(section);
            previous=id;
        }
        paper.Child=body;
    }
    Grid HoverSpeed()
    {
        var speed=Field("speed",34,Ink,true);speed.MaxWidth=119;
        var unit=Field("unit",14,Ink,true);unit.Text="t/s";unit.VerticalAlignment=VerticalAlignment.Bottom;unit.Margin=new(5,0,0,6);
        var peak=Field("peak",11,Muted);
        var chart=Stack(Pair(Field("range",11),peak),Gap(3),plot);
        return Cells((158,Stack(Field("source",12),Gap(2),Row(speed,unit),Gap(3),Field("sample",11.5,Muted,true))),(-1,chart));
    }
    public void Reveal(){
        if(!Motion.On)return;
        Motion.OpenSheet(this);
        RevealPlot();
    }
    public void RevealPlot(){
        if(!Motion.On || !fields.ContainsKey("sample"))return;
        if(wide){
            // 切回已展示的曲线时沿用页面过渡，不把已有数据重新从零展开。
            if(!plot.IsLoaded)plot.BeginAnimation(OpacityProperty,Motion.Ease(.25,1,240));
            return;
        }
        var reveal=new ScaleTransform();
        plot.Clip=new RectangleGeometry(new Rect(0,0,212,plot.Height)){Transform=reveal};
        reveal.BeginAnimation(ScaleTransform.ScaleXProperty,Motion.Ease(0,1,370));
    }
    void Set(string key,string text){
        // 结构编辑器允许单独关闭指标或整个模块。未创建的控件不参与刷新。
        if(!fields.TryGetValue(key,out var t) || t.Text==text)return;
        if(counters.TryGetValue(key,out var counter))counter.Update(text);
        else t.Text=text;
        if(wide && fields.TryGetValue(key+"Unit",out var unit))
            unit.Visibility=text=="—"?Visibility.Collapsed:Visibility.Visible;
    }
    void Fill(string name,double pct){
        var bar=bars[name];
        double fraction=double.IsFinite(pct)?Math.Clamp(pct/100,0,1):0;
        if(Equals(bar.Tag,fraction))return;
        bar.Tag=fraction;
        double old=bar.Width;
        double target=((Border)bar.Parent).ActualWidth*fraction;
        bar.Width=target;
        if(Motion.On && IsLoaded && IsVisible)bar.BeginAnimation(WidthProperty,Motion.Ease(old,target,260));
    }
    void QuotaLine(string key,Quota? q){
        bool valid=Valid(q);Set(key,valid?P(q!.Left):"—");Fill(key,valid?q!.Left:0);
        Set(key+"Time",q==null?"暂无快照":TimeLeft(q.Reset));
        if(wide)fields[key].Foreground=B(valid?Accent:Muted);
    }
    public void Refresh(Snapshot s,Readout? live){
        if(!wide){
            Set("model",Model(s));Set("state",live!=null?"正在输出":Status(s));
            dot.Background=B(live!=null || s.Busy?"#39AC88":"#A0A7B0");
        }
        var last=s.Messages.LastOrDefault();var turn=s.Turns.LastOrDefault();
        var speed=live?.Rate??last?.Speed;
        if(fields.TryGetValue("speed",out var value)){
            Set("source",live!=null?(wide?"实时速度 ≈":"实时速度（估算）"):last==null?"等待输出":"上段输出速度");
            Set("speed",Rate(speed));
            StatusStrip.Tint(value,StatusStrip.Stage("速度",speed));
            if(!wide)fields["unit"].Foreground=value.Foreground;
        }
        if(fields.ContainsKey("sample")){
            Set("sample",live!=null?$"{live.Tokens:N0} tokens  ·  {live.Seconds:0.0} s":last!=null?$"{last.Tokens:N0} tokens  ·  {last.Duration/1000d:0.00} s":wide?"":"—");
            if(wide)UpdateTrace(s,live,speed);
            else{
                var data=live==null?Recent(s.Messages,32,x=>x.Speed):Recent(live.History,32,x=>x);
                Set("range",live!=null?"实时趋势":data.Length==0?"等待正文":"最近 "+data.Length+" 段");
                Set("peak",data.Length>0?$"峰值 {data.Max():0.#}":"");
                plot.Update(data,(SolidColorBrush)fields["speed"].Foreground,live!=null);
            }
        }
        if(fields.TryGetValue("ttft",out var ttft)){
            StatusStrip.Tint(ttft,StatusStrip.Stage("首字",turn?.Ttft/1000d));
            Set("ttft",wide?Rate(turn?.Ttft/1000d):StatusStrip.FirstToken(turn?.Ttft));
        }
        void Mean(string id,TextBlock field,double rate){
            StatusStrip.Tint(field,StatusStrip.Stage("速度",rate));
            Set(id,rate>=0?Rate(rate)+(wide?"":" t/s"):"—");
        }
        if(fields.TryGetValue("turn",out var pace)){
            Set("本轮均速",s.Busy?"本轮均速":"上轮均速");
            Mean("turn",pace,s.Pace);
        }
        if(fields.TryGetValue("avg",out var avg)){
            if(averaged!=s.Turns){
                averaged=s.Turns;
                average=Turn.AverageSpeed(averaged);
            }
            Mean("avg",avg,average);
        }
        if(fields.TryGetValue("percent",out var percent)){
            StatusStrip.Tint(percent,StatusStrip.Stage("上下文",s.Context));
            Set("percent",StatusStrip.Percent(s.Context));
            Set("window",s.Context<0?"—":K(s.Latest!.U.Total)+" / "+K(s.Window));
            if(!wide){
                bars["context"].Background=percent.Foreground;
                Set("input",Tokens(s.Latest?.U.KnownInput));
                Set("hit",P(s.Latest?.U.Hit));
                Fill("context",s.Context);
            }
        }
        if(fields.ContainsKey("stamp")){
            var stamp=(s.Short??s.Week)?.At;
            Set("stamp",stamp==null?(wide?"当前会话还没有额度记录":"暂无快照"):stamp.Value.ToString(stamp.Value.Date==DateTime.Today?"HH:mm 更新":"MM/dd HH:mm 更新"));
            QuotaLine("short",s.Short);QuotaLine("week",s.Week);
        }
        if(wide)UpdateOverview(s);
    }
}
