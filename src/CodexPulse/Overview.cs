using static CodexPulse.UI;
namespace CodexPulse;

// 详情和悬停预览共用 HoverSheet 的读数。概览独有的元素只在打开或更换会话时创建。
sealed partial class HoverSheet
{
    internal Border? ContextCard {get;private set;}
    internal Border? QuotaCard {get;private set;}
    internal SpeedTrace Trace=>plot;
    internal string? InspectedSample=>inspecting<0?null:tipLabel?.Text;
    internal ContextMeter? Breakdown=>meter;
    ContextMeter? meter;
    Snapshot? displayed;
    Grid? sessionHeading;
    FrameworkElement? turnDetails, shortGauge, weekGauge;
    Border? tip;
    TextBlock? tipLabel;
    Grid? chartLabels;
    Decode[] recent=[];
    bool streaming;
    FrameworkElement? chart, allowances;
    TextBlock? waiting;
    int inspecting=-1;
    static Border Card(UIElement content,double vertical)
    {
        var card=Sheet(content,0);
        card.Padding=new(14,vertical,14,vertical);
        return card;
    }

    void Overview()
    {
        var speed=SpeedCard();
        meter=new ContextMeter(Field("remaining",12,Primary));
        var percent=Field("percent",15,Primary,true);
        percent.FontWeight=FontWeights.SemiBold;
        var head=Pair(Row(MetricTip.Layers(),Gap(6),H("上下文窗口"),Gap(8),percent,Gap(9),Field("method",12)),
            Row(Field("window",13,Secondary,true),Gap(12),fields["remaining"]));
        ContextCard=Card(Stack(head,Gap(5),meter),11);

        var gauge=new System.Windows.Shapes.Path {
            Data=Geometry.Parse("M1 11 A6 6 0 1 1 13 11 M7 9 L10 5.5 M2.6 6.5 L3.6 7 M7 3 V4 M11.4 6.5 L10.4 7"),
            Width=14,Height=14,Stroke=B(Primary),StrokeThickness=1.3,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,VerticalAlignment=VerticalAlignment.Center
        };
        shortGauge=Allowance("short","5 小时");
        weekGauge=Allowance("week","每周");
        allowances=Stack(Gap(9),Cells((-1,shortGauge),(26,Gap(1)),(-1,weekGauge)));
        QuotaCard=Card(Stack(Pair(Row(gauge,Gap(6),H("剩余额度")),Field("stamp",12)),allowances),12);
        QuotaCard.ToolTip="当前会话记录的账号额度，包含同一账号的其他活动。";
        Children.Add(Stack(speed,Gap(8),ContextCard,Gap(8),QuotaCard,Gap(10),SessionCard()));
    }

    Border SpeedCard()
    {
        FrameworkElement Number(string key,double size)
        {
            var label=Field(key,size,Primary,true);
            label.FontWeight=FontWeights.SemiBold;
            var counter=counters[key]=new RollingValue(label,frequent:true);
            var unit=Field(key=="speed"?"unit":key+"Unit",12,Secondary,true);
            unit.Text=key=="ttft"?"s":"tok/s";
            unit.Margin=new(key=="speed"?5:3,0,0,key=="speed"?6:3);
            unit.VerticalAlignment=VerticalAlignment.Bottom;
            return new Viewbox{Child=Row(counter,unit),StretchDirection=StretchDirection.DownOnly,
                HorizontalAlignment=HorizontalAlignment.Left,Height=key=="speed"?40:22};
        }
        var title=Field("source",13,Primary,false,true);
        var lead=Stack(title,Gap(1),Number("speed",32),Gap(2),Field("sample",12,Secondary,true));
        lead.ToolTip="实时速度按可见正文估算，输出结束后以 Codex 记录为准。";
        plot.Height=54;
        plot.Cursor=Cursors.Cross;
        chartLabels=Pair(Field("range",12),Field("peak",12));
        tipLabel=T("",12,Primary);
        tip=Box(tipLabel,Dark?"#393D45":"#EDF0F4",0,6);
        tip.Padding=new(7,2,7,2);
        tip.Opacity=0;
        tip.IsHitTestVisible=false;
        tip.HorizontalAlignment=HorizontalAlignment.Left;
        tip.RenderTransform=new TranslateTransform();
        var line=new Grid{Height=20,Children={chartLabels,tip}};
        chart=Stack(line,Gap(2),plot);
        waiting=T("输出两段正文后显示趋势",12,Secondary);
        waiting.HorizontalAlignment=HorizontalAlignment.Center;
        var trace=new Grid{Children={chart,waiting}};
        plot.Inspect=Inspect;
        plot.SizeChanged+=(_,_)=>PositionTip(false);

        FrameworkElement Detail(string key,string name,HorizontalAlignment align)
        {
            var label=Caption(name,12);
            var reading=Cells((0,label),(8,Gap(1)),(-1,Number(key,15)));
            reading.HorizontalAlignment=align;
            return reading;
        }
        Border Separator()=>new(){Background=B(Hair),Width=1,Height=14,VerticalAlignment=VerticalAlignment.Center};
        var other=Cells((-.9,Detail("ttft","上轮首字",HorizontalAlignment.Left)),(1,Separator()),
            (-1.2,Detail("turn","本轮均速",HorizontalAlignment.Center)),(1,Separator()),
            (-1.1,Detail("avg","会话均速",HorizontalAlignment.Right)));
        other.ToolTip="首字延迟以上一轮完成记录为准。轮均速度和会话均速包含工具运行与等待时间。";
        other.Background=Brushes.Transparent;
        return Card(Stack(Cells((152,lead),(12,Gap(1)),(-1,trace)),Divider(8),other),11);
    }

    // 时间和速度一起沿曲线移动，左侧主读数始终反映最新样本。
    void Inspect(int index,int count,double value)
    {
        bool active=index>=0, wasActive=inspecting>=0;
        inspecting=index;
        if(active){
            string name=!streaming && index<recent.Length && recent[index].End is >0 and <253402300800000
                ? DateTimeOffset.FromUnixTimeMilliseconds(recent[index].End).LocalDateTime.ToString("HH:mm:ss")
                : $"{index+1} / {count}";
            tipLabel!.Text=$"{name}    {Rate(value)} tok/s";
            PositionTip(wasActive);
        }
        if(wasActive==active)return;
        // 两组文字共享一条基线，先移除旧字形，再让新字形显现。
        chartLabels!.Visibility=active?Visibility.Hidden:Visibility.Visible;
        tip!.Opacity=active?1:0;
        tip.BeginAnimation(OpacityProperty,null);
        chartLabels.BeginAnimation(OpacityProperty,null);
        if(IsLoaded && Motion.On){
            UIElement visible=active?tip:chartLabels;
            visible.BeginAnimation(OpacityProperty,Motion.Ease(.58,1,115));
        }
    }
    void PositionTip(bool animate)
    {
        if(inspecting<0 || plot.ActualWidth<=0)return;
        tip!.Measure(new Size(double.PositiveInfinity,20));
        double width=tip.DesiredSize.Width;
        double x=Math.Clamp(plot.SampleX(inspecting)-width/2,0,Math.Max(0,plot.ActualWidth-width));
        var move=(TranslateTransform)tip.RenderTransform;
        if((double)move.GetAnimationBaseValue(TranslateTransform.XProperty)==x && animate)return;
        double from=move.X;
        move.X=x;
        move.BeginAnimation(TranslateTransform.XProperty,animate && Motion.On && IsLoaded?SpeedTrace.FollowSample(from,x):null);
    }

    Border SessionCard()
    {
        FrameworkElement Stat(string key,string name)
        {
            var val=Field(key,16,Primary,true);
            val.FontWeight=FontWeights.SemiBold;
            return Stack(T(name,12,Muted),Gap(4),val);
        }
        var amount=Field("total",16,Primary,true);
        amount.FontWeight=FontWeights.SemiBold;
        sessionHeading=Pair(H("会话累计"),Row(amount,Gap(4),T("tokens",12,Muted)));
        sessionHeading.Background=Brushes.Transparent;
        var totals=Cells((-1,Stat("calls","调用次数")),(-1,Stat("turns","对话轮数")),
            (-1,Stat("hit","缓存命中")),(-1,Stat("compactions","压缩次数")));
        var prior=Pair(H("上一轮"),Field("completed",12));
        var timing=Cells((-1,Stat("duration","总耗时")),(-1,Stat("tools","工具耗时")),
            (-1,Stat("output","输出 Token")),(-1,Stat("requests","调用次数")));
        timing.Background=Brushes.Transparent;
        turnDetails=timing;
        return Card(Stack(sessionHeading,Gap(12),totals,Divider(13),prior,Gap(12),turnDetails),14);
    }

    void UpdateTrace(Snapshot s,Readout? live)
    {
        bool changed=!ReferenceEquals(displayed,s);
        if(changed)recent=s.Messages.TakeLast(32).Where(m=>m.Speed>=0 && double.IsFinite(m.Speed)).ToArray();
        if(!changed && live==null && !streaming)return;
        streaming=live!=null;
        var data=live==null?recent.Select(m=>m.Speed).ToArray():
            live.History.TakeLast(32).Where(v=>v>=0 && double.IsFinite(v)).ToArray();
        bool ready=data.Length>=2;
        chart!.Visibility=ready?Visibility.Visible:Visibility.Hidden;
        waiting!.Visibility=ready?Visibility.Hidden:Visibility.Visible;
        waiting.Text=streaming?"正在采样…":data.Length==0?"输出两段正文后显示趋势":"下一段输出后显示趋势";
        if(!ready && inspecting>=0)plot.InspectAt(-1);
        Set("range",streaming?"实时趋势":$"最近 {data.Length} 段");
        Set("peak",ready?$"峰值 {data.Max():0.0} tok/s":"");
        plot.Update(data,(SolidColorBrush)fields["speed"].Foreground,streaming);
        // 两段速度恰好相同时仍需更新光点上方的采样时间。
        if(changed && inspecting>=0 && inspecting<data.Length)Inspect(inspecting,data.Length,data[inspecting]);
    }

    void UpdateOverview(Snapshot s)
    {
        void Trend(FrameworkElement target,Quota? q)
        {
            target.ToolTip=q==null?null:q.Trend()+(q.Reset is >0 and <253402300799?
                "\n重置时间 "+DateTimeOffset.FromUnixTimeSeconds(q.Reset).LocalDateTime.ToString("MM/dd HH:mm:ss"):"");
        }
        Trend(shortGauge!,s.Short);
        Trend(weekGauge!,s.Week);
        if(ReferenceEquals(displayed,s))return;
        bool known=s.Short!=null || s.Week!=null;
        allowances!.Visibility=known?Visibility.Visible:Visibility.Collapsed;
        displayed=s;
        var u=s.Latest?.U;
        bool available=u!=null && s.Window>0;
        Set("method",!available?"":s.Breakdown!=null?"分类估算":"按调用");
        fields["method"].ToolTip=s.Breakdown==null?"当前记录只有调用用量":s.Breakdown.Counts.Sum()>u?.Total?
            "本地分类已按记录总量等比折算。":"可见文本在本地分词，图片和加密内容等差额计入其他。";
        fields["window"].Visibility=fields["percent"].Visibility=available?Visibility.Visible:Visibility.Collapsed;
        meter!.Update(u,s.Window,s.Breakdown);

        var x=s.Turns.LastOrDefault();
        Set("total",K(s.Total.Total));
        Set("calls",$"{s.Calls.Length:N0}");
        Set("turns",$"{s.Turns.Length:N0}");
        Set("hit",P(s.Total.Hit));
        Set("compactions",$"{s.Compacts.Length:N0}");
        sessionHeading!.ToolTip=(s.Total.CacheKnown?$"缓存 {s.Total.Cached:N0}":"缓存用量未完整记录")+
            $" / 输入 {s.Total.Input:N0}"+string.Concat(s.Compacts.Reverse().Take(10)
            .Select(m=>$"\n{m.At:MM/dd HH:mm}  压缩前后    {K(m.Before)} → "+(m.After>0?K(m.After):"等待下一次调用")));
        Set("completed",x==null?"暂无完成记录":x.At.ToString("MM/dd HH:mm:ss 结束"));
        Set("duration",Sec(x?.Duration));
        Set("tools",Sec(x?.Tools));
        Set("output",x==null?"—":K(x.Output));
        Set("requests",x==null?"—":$"{x.Count:N0}");
        turnDetails!.ToolTip=x==null?null:$"{x.At:MM/dd HH:mm:ss}    输出 {x.Output:N0} tokens\n工具耗时按重叠区间合并。";
    }
}
