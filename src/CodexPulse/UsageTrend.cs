using static CodexPulse.UI;

namespace CodexPulse;

sealed record ModelUsage(string Name, long Total, long Fresh, long Cached, long Output, long UnsplitInput)
{
    public static ModelUsage From(string name, IEnumerable<Usage> rows)
    {
        var sum=Usage.Sum(rows);
        return new(name,sum.Total,sum.CacheKnown?sum.Input-sum.Cached:0,
            sum.CacheKnown?sum.Cached:0,sum.Output,sum.CacheKnown?0:sum.Input);
    }
}

// 各时段只保留汇总；推理属于输出，底部四格用非重叠口径展示。
sealed record UsageBucket(DateTime Start, int Count, Usage Tokens, ModelUsage[] Models, UsageCost Cost)
{
    internal static UsageBucket[] Build(IEnumerable<Call> calls, DateTime since, int days, DateTime now)
    {
        var hourly = days == 1;
        var groups = calls.ToLookup(c => hourly ? c.At.Hour : (c.At.Date - since).Days);
        return Enumerable.Range(0, hourly ? now.Hour + 1 : days).Select(i =>
        {
            var rows = groups[i];
            var usage = Usage.Sum(rows.Select(c=>c.U));
            var models = rows.GroupBy(c => c.Profile)
                .OrderByDescending(g => g.Sum(c => c.U.Total)).ToArray();
            var shown = models.Take(models.Length>3 ? 2 : 3)
                .Select(g => ModelUsage.From(ProfileName(g.Key,true),g.Select(c=>c.U))).ToList();
            if (models.Length>3)
                shown.Add(ModelUsage.From($"其他 {models.Length-2} 种组合",models.Skip(2).SelectMany(g=>g).Select(c=>c.U)));
            return new UsageBucket(hourly ? since.AddHours(i) : since.AddDays(i), rows.Count(), usage,
                shown.ToArray(), UsageCost.Sum(rows));
        }).ToArray();
    }
}

sealed class UsageTrend : Grid
{
    internal static string Fresh => Dark ? "#FFAD72" : "#DF631F";
    internal static string Cache => Dark ? "#85B9FF" : "#3479BE";
    internal static string Reason => Dark ? "#BCACFC" : "#8060C8";
    internal static string Output => Dark ? "#56D5C4" : "#109E98";
    internal static Border Dot(string shade) => new() { Background=B(shade), Width=5, Height=5, CornerRadius=new(3) };

    readonly UsageBucket[] data;
    readonly bool hourly;
    readonly Canvas axis = new() { Height=18, IsHitTestVisible=false };
    readonly Canvas overlay = new() { IsHitTestVisible=false };
    readonly TextBlock highlight = T("", 11.5, Accent, true);
    readonly List<(int Index, TextBlock Text)> ticks = [];
    readonly Border peakTag;
    readonly int peak;
    readonly StackPanel title;
    readonly TextBlock hint;
    readonly Dictionary<int, Border> cards = [];
    readonly TranslateTransform travel = new();
    const double CardWidth = 242;
    readonly TranslateTransform lift = new();
    readonly Border content = new() { ClipToBounds=true };
    readonly Border inspector = new() { Width=CardWidth, Opacity=0, Visibility=Visibility.Hidden };
    Point pointer, target;
    double desiredHeight;
    bool tracking, resuming;
    long lastFrame;
    int selected = -1;
    ScrollViewer? viewport;
    internal SpeedTrace Chart { get; }
    internal int Selected => selected;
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
        Chart = new SpeedTrace { Mini=true, Height=142, ZeroBased=true, UsageTicks=marks, Cursor=Cursors.Hand };
        Chart.Update(series, B(Cache), false);
        Chart.MorphFrom(previous);
        foreach (int i in marks)
        {
            var label = T(Label(i), 11.5, Muted);
            ticks.Add((i, label));
            axis.Children.Add(label);
        }
        axis.Children.Add(highlight);
        title = Row(H("用量趋势"), Gap(7), T(hourly ? "今天" : $"近 {data.Length} 天", 12, Muted));
        title.HorizontalAlignment = HorizontalAlignment.Left;
        hint = T(series[peak] == 0 ? "暂无用量" :
            (hourly ? $"按小时 · {data.Length} 个时段" : "按天") + "  ·  悬停查看", 11.5, Muted);
        var tag = T($"峰值  {Label(peak)}  ·  {K(series[peak])}", 11, Dark ? "#C5DFFF" : "#274868", true);
        peakTag = Box(tag, Dark ? "#29425D" : "#E5EFF9", 0, 6);
        peakTag.Padding = new(7, 2, 7, 2);
        var shadow = new Border { Background=B(Surface),CornerRadius=new(11),
            Effect=new System.Windows.Media.Effects.DropShadowEffect { Color=B(Dark?"#000000":"#172B46").Color,
                BlurRadius=21, ShadowDepth=5, Direction=270, Opacity=Dark?.46:.18 } };
        var paper = Box(content, Dark?"#282C32":Surface,0,11,true);
        paper.BorderBrush=B(Dark?"#474C54":"#E1E6ED");
        inspector.Child = new Grid { Children={shadow,paper}, RenderTransform=lift };
        inspector.RenderTransform = travel;
        resuming = !changed && previous?.IsMouseOver==true;
        overlay.Children.Add(peakTag);
        Details.Children.Add(inspector);
        var plot = new Grid { Children = { Chart, overlay } };
        Children.Add(Stack(Pair(title,hint), Gap(24), plot, Gap(6), axis));
        Chart.Inspect = (index,_,_) => Select(index);
        // 浮卡跟随指针，只有跨过采样点的中线才切换数据。
        Chart.MouseMove += (_,e) => Follow(e.GetPosition(Chart));
        Chart.SizeChanged += (_,_) => ArrangeLabels();
        axis.SizeChanged += (_,_) => ArrangeLabels();
        Loaded += (_,_) =>
        {
            viewport = FindViewer();
            if (viewport != null) viewport.ScrollChanged += OnScroll;
            if (Chart.IsMouseOver) Chart.InspectAt(Mouse.GetPosition(Chart).X);
            resuming = false;
        };
        Unloaded += (_,_) =>
        {
            if (viewport != null) viewport.ScrollChanged -= OnScroll;
            StopTracking();
            viewport = null;
        };
        if (changed && Motion.On)
            axis.Loaded += (_,_) => Motion.Reveal(axis);
    }

    ScrollViewer? FindViewer()
    {
        for (DependencyObject? p = this; p != null; p = VisualTreeHelper.GetParent(p))
            if (p is ScrollViewer viewer) return viewer;
        return null;
    }

    void OnScroll(object sender, ScrollChangedEventArgs e)
    {
        if (selected >= 0 && e.VerticalChange != 0)
            Follow(Chart.IsMouseOver ? Mouse.GetPosition(Chart) : pointer,true);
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
        double size = WidthOf(highlight);
        double x = active ? Left(selected,size) : 0;
        Canvas.SetLeft(highlight,x);
        foreach (var (index,text) in ticks)
        {
            double w = WidthOf(text);
            double left = Left(index,w);
            Canvas.SetLeft(text,left);
            text.Visibility = active && left < x+size+6 && left+w+6 > x ? Visibility.Hidden : Visibility.Visible;
        }
    }

    void Select(int index)
    {
        if (selected == index) return;
        bool entering = selected < 0;
        selected = index;
        ArrangeLabels();
        if (index < 0)
        {
            StopTracking();
            Fade(title,1);
            Fade(hint,1);
            Fade(inspector,0);
            return;
        }
        if (!cards.TryGetValue(index,out var card)) cards[index] = card = Detail(data[index]);
        content.Child = card;
        card.Measure(new Size(CardWidth-2,double.PositiveInfinity));
        desiredHeight = card.DesiredSize.Height+2;
        bool fresh = inspector.Visibility!=Visibility.Visible;
        inspector.Visibility = Visibility.Visible;
        var point = Chart.IsMouseOver ? Mouse.GetPosition(Chart) : new Point(Chart.SampleX(index),0);
        Follow(point,fresh);
        if (entering)
        {
            Fade(inspector,1);
            if (Animate && fresh)
                lift.BeginAnimation(TranslateTransform.YProperty,Motion.Ease(5,0,125));
        }
        else if (Animate)
        {
            // 保留外壳和投影，只淡入新时段的读数。
            card.BeginAnimation(OpacityProperty,Motion.Ease(.78,1,85));
        }
    }

    bool Animate => Motion.On && IsLoaded && !resuming;

    void Fade(UIElement element, double to)
    {
        if ((double)element.GetAnimationBaseValue(OpacityProperty)==to) return;
        double from = element.Opacity;
        element.Opacity = to;
        var fade = Animate ? Motion.Ease(from,to,to==1?120:85) : null;
        if (element==inspector && to==0)
        {
            if (fade==null) inspector.Visibility=Visibility.Hidden;
            else fade.Completed+=(_,_)=>{ if (selected<0) inspector.Visibility=Visibility.Hidden; };
        }
        element.BeginAnimation(OpacityProperty,fade);
    }

    void Follow(Point p, bool snap=false)
    {
        if (selected < 0) return;
        pointer = p;
        var origin = Chart.TranslatePoint(new Point(),Details);
        var viewer = viewport ?? FindViewer();
        double edge = viewer==null ? 4 : 5 + viewer.TranslatePoint(new Point(),Details).Y;
        double maxY = viewer==null ? Details.ActualHeight-4 : edge+viewer.ViewportHeight-10;
        double x = p.X-CardWidth/2, y = origin.Y+p.Y-desiredHeight-15;
        // 上方空间不足时移到指针旁。固定卡宽，避免在相邻空档反复翻边。
        if (y < edge && viewer!=null)
        {
            x = p.X < Chart.ActualWidth/2 ? p.X+12 : p.X-CardWidth-12;
            y = origin.Y+p.Y-desiredHeight/2;
        }
        target = new(origin.X+Math.Clamp(x,0,Math.Max(0,Chart.ActualWidth-CardWidth)),
            Math.Clamp(y,edge,Math.Max(edge,maxY-desiredHeight)));
        bool covers = target.Y < origin.Y-20 && target.Y+desiredHeight > origin.Y-50;
        Fade(title,covers && target.X < origin.X+title.ActualWidth+6 ? 0 : 1);
        Fade(hint,covers && target.X+CardWidth+hint.ActualWidth+6 > origin.X+Chart.ActualWidth ? 0 : 1);
        if (snap || !Animate)
        {
            Apply(1);
            return;
        }
        if (tracking) return;
        tracking = true;
        lastFrame = System.Diagnostics.Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += Track;
    }

    void StopTracking()
    {
        if (!tracking) return;
        CompositionTarget.Rendering -= Track;
        tracking = false;
    }

    // 每帧只追踪最新坐标，连续移动或突然反向时不反复重启动画。
    void Track(object? sender, EventArgs args)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double dt = System.Diagnostics.Stopwatch.GetElapsedTime(lastFrame,now).TotalMilliseconds;
        lastFrame=now;
        // 大小变化略慢，纯指针移动优先跟手。位置和高度同步插值，底边不越过指针。
        double tau = Math.Abs(desiredHeight-inspector.Height)>1 ? 42 : 24;
        Apply(1-Math.Exp(-dt/tau));
    }

    void Apply(double amount)
    {
        double Step(double a,double b) => !double.IsFinite(a) || Math.Abs(a-b)<.45 ? b : a+(b-a)*amount;
        travel.X = Step(travel.X,target.X);
        travel.Y = Step(travel.Y,target.Y);
        inspector.Height = Step(inspector.Height,desiredHeight);
        if (travel.X==target.X && travel.Y==target.Y && inspector.Height==desiredHeight) StopTracking();
    }

    static FrameworkElement Meter(ModelUsage m,long total)
    {
        var bar = new Grid { Height=3, Background=B(Line) };
        foreach (var (n,color) in new[]{(m.Fresh,Fresh),(m.Cached,Cache),(m.UnsplitInput,Slate),(m.Output,Output)})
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

    Border Detail(UsageBucket item)
    {
        var u = item.Tokens;
        string when = hourly ? $"{item.Start:M月d日 HH:mm} – {item.Start.Hour+1:00}:00" : $"{item.Start:yyyy年M月d日}";
        var head = Pair(T(when,11,Muted),T($"{item.Count:N0} 次",11,Muted,true));
        var amount = T(K(u.Total),16,Ink,true);
        var cost = item.Cost;
        var price = T((cost.Partial?"部分 ":"")+cost.Dollars,12,cost.Priced==0?Muted:Cache,true);
        var rows = Stack(head,Gap(2),Pair(Row(amount,Gap(4),T("TOKEN",10,Muted,true)),price));
        if (item.Count > 0)
        {
            foreach (var model in item.Models)
            {
                var share = u.Total > 0 ? (double)model.Total/u.Total : 0;
                var label = T(model.Name,11.5,Ink);
                var ratio = T(P(100*share),10.5,Muted);
                ratio.TextAlignment = TextAlignment.Right;
                ratio.Width = 43;
                rows.Children.Add(Gap(5));
                rows.Children.Add(Pair(label,Row(Gap(5),T(K(model.Total),11.5,Ink,true),ratio)));
                rows.Children.Add(Gap(2.5));
                rows.Children.Add(Meter(model,u.Total));
            }
            FrameworkElement Part(string label, long? count, string color) =>
                Stack(Row(Dot(color),Gap(3),T(label,10,Muted)),Gap(1),T(count is long n?K(n):"—",11.5,Ink,true));
            rows.Children.Add(new Border { Height=1,Background=B(Line),Margin=new(0,6,0,5) });
            rows.Children.Add(Cells((-1,u.CacheKnown?Part("新输入",u.Input-u.Cached,Fresh):Part("总输入",u.Input,Slate)),
                (-1,Part("缓存",u.CacheKnown?u.Cached:null,Cache)),(-1,Part("推理",u.Reasoning,Reason)),
                (-1,u.Body is long body?Part("其余输出",body,Output):Part("总输出",u.Output,Output))));
        }
        return new Border { Child=rows,Padding=new(10,8,10,8),VerticalAlignment=VerticalAlignment.Top };
    }
}
