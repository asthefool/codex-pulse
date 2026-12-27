using static CodexPulse.UI;
using System.Diagnostics;
using System.Windows.Media.Animation;

namespace CodexPulse;

sealed record ModelUsage(string Name, long Total, long Fresh, long Cached, long Output, long Unsplit,int MissingTotals)
{
    public static ModelUsage From(string name, Usage sum)
    {
        if(!sum.HasInput || !sum.HasOutput || sum.MissingTotals>0 || sum.Input+sum.Output!=sum.Total)
            return new(name,sum.Total,0,0,0,sum.Total,sum.MissingTotals);
        return new(name,sum.Total,sum.CacheKnown?sum.Input-sum.Cached:0,
            sum.CacheKnown?sum.Cached:0,sum.Output,sum.CacheKnown?0:sum.Input,sum.MissingTotals);
    }
}

// 各时段只保留汇总；推理属于输出，底部四格用非重叠口径展示。
sealed record UsageBucket(DateTime Start, int Count, Usage Tokens, ModelUsage[] Models, UsageCost Cost)
{
    internal sealed class Builder(DateTime start)
    {
        readonly Dictionary<ModelProfile,Usage.Accumulator> profiles=[];
        UsageCost cost;
        Usage.Accumulator tokens;
        int count;
        public void Add(ModelProfile profile,Usage usage,UsageCost price){
            count++;
            cost+=price;
            tokens.Add(usage);
            ref var model=ref CollectionsMarshal.GetValueRefOrAddDefault(profiles,profile,out _);
            model.Add(usage);
        }
        public UsageBucket Finish(){
            var models=profiles.OrderByDescending(g=>g.Value.Total).ToArray();
            var shown=models.Take(models.Length>3?2:3)
                .Select(g=>ModelUsage.From(ProfileName(g.Key,true),g.Value.Value)).ToList();
            if (models.Length>3)
                shown.Add(ModelUsage.From($"其他 {models.Length-2} 种组合",Usage.Sum(models.Skip(2).Select(g=>g.Value.Value))));
            return new(start,count,tokens.Value,shown.ToArray(),cost);
        }
    }
}

sealed class UsageTrend : Grid
{
    internal static string Fresh => Dark ? "#FFAD72" : "#EB681D";
    internal static string Cache => Dark ? "#83B8FF" : "#2976D6";
    internal static string Reason => Dark ? "#BCACFC" : "#8060C8";
    internal static string Output => Dark ? "#57D8D2" : "#0796AB";
    internal static Border Dot(string shade) => new() { Background=B(shade), Width=5.5, Height=5.5, CornerRadius=new(3) };

    readonly UsageBucket[] data;
    readonly bool hourly;
    readonly TranslateTransform axisShift=new();
    readonly Canvas axis = new() { Height=18, IsHitTestVisible=false };
    readonly Canvas overlay = new() { IsHitTestVisible=false };
    readonly TextBlock highlight = T("", 11.5, Accent, true);
    readonly List<(int Index, TextBlock Text)> ticks = [];
    readonly Border peakTag;
    readonly int peak;
    readonly StackPanel title;
    readonly TextBlock hint;
    readonly Dictionary<(int Index,bool Compact), TipCard> cards = [];
    readonly TranslateTransform rulePosition=new(), pointPosition=new();
    readonly Canvas cursor=new(){IsHitTestVisible=false,Visibility=Visibility.Hidden,UseLayoutRounding=false,SnapsToDevicePixels=false};
    readonly TranslateTransform travel = new();
    const double CardWidth=242, CompactWidth=430;
    const double BelowGain=.53;
    readonly Canvas content = new();
    TipCard? activeCard;
    bool compact;
    readonly TipPaper inspector = new() { Width=CardWidth, Opacity=0, Visibility=Visibility.Hidden,
        UseLayoutRounding=false,SnapsToDevicePixels=false };
    readonly TranslateTransform stem=new();
    readonly ScaleTransform direction=new();
    readonly System.Windows.Shapes.Path tail;
    readonly TranslateTransform labelPosition=new();
    Point pointer;
    bool resuming;
    int selected = -1;
    ScrollViewer? viewport;
    internal SpeedTrace Chart { get; }
    internal int Selected => selected;
    internal double MarkerX=>rulePosition.X;
    internal Rect CardBounds=>inspector.Outline.Rect;
    // 浮卡在整个统计页上方，避免图表卡片按布局边界裁掉上半部。
    internal Canvas Details { get; } = new() { IsHitTestVisible=false };

    string Label(int i) => data[i].Start.ToString(hourly ? "HH:mm" : "MM/dd");

    public UsageTrend(UsageBucket[] buckets, bool byHour, SpeedTrace? previous, bool changed)
    {
        data = buckets;
        hourly = byHour;
        var series = buckets.Select(b => (double)b.Tokens.Total).ToArray();
        peak = Array.IndexOf(series, series.Max());
        int count = data.Length == 7 ? 7 : Math.Min(6, data.Length);
        var marks = Enumerable.Range(0, count).Select(i =>
            (int)Math.Round(i * (data.Length - 1d) / Math.Max(1, count - 1))).ToArray();
        Chart = new SpeedTrace { Mini=true, Height=124, ZeroBased=true, UsageTicks=marks, Cursor=Cursors.Hand };
        WheelScroll.PauseHover(Chart,()=>{
            if(selected>=0)Chart.InspectAt(-1);
            else if(inspector.Visibility==Visibility.Visible)Fade(inspector,0);
        });
        Chart.Update(series, B(Cache), false);
        Chart.MorphFrom(previous);
        foreach (int i in marks)
        {
            var label = T(Label(i), 11, Secondary);
            ticks.Add((i, label));
            axis.Children.Add(label);
        }
        axis.Children.Add(highlight);
        title = Row(SectionHeading("M2 2 V14 H15 M4 10 L7 7 10 9 14 4","用量趋势"), Gap(7), T(hourly ? "今天" : $"近 {data.Length} 天", 12, Muted));
        title.HorizontalAlignment = HorizontalAlignment.Left;
        bool partial=buckets.Any(b=>b.Tokens.MissingTotals>0);
        hint = T(partial ? "仅统计已知总量" : series[peak] == 0 ? "暂无用量" :
            (hourly ? $"按小时 · {data.Length} 个时段" : "按天") + "  ·  悬停查看", 11.5, Muted);
        var top=data[peak].Tokens;
        var tag = T($"{(partial?"已知峰值":"峰值")}  {Label(peak)}  ·  {Recorded(top.Total,top.MissingTotals)}", 11, Dark ? "#C5DFFF" : "#274868", true);
        peakTag = Box(tag, Dark ? "#29425D" : "#E5EFF9", 0, 6);
        peakTag.Padding = new(7, 2, 7, 2);
        tail=new System.Windows.Shapes.Path{Data=Geometry.Parse("M0 0 L6 5 Q8 7 10 5 L16 0"),Stroke=inspector.Edge,
            Fill=inspector.Fill,StrokeThickness=1,RenderTransform=new TransformGroup{Children={direction,stem}}};
        content.Clip=inspector.Outline;
        inspector.Child=new Canvas{Children={content,tail}};
        inspector.RenderTransform = travel;
        highlight.RenderTransform=labelPosition;
        resuming = !changed && previous?.IsMouseOver==true;
        overlay.Children.Add(peakTag);
        var rule=new System.Windows.Shapes.Line {Y2=Chart.Height,Stroke=B(Cache),StrokeThickness=1,
            StrokeDashArray=new DoubleCollection{1,2},Opacity=.5,RenderTransform=rulePosition};
        var dot=new Grid{Width=16,Height=16,RenderTransform=pointPosition};
        dot.Children.Add(new System.Windows.Shapes.Ellipse{Fill=B(Cache),Opacity=.14});
        dot.Children.Add(new System.Windows.Shapes.Ellipse{Width=8,Height=8,Fill=B(Cache),Stroke=B(Surface),StrokeThickness=1.5});
        cursor.Children.Add(rule);
        cursor.Children.Add(dot);
        overlay.Children.Add(cursor);
        Details.Children.Add(inspector);
        var plot = new Grid { Children = { Chart, overlay } };
        Children.Add(Stack(Pair(title,hint), Gap(24), plot, Gap(6), new Border{Child=axis,RenderTransform=axisShift}));
        Chart.Hover = (index,p) => {
            if(index!=selected)Select(index);
            if(index>=0)Follow(p);
        };
        Chart.CurveChanged=()=>{if(selected>=0)Follow(pointer);};
        Chart.SizeChanged += (_,_) => {
            rule.Y2=Chart.ActualHeight;
            ArrangeLabels();
            if(selected>=0)Follow(pointer);
        };
        axis.SizeChanged += (_,_) => ArrangeLabels();
        Loaded += (_,_) =>
        {
            viewport = FindViewer();
            if (viewport != null){
                viewport.ScrollChanged += OnScroll;
                FitChart();
            }
            if (Chart.IsMouseOver) Chart.InspectPoint(Mouse.GetPosition(Chart));
            PrepareCards();
            resuming = false;
        };
        Unloaded += (_,_) =>
        {
            if (viewport != null) viewport.ScrollChanged -= OnScroll;
            if(selected>=0)Chart.InspectAt(-1);
            Stop();
            viewport = null;
        };
        if (changed && Motion.On)
            axis.Loaded += (_,_) => Motion.Reveal(axis);
    }

    // 纸面、阴影和裁切共用轮廓。弹簧只改几何和位移，不逐帧改布局高度。
    sealed class TipPaper:Border
    {
        public readonly Brush Fill=B(Dark?"#282C32":Surface);
        public readonly Brush Edge=B(Dark?"#474C54":"#DFE6EF");
        public readonly RectangleGeometry Outline=new(){RadiusX=11,RadiusY=11};
        readonly Brush shadow=B(Dark?"#0D000000":"#05172B46");
        protected override void OnRender(DrawingContext dc)
        {
            dc.PushTransform(new TranslateTransform(0,4));
            for(int i=8;i>0;i--)dc.DrawGeometry(null,new Pen(shadow,2+i*i*.36),Outline);
            dc.Pop();
            dc.DrawGeometry(Fill,new Pen(Edge,1),Outline);
        }
    }

    ScrollViewer? FindViewer()
    {
        for (DependencyObject? p = this; p != null; p = VisualTreeHelper.GetParent(p))
            if (p is ScrollViewer viewer) return viewer;
        return null;
    }

    void OnScroll(object sender, ScrollChangedEventArgs e)
    {
        if(e.ViewportHeightChange!=0)FitChart();
        if (selected >= 0 && (e.VerticalChange != 0 || e.ViewportHeightChange!=0))
            Follow(Chart.IsMouseOver ? Mouse.GetPosition(Chart) : pointer);
    }

    // 最小窗口中，图表即便恰好居中，也为紧凑明细留出上下至少一侧的空间。
    void FitChart()
    {
        if(viewport is not {ViewportHeight:>0} viewer)return;
        double height=viewer.TranslatePoint(new Point(0,viewer.ViewportHeight),Details).Y
            -viewer.TranslatePoint(new Point(),Details).Y;
        Chart.MaxHeight=Math.Clamp(height-2*(86+4),104,Chart.Height);
    }

    static double WidthOf(FrameworkElement element)
    {
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return element.DesiredSize.Width;
    }

    void ArrangeLabels()
    {
        double width = Chart.ActualWidth;
        if (width < 1) return;
        double Left(int i, double w) => Math.Clamp(Chart.SampleX(i) - w/2, 0, Math.Max(0, width-w));
        bool active = selected >= 0;
        peakTag.Visibility = !active && data[peak].Tokens.Total > 0 ? Visibility.Visible : Visibility.Hidden;
        Canvas.SetLeft(peakTag, Left(peak, WidthOf(peakTag)));
        Canvas.SetTop(peakTag, -21);
        highlight.Visibility = active ? Visibility.Visible : Visibility.Hidden;
        highlight.Text = active ? Label(selected) : "";
        if(active)WidthOf(highlight);
        foreach (var (index,text) in ticks)Canvas.SetLeft(text,Left(index,WidthOf(text)));
        PositionLabel();
    }

    void PositionLabel()
    {
        double size=highlight.DesiredSize.Width;
        double x=Math.Clamp(MarkerX-size/2,0,Math.Max(0,Chart.ActualWidth-size));
        labelPosition.X=x;
        foreach(var (index,text) in ticks){
            double left=Canvas.GetLeft(text);
            bool hide=selected>=0 && (index==selected || left<x+size+5 && left+text.DesiredSize.Width+5>x);
            text.Visibility=hide?Visibility.Hidden:Visibility.Visible;
        }
    }

    void Select(int index)
    {
        bool entering = selected < 0;
        selected = index;
        sweep.Changed();
        cursor.Visibility=index<0?Visibility.Hidden:Visibility.Visible;
        if(entering || index<0)ArrangeLabels();
        else{
            highlight.Text=Label(index);
            WidthOf(highlight);
        }
        if (index < 0)
        {
            Stop();
            axisShift.Y=0;
            Fade(title,1);
            Fade(hint,1);
            Fade(inspector,0);
            return;
        }
        fresh=inspector.Visibility!=Visibility.Visible;
        inspector.Visibility=Visibility.Visible;
        if(entering)Fade(inspector,1);
    }

    // 用空闲时间准备卡片，页面换走、实时更新或高频滚动时让出 UI 线程。
    async void PrepareCards()
    {
        if(!IsVisible || viewport==null)return;
        bool dense=AvailableSpace().Compact;
        double width=WidthFor(dense);
        bool emptyReady=false;
        foreach(int i in Enumerable.Range(0,data.Length).OrderByDescending(i=>data[i].Models.Length)){
            if(data[i].Count==0){
                if(emptyReady)continue;
                emptyReady=true;
            }
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            if(!IsLoaded || !IsVisible || viewport is WheelScroll {Moving:true} || selected>=0)return;
            GetCard(i,dense,width);
        }
    }

    TipCard GetCard(int index,bool dense,double width)
    {
        // 空时段只有时间变化，复用同一套文字和度量。
        var key=(data[index].Count==0?-1:index,dense);
        if(!cards.TryGetValue(key,out var card)){
            cards[key]=card=Detail(data[index],dense);
            card.Visibility=Visibility.Hidden;
            Canvas.SetLeft(card,1);
            Canvas.SetTop(card,1);
            content.Children.Add(card);
        }
        if(card.Width!=width-2)card.Width=width-2;
        if(!card.IsMeasureValid)card.Measure(new Size(width-2,double.PositiveInfinity));
        return card;
    }

    double MeasureCard(double width)
    {
        var card=GetCard(selected,compact,width);
        if(activeCard!=card){
            if(activeCard!=null)activeCard.Visibility=Visibility.Hidden;
            activeCard=card;
            card.Reveal(extent.Value);
            card.Visibility=Visibility.Visible;
        }
        if(data[selected].Count==0 && card.Index!=selected){
            card.Time.Text=When(data[selected]);
            card.Index=selected;
        }
        if(inspector.Width!=width)inspector.Width=width;
        double h=card.DesiredSize.Height+2;
        if(inspector.Height!=h)inspector.Height=h;
        return h;
    }

    bool Animate => Motion.On && IsLoaded && IsVisible && !resuming && viewport is not WheelScroll {Moving:true};

    void Fade(UIElement element, double to)
    {
        if ((double)element.GetAnimationBaseValue(OpacityProperty)==to && (element!=inspector || Animate))return;
        double from = element.Opacity;
        element.Opacity = to;
        var fade = Animate ? Motion.Ease(from,to,to==1?125:115) : null;
        if (element==inspector && to==0)
        {
            if (fade==null) inspector.Visibility=Visibility.Hidden;
            else{
                // 擦过边缘又移回时保留上一帧亮度，避免突然闪灭。
                fade.EasingFunction=new SineEase {EasingMode=EasingMode.EaseInOut};
                fade.Completed+=(_,_)=>{ if (selected<0) inspector.Visibility=Visibility.Hidden; };
            }
        }
        element.BeginAnimation(OpacityProperty,fade);
    }

    // 每帧只读最后一次输入。位置与尺寸各自保留当前速度，折返时不用重新从零开始。
    internal struct Spring
    {
        public double Value,Velocity;
        public void Reset(double value){Value=value;Velocity=0;}
        public void Move(double target,double rate,double dt)
        {
            double dx=Value-target,b=Velocity+rate*dx,k=Math.Exp(-rate*dt);
            Value=target+(dx+b*dt)*k;
            Velocity=(Velocity-rate*b*dt)*k;
            if(Math.Abs(Value-target)<.12 && Math.Abs(Velocity)<10)Reset(target);
        }
    }

    // 用最近约 30 ms 的实际位移估计扫动速度。快速路过的时段只换摘要，
    // 一旦放慢或停在同一时段就展开，避免每经过一个峰值都伸缩一次。
    internal struct Sweep(double start)
    {
        double last=start,speed,age;
        public void Changed()=>age=0;
        public bool Passing(double x,double dt)
        {
            if(dt<=0)return false;
            age+=dt;
            double blend=1-Math.Exp(-dt*32);
            speed+=(Math.Abs(x-last)/dt-speed)*blend;
            last=x;
            return age<.085 && speed>260;
        }
    }

    enum Placement { Above, Below, Left, Right }
    Placement placement;
    Sweep sweep;
    Spring horizontal,vertical,extent;
    Point origin, goal;
    double topEdge,bottomEdge,desiredHeight,limit,belowStart;
    bool tracking,fresh;
    long stamp;

    // 只根据视口确定方向和排版，切时段时始终为完整的三行明细预留空间。
    (double Above,double Below,bool Compact) AvailableSpace()
    {
        origin=Chart.TranslatePoint(new Point(),Details);
        var viewer=viewport??FindViewer();
        topEdge=viewer==null ? 4 : viewer.TranslatePoint(new Point(0,4),Details).Y;
        bottomEdge=viewer==null ? Details.ActualHeight-4 :
            viewer.TranslatePoint(new Point(0,viewer.ViewportHeight-4),Details).Y;
        double above=origin.Y-topEdge,below=bottomEdge-origin.Y-Chart.ActualHeight;
        return (above,below,Chart.ActualWidth>=420 && Math.Max(above,below)<(below>above?219:188));
    }

    double WidthFor(bool dense)=>dense?Math.Min(CompactWidth,Chart.ActualWidth):CardWidth;

    void Follow(Point p)
    {
        if(selected<0)return;
        pointer=p;
        // 光点和读数响应本次输入。浮卡跟随手势，曲线的高度不参与下方浮卡的移动。
        var point=Chart.MarkerAt(p.X);
        rulePosition.X=point.X;
        pointPosition.X=point.X-8;
        pointPosition.Y=point.Y-8;
        PositionLabel();

        var previous=placement;
        bool wasCompact=compact;
        var space=AvailableSpace();
        compact=space.Compact;
        double w=Chart.ActualWidth,h=Chart.ActualHeight;
        bool below=space.Below>space.Above;
        double room=below?space.Below:space.Above;
        bool side=room<(compact?82:186);
        if(side)compact=false;
        double width=side?Math.Min(CardWidth,Math.Max(180,w*.5-14)):WidthFor(compact);
        desiredHeight=MeasureCard(width);
        double u=Math.Clamp(p.X/Math.Max(1,w),0,1);
        // 让卡面略偏向指针左边。将整条横轴映射到可用行程，靠近边缘仍能移动。
        double x=(w-width)*u*(.54+.46*u),y;
        bool raiseAxis=below && room<116;
        if(side){
            bool right=p.X<w/2+(previous==Placement.Right?5:previous==Placement.Left?-5:0);
            placement=right?Placement.Right:Placement.Left;
            x=right?p.X+16:p.X-width-16;
            y=origin.Y+p.Y;
        }else if(below){
            placement=Placement.Below;
            // 留出完整横轴和尖角，纵向行程由指针控制。低矮视口的刻度改放在图上方。
            belowStart=origin.Y+h+(raiseAxis?11:32);
            limit=origin.Y+Math.Max(p.Y,point.Y)+9;
            y=belowStart+BelowGain*p.Y;
        }else{
            placement=Placement.Above;
            limit=origin.Y+Math.Min(p.Y,point.Y)-11;
            y=origin.Y+.72*p.Y-18;
            // 靠近高峰时预先让出空间，保留纵向手势的分量。
            for(int i=0;i<data.Length;i++){
                double high=(h-10)*data[i].Tokens.Total/Math.Max(1d,data[peak].Tokens.Total);
                double dx=Math.Abs(Chart.SampleX(i)-p.X);
                y=Math.Min(y,origin.Y+h-21-high+dx*.68+(p.Y-h)*.36);
            }
        }
        axisShift.Y=placement==Placement.Below && raiseAxis ? -h-26:0;
        goal=new(origin.X+Math.Clamp(x,0,Math.Max(0,w-width)),y);
        bool animate=Animate;
        bool reset=fresh || placement!=previous || wasCompact!=compact || !animate;
        if(reset){
            sweep=new(p.X);
            horizontal.Reset(goal.X);
            bool above=placement==Placement.Above;
            vertical.Reset(goal.Y+(animate?(above?7:-7):0));
            extent.Reset(desiredHeight);
            tail.Visibility=placement is Placement.Above or Placement.Below?Visibility.Visible:Visibility.Hidden;
            direction.ScaleY=above?1:-1;
            fresh=false;
        }
        if(reset || !tracking)Present();
        if(!animate){Stop();return;}
        if(tracking || Settled)return;
        stamp=Stopwatch.GetTimestamp();
        CompositionTarget.Rendering+=Advance;
        tracking=true;
    }

    bool Settled=>horizontal.Value==goal.X && vertical.Value==goal.Y && extent.Value==desiredHeight;
    void Stop()
    {
        if(!tracking)return;
        CompositionTarget.Rendering-=Advance;
        tracking=false;
    }

    void Advance(object? sender,EventArgs args)
    {
        if(selected<0 || !IsLoaded || !IsVisible){Stop();return;}
        long now=Stopwatch.GetTimestamp();
        double dt=Stopwatch.GetElapsedTime(stamp,now).TotalSeconds;
        stamp=now;
        Step(dt);
    }

    void Step(double dt)
    {
        horizontal.Move(goal.X,80,dt);
        vertical.Move(goal.Y,63,dt);
        bool passing=sweep.Passing(pointer.X,dt);
        double target=passing ? activeCard!.SummaryHeight : desiredHeight;
        extent.Move(target,40,dt);
        Present();
        if(Settled)Stop();
    }

    void Present()
    {
        double width=inspector.Width,h=extent.Value;
        double x=horizontal.Value,y=vertical.Value;
        switch(placement){
            case Placement.Above:y=Math.Min(y,limit)-h;break;
            case Placement.Below:
                double range=BelowGain*Chart.ActualHeight;
                y=belowStart+(y-belowStart)*Math.Clamp((bottomEdge-h-belowStart)/range,0,1);
                y=Math.Max(y,limit);
                break;
            case Placement.Left:x=Math.Min(x,origin.X+pointer.X-width-7);y-=h/2;break;
            case Placement.Right:x=Math.Max(x,origin.X+pointer.X+7);y-=h/2;break;
        }
        x=Math.Clamp(x,origin.X,Math.Max(origin.X,origin.X+Chart.ActualWidth-width));
        y=Math.Clamp(y,topEdge,Math.Max(topEdge,bottomEdge-h));
        travel.X=x;
        travel.Y=y;
        stem.X=Math.Clamp(origin.X+MarkerX-x-8,10,width-26);
        stem.Y=placement==Placement.Above?h-1:1;
        var bounds=new Rect(0,0,width,h);
        if(inspector.Outline.Rect!=bounds)inspector.Outline.Rect=bounds;
        activeCard!.Reveal(h);
        bool covers=y<origin.Y-20 && y+h>origin.Y-50;
        Fade(title,covers && x<origin.X+title.ActualWidth+6 ? 0 : 1);
        Fade(hint,covers && x+width+hint.ActualWidth+6>origin.X+Chart.ActualWidth ? 0 : 1);
    }

    // 摘要立即更新，整行有空间才出现。浮卡变高时不缩放字体，也不露出半行。
    sealed class TipCard(TextBlock time,StackPanel rows):Border
    {
        public TextBlock Time=>time;
        public int Index=-1;
        public StackPanel? Models;
        public double SummaryHeight=>2+Padding.Top+Padding.Bottom+rows.Children[0].DesiredSize.Height+
            (rows.Children.Count>1?rows.Children[1].DesiredSize.Height:0);

        public void Reveal(double height)
        {
            void Show(StackPanel items,bool summary){
                double space=height-2-Padding.Top;
                for(int i=0;i<items.Children.Count;i++){
                    var row=items.Children[i];
                    space-=row.DesiredSize.Height;
                    if(i==0 && summary)continue;
                    double opacity=Math.Clamp(space/Padding.Bottom,0,1);
                    if(row.Opacity!=opacity)row.Opacity=opacity;
                }
            }
            Show(rows,true);
            if(Models!=null)Show(Models,false);
        }
    }

    static FrameworkElement Meter(ModelUsage m,long total)
    {
        var bar = new Grid { Height=3, Background=B(Line) };
        foreach (var (n,color) in new[]{(m.Fresh,Fresh),(m.Cached,Cache),(m.Unsplit,Slate),(m.Output,Output)})
        {
            if (n<=0) continue;
            bar.ColumnDefinitions.Add(new(){Width=new(n,GridUnitType.Star)});
            var segment=new Border { Background=B(color) };
            Grid.SetColumn(segment,bar.Children.Count);
            bar.Children.Add(segment);
        }
        bar.ColumnDefinitions.Add(new(){Width=new(Math.Max(0,total-m.Total),GridUnitType.Star)});
        bar.SizeChanged+=(_,_)=>bar.Clip=new RectangleGeometry(new Rect(bar.RenderSize),1.5,1.5);
        return bar;
    }

    // 思考档位保留在模型名之后，省略号只截断过长的模型名。
    string When(UsageBucket item)=>hourly ? $"{item.Start:M月d日 HH:mm} – {item.Start.Hour+1:00}:00" : $"{item.Start:yyyy年M月d日}";

    TipCard Detail(UsageBucket item,bool compact)
    {
        var u = item.Tokens;
        var time=T(When(item),11,Muted);
        var head = Pair(time,T($"{item.Count:N0} 次",11,Muted,true));
        var amount = T(Recorded(u.Total,u.MissingTotals),16,Ink,true);
        var cost = item.Cost;
        var price = T((cost.Partial?"部分 ":"")+cost.Dollars,12,cost.Priced==0?Muted:Cache,true);
        var total = Pair(Row(amount,Gap(4),T("TOKEN",10,Muted,true)),price);
        var rows = compact && item.Count==0?Stack(Cells((-1,head),(22,Gap(1)),(-1,total))) : Stack(head,total);
        var card=new TipCard(time,rows) { Child=rows,Padding=new(10,compact?4:8,10,compact?4:8),VerticalAlignment=VerticalAlignment.Top };
        if (item.Count > 0)
        {
            var models=compact?Stack():rows;
            foreach (var model in item.Models)
            {
                var share = u.Total > 0 ? (double)model.Total/u.Total : 0;
                var label = ModelLabel(model.Name);
                var ratio = T(u.Total<=0 || u.MissingTotals>0?"—":P(100*share),10.5,Muted);
                ratio.TextAlignment = TextAlignment.Right;
                ratio.Width = 43;
                models.Children.Add(Stack(Gap(compact?2:5),Pair(label,Row(Gap(5),T(Recorded(model.Total,model.MissingTotals),11.5,Ink,true),ratio)),
                    Gap(compact?1:2.5),Meter(model,u.Total)));
            }
            FrameworkElement Part(string label, long? count, string color) =>
                Stack(Row(Dot(color),Gap(3),T(label,10,Muted)),Gap(1),T(count is long n?K(n):"—",11.5,Ink,true));
            var parts=Cells((-1,u.CacheKnown?Part("新输入",u.Input-u.Cached,Fresh):Part("总输入",u.KnownInput,Slate)),
                (-1,Part("缓存",u.CacheKnown?u.Cached:null,Cache)),(-1,Part("推理",u.Reasoning,Reason)),
                (-1,u.Body is long body?Part("其余输出",body,Output):Part("总输出",u.KnownOutput,Output)));
            if(compact){
                var divider=new Border { Width=1,Background=B(Line),Margin=new(0,2,0,2) };
                rows.Children.Add(Stack(Gap(2),parts));
                card.Models=models;
                card.Child=null;
                card.Child=Cells((-1,rows),(20,divider),(-1,models));
            }else{
                var divider=new Border { Height=1,Background=B(Line),Margin=new(0,6,0,5) };
                rows.Children.Add(Stack(divider,parts));
            }
        }
        return card;
    }
}
