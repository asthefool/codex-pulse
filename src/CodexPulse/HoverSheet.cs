using System.Windows.Media.Effects;
using System.Windows.Media.Animation;
using static CodexPulse.UI;
namespace CodexPulse;

// 悬停面板和详情概览共用读数与图形。实时刷新只替换数值与曲线，不重放入场动画。
sealed partial class HoverSheet : Grid
{
    static string Primary => Dark?"#F3F5F8":"#24272D";
    static string Secondary => Dark?"#ACB2BC":"#6B717C";
    static string Hair => Dark?"#383B41":"#E9EBEE";
    static string Track => Dark?"#393E45":"#ECEFF2";
    static readonly FontFamily Chinese = new("Microsoft YaHei UI, Microsoft YaHei");
    readonly Dictionary<string,TextBlock> fields=[];
    readonly Dictionary<string,RollingValue> counters=[];
    readonly SpeedTrace plot;
    readonly Dictionary<string,Border> bars=[];
    readonly bool dark=Dark;
    readonly Border dot=new(){Width=6,Height=6,CornerRadius=new(3),VerticalAlignment=VerticalAlignment.Center};

    public bool Matching => dark==Dark;
    TextBlock Field(string key,double size=12,string? color=null,bool latin=false,bool title=false){
        var t=T("",size,color??Secondary);
        t.FontFamily=latin?StatusStrip.Face:Chinese;
        if(!latin && !wide)TextOptions.SetTextFormattingMode(t,TextFormattingMode.Display);
        t.FontWeight=latin?FontWeights.Medium:title?FontWeights.Bold:FontWeights.Normal;
        if(key is "speed" or "ttft" or "percent")t.Name=key;
        fields[key]=t;
        return t;
    }
    TextBlock Caption(string text,double size=11.5,bool heading=false){
        var t=Field(text,size,heading?Primary:Secondary,false,heading);t.Text=text;return t;
    }
    static Border Divider(double v=14)=>new(){Background=B(Hair),Height=1,Margin=new(0,v,0,v)};

    FrameworkElement Metric(string key,string name,HorizontalAlignment align){
        var label=Caption(name);var value=Field(key,16,Primary,true);
        label.HorizontalAlignment=value.HorizontalAlignment=align;
        return Stack(label,Gap(4),value);
    }
    FrameworkElement Meter(string key,string color,double height){
        var fill=bars[key]=new Border{CornerRadius=new(height/2),Background=B(color),Width=0,HorizontalAlignment=HorizontalAlignment.Left};
        var track=new Border{Child=fill,Background=B(Track),CornerRadius=new(height/2),Height=height,VerticalAlignment=VerticalAlignment.Center};
        track.SizeChanged+=(_,e)=>{
            fill.BeginAnimation(WidthProperty,null);
            fill.Width=e.NewSize.Width*(fill.Tag is double fraction?fraction:0);
        };
        return track;
    }
    FrameworkElement Allowance(string key,string name){
        var remaining=Field(key,wide?14:13.2,Primary,true);remaining.TextAlignment=TextAlignment.Right;
        var reset=Field(key+"Time",12);reset.TextAlignment=TextAlignment.Right;
        if(wide){
            remaining.FontWeight=FontWeights.SemiBold;
            remaining.Foreground=B(Accent);
            var value=Row(Caption(name,12),Gap(7),remaining);
            var gauge=Stack(Pair(value,reset),Gap(7),Meter(key,UsageTrend.Cache,5.5));
            gauge.Background=Brushes.Transparent;
            return gauge;
        }
        return Cells((49,Caption(name,12)),(-1,Meter(key,Slate,4)),(55,remaining),(126,reset));
    }
    readonly bool wide;
    public HoverSheet(bool wide=false){
        this.wide=wide;plot=new SpeedTrace{Mini=wide,ZeroBased=wide};
        TextOptions.SetTextRenderingMode(this,TextRenderingMode.Grayscale);
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Ideal);
        TextOptions.SetTextHintingMode(this,TextHintingMode.Fixed);
        if(wide){Overview();return;}
        Width=412;var paper=new Border{Padding=new(20,16,20,18),CornerRadius=new(17)};
        paper.Background=B(Dark?"#202226":"#FFFFFF");paper.BorderBrush=B(Dark?"#42464D":"#E2E5E9");paper.BorderThickness=new(1);
        Margin=new(14,12,14,16);Cursor=Cursors.Hand;
        var shadow=new Border{Background=paper.Background,CornerRadius=paper.CornerRadius,IsHitTestVisible=false};
        Children.Add(shadow);Children.Add(paper);
        shadow.Effect=new DropShadowEffect{Color=Color.FromRgb(13,22,37),BlurRadius=20,Direction=270,ShadowDepth=3,Opacity=Dark?.36:.14};
        var arrow=new System.Windows.Shapes.Path{Data=Geometry.Parse("M1 5.5 H10 M6 1.5 L10 5.5 6 9.5"),Stroke=B(Secondary),StrokeThickness=1.2,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,Width=12,Height=11,VerticalAlignment=VerticalAlignment.Center};
        var action=Caption("详情",11.5);
        var move=new TranslateTransform();arrow.RenderTransform=move;
        MouseEnter+=(_,_)=>{if(Motion.On){move.X=2;move.BeginAnimation(TranslateTransform.XProperty,Motion.Ease(0,2,175));}};
        MouseLeave+=(_,_)=>{if(Motion.On){move.X=0;move.BeginAnimation(TranslateTransform.XProperty,Motion.Ease(2,0,145));}};
        var model=Field("model",14,Primary,true);model.MaxWidth=215;
        var head=Pair(Row(model,Gap(11),dot,Gap(5),Field("state",11)),Row(action,Gap(5),arrow));
        var speed=Field("speed",34,Primary,true);speed.MaxWidth=119;
        var unit=Field("unit",14,Primary,true);unit.Text="t/s";unit.VerticalAlignment=VerticalAlignment.Bottom;unit.Margin=new(5,0,0,6);
        var peak=Field("peak",11,Secondary);
        var chart=Stack(Pair(Field("range",11),peak),Gap(3),plot);
        var hero=Cells((158,Stack(Field("source",12),Gap(2),Row(speed,unit),Gap(3),Field("sample",11.5,Secondary,true))),(-1,chart));
        var metrics=Cells((-1,Metric("ttft","上轮首字",HorizontalAlignment.Left)),(6,Gap(1)),(-1.2,Metric("turn","本轮均速",HorizontalAlignment.Center)),(6,Gap(1)),(-1,Metric("avg","会话均速",HorizontalAlignment.Right)));
        var context=Stack(Pair(Row(Caption("上下文",12.5,true),Gap(8),Field("percent",14,Primary,true)),Field("window",12,Secondary,true)),
            Gap(9),Meter("context",Primary,5),
            Gap(8),Pair(Row(Caption("本次输入"),Gap(6),Field("input",12,Primary,true)),Row(Caption("缓存命中"),Gap(6),Field("hit",12,Primary,true))));
        var quotas=Stack(Pair(Row(new System.Windows.Shapes.Path{Data=Geometry.Parse("M0 7 H3 L5 2 L8 12 L10 7 H13"),Width=14,Height=14,Stroke=B(Ink),StrokeThickness=1.4,StrokeLineJoin=PenLineJoin.Round,VerticalAlignment=VerticalAlignment.Center},Gap(6),Caption("剩余额度",12.5,true)),Field("stamp",11)),Gap(10),Allowance("short","5 小时"),Gap(10),Allowance("week","每周"));
        paper.Child=Stack(head,Gap(21),hero,Gap(18),metrics,Divider(16),context,Divider(15),quotas);
    }
    public void Reveal(){
        if(!Motion.On)return;
        Motion.OpenSheet(this);
        RevealPlot();
    }
    public void RevealPlot(){
        if(!Motion.On)return;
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
        var t=fields[key];if(t.Text==text)return;
        if(counters.TryGetValue(key,out var counter))counter.Update(text);
        else t.Text=text;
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
        if(wide)fields[key].Foreground=B(valid?Accent:Secondary);
    }
    public void Refresh(Snapshot s,Readout? live){
        var last=s.Messages.LastOrDefault();var turn=s.Turns.LastOrDefault();
        if(!wide){
            Set("model",Model(s));Set("state",live!=null?"正在输出":Status(s));
            dot.Background=B(live!=null || s.Busy?"#39AC88":"#A0A7B0");
        }
        Set("source",live!=null?(wide?"实时速度 ≈":"实时速度（估算）"):last==null?"等待输出":"上段输出速度");
        var speed=live?.Rate??last?.Speed;
        Set("speed",Rate(speed));
        void Colorize(string field,string metric,double? value)=>StatusStrip.Tint(fields[field],StatusStrip.Stage(metric,value));
        Colorize("speed","速度",speed);
        if(!wide)fields["unit"].Foreground=fields["speed"].Foreground;
        Colorize("ttft","首字",turn?.Ttft/1000d);
        Colorize("percent","上下文",s.Context);
        if(!wide)bars["context"].Background=fields["percent"].Foreground;
        Set("sample",live!=null?$"{live.Tokens:N0} tokens  ·  {live.Seconds:0.0} s":last!=null?$"{last.Tokens:N0} tokens  ·  {last.Duration/1000d:0.00} s":wide?"":"—");
        if(wide)UpdateTrace(s,live);
        else{
            var data=(live?.History??s.Messages.Select(x=>x.Speed)).Where(x=>x>=0 && double.IsFinite(x)).TakeLast(32).ToArray();
            Set("range",live!=null?"实时趋势":data.Length==0?"等待正文":"最近 "+data.Length+" 段");
            Set("peak",data.Length>0?$"峰值 {data.Max():0.#}":"");
            plot.Update(data,(SolidColorBrush)fields["speed"].Foreground,live!=null);
        }
        Set("ttft",wide?Rate(turn?.Ttft/1000d):StatusStrip.FirstToken(turn?.Ttft));Set("本轮均速",s.Busy?"本轮均速":"上轮均速");
        double mean=Avg(s),pace=s.Pace;
        Colorize("turn","速度",pace);Colorize("avg","速度",mean);
        Set("turn",pace>=0?Rate(pace)+(wide?"":" t/s"):"—");Set("avg",mean>=0?Rate(mean)+(wide?"":" t/s"):"—");
        Set("percent",StatusStrip.Percent(s.Context));Set("window",s.Latest==null || s.Window<=0?"—":K(s.Latest.U.Total)+" / "+K(s.Window));
        if(!wide){Set("input",s.Latest==null?"—":K(s.Latest.U.Input));Set("hit",P(s.Latest?.U.Hit));Fill("context",s.Context);}
        var stamp=(s.Short??s.Week)?.At;
        Set("stamp",stamp==null?(wide?"当前会话还没有额度记录":"暂无快照"):stamp.Value.ToString(stamp.Value.Date==DateTime.Today?"HH:mm 更新":"MM/dd HH:mm 更新"));
        QuotaLine("short",s.Short);QuotaLine("week",s.Week);
        if(wide){
            foreach(var key in counters.Keys){
                var unit=fields[key=="speed"?"unit":key+"Unit"];
                unit.Visibility=fields[key].Text=="—"?Visibility.Collapsed:Visibility.Visible;
            }
            UpdateOverview(s);
        }
    }
}
