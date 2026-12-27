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
    Grid? sessionHeading, turnDetails;
    FrameworkElement? shortGauge, weekGauge;
    Border? tip,costCard;
    TextBlock? tipLabel;
    Grid? chartLabels;
    Decode[] recent=[];
    bool streaming;
    FrameworkElement? allowances;
    TextBlock? waiting;
    int inspecting=-1;
    static Border Card(UIElement content,double vertical)
    {
        var card=Sheet(content,0);
        card.Padding=new(Inset,vertical,Inset,vertical);
        return card;
    }

    void Overview(PanelLayout layout)
    {
        var body=Stack();
        foreach(var id in layout.Visible("overview")){
            FrameworkElement section=id switch{
                "metrics"=>MetricCards(layout),
                "trace"=>TraceCard(),
                "context"=>ContextCard=ContextSection(layout.Shows("context","legend")),
                "quota"=>QuotaCard=QuotaSection(layout.Shows("quota","reset")),
                "session"=>SessionCard(),
                "turn"=>TurnCard(),
                _=>throw new ArgumentOutOfRangeException(nameof(id))
            };
            if(body.Children.Count>0)body.Children.Add(Gap(CardGap));
            body.Children.Add(section);
        }
        Children.Add(body);
    }

    FrameworkElement MetricCards(PanelLayout layout)
    {
        var body=Stack();
        foreach(var row in MetricGrid.Rows(layout)){
            if(body.Children.Count>0)body.Children.Add(Gap(7));
            body.Children.Add(MetricGrid.Row(layout,row,MetricCard));
        }
        return body;
    }

    Border MetricCard(string key)
    {
        var (name,suffix,tip)=key switch{
            "speed"=>("上段输出速度","tok/s","实时速度由可见正文估算，输出结束后显示上一段正文的记录速度。"),
            "ttft"=>("上轮首字","s","上一轮完成记录中的首字延迟。"),
            "turn"=>("本轮均速","tok/s","本轮已记录输出除以本轮耗时，包含工具和等待。结束后显示上轮均速。"),
            "avg"=>("会话均速","tok/s","已完成且有输出的轮次，按总输出与总耗时计算，包含工具和等待。"),
            "cost"=>("最近一步估价","","最近一次调用的 API 估价。"),
            "hit"=>("会话缓存命中率","","当前会话的缓存读取量占输入总量的比例。"),
            "tokens"=>("会话总 Token","","当前会话的累计 Token 用量。"),
            _=>throw new ArgumentOutOfRangeException(nameof(key))
        };
        var title=key=="speed"?Field("source",12):Caption(name,12);
        var label=Field(key,21,Ink,true,true);
        var counter=counters[key]=new RollingValue(label,frequent:true);
        var reading=Row(counter);
        if(suffix!=""){
            var unit=Field(key+"Unit",11.5,Secondary,true);
            unit.Text=suffix;
            unit.Margin=new(key=="ttft"?2:4,0,0,4);
            unit.VerticalAlignment=VerticalAlignment.Bottom;
            reading.Children.Add(unit);
        }
        var value=new Viewbox{Child=reading,Height=28,StretchDirection=StretchDirection.DownOnly,
            HorizontalAlignment=HorizontalAlignment.Left};
        var card=Sheet(Stack(title,Gap(4),value),0);
        card.Padding=new(11,10,11,10);
        card.ToolTip=tip;
        if(key=="cost")costCard=card;
        return card;
    }

    Border ContextSection(bool showLegend)
    {
        meter=new ContextMeter(Field("remaining",12,Ink),showLegend);
        var percent=Field("percent",15,Ink,true);
        percent.FontWeight=FontWeights.SemiBold;
        var method=Box(Field("method",10.5,Accent,false,true),SelectedFill,0,6);
        method.Padding=new(6,1,6,1);
        var heading=SectionHeading("M1 5 L8 1.5 15 5 8 8.5 Z M1 8 L8 11.5 15 8 M1 11 L8 14.5 15 11","上下文窗口");
        var head=Pair(Row(heading,Gap(8),percent,Gap(9),method),
            Row(Field("window",13,Muted,true),Gap(12),fields["remaining"]));
        return Card(Stack(head,Gap(5),meter),10);
    }

    Border QuotaSection(bool showReset)
    {
        var heading=SectionHeading("M1 12 A7 7 0 1 1 15 12 M8 10 L11 6 M3 7 L4 7.5 M8 4 V5 M12 7.5 L13 7","剩余额度");
        shortGauge=Allowance("short","5 小时",showReset);
        weekGauge=Allowance("week","每周",showReset);
        allowances=Stack(Gap(8),Cells((-1,shortGauge),(26,Gap(1)),(-1,weekGauge)));
        var card=Card(Stack(Pair(heading,Field("stamp",11.5,Secondary)),allowances),11);
        card.ToolTip="当前会话记录的账号额度，包含同一账号的其他活动。";
        return card;
    }

    Border TraceCard()
    {
        plot.Height=50;
        plot.Cursor=Cursors.Cross;
        var heading=SectionHeading("M1 8 H4 L6 2 L9 14 L11 8 H15","速度曲线");
        chartLabels=Pair(Row(heading,Gap(8),Field("range",11.5,Secondary)),Row(Field("sample",11.5,Secondary,true),Gap(14),Field("peak",11.5)));
        tipLabel=T("",12,Ink);
        tip=Box(tipLabel,SelectedFill,0,6);
        tip.Padding=new(7,2,7,2);
        tip.Opacity=0;
        tip.IsHitTestVisible=false;
        tip.HorizontalAlignment=HorizontalAlignment.Left;
        tip.RenderTransform=new TranslateTransform();
        var line=new Grid{Height=20,Children={chartLabels,tip}};
        waiting=T("输出两段正文后显示趋势",12,Muted);
        waiting.HorizontalAlignment=HorizontalAlignment.Center;
        var trace=new Grid{Children={plot,waiting}};
        plot.Inspect=Inspect;
        WheelScroll.PauseHover(plot,()=>{if(inspecting>=0)plot.InspectAt(-1);});
        plot.SizeChanged+=(_,_)=>PositionTip(false);
        return Card(Stack(line,Gap(3),trace),8);
    }

    // 时间和速度一起沿曲线移动，指标卡始终反映最新样本。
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

    TextBlock DetailValue(string key)
    {
        var value=Field(key,16,Ink,true);
        value.FontWeight=FontWeights.SemiBold;
        return value;
    }

    FrameworkElement Detail(string key,string name)=>Stack(T(name,12,Muted),Gap(4),DetailValue(key));

    Border SessionCard()
    {
        var title=SectionHeading("M2 13 V8 H5 V13 Z M7 13 V3 H10 V13 Z M12 13 V6 H15 V13 Z","会话累计");
        sessionHeading=Pair(title,Row(DetailValue("total"),Gap(4),T("tokens",12,Muted)));
        sessionHeading.Background=Brushes.Transparent;
        var totals=Cells((-1,Detail("calls","调用次数")),(-1,Detail("turns","对话轮数")),
            (-1,Detail("sessionHit","缓存命中")),(-1,Detail("compactions","压缩次数")));
        return Card(Stack(sessionHeading,Gap(10),totals),12);
    }

    Border TurnCard()
    {
        var title=SectionHeading("M8 1.5 A6.5 6.5 0 1 1 8 14.5 A6.5 6.5 0 1 1 8 1.5 M8 4 V8 L11 10","上一轮");
        var prior=Pair(title,Field("completed",12));
        turnDetails=Cells((-1,Detail("duration","总耗时")),(-1,Detail("tools","工具耗时")),
            (-1,Detail("output","输出 Token")),(-1,Detail("requests","调用次数")));
        turnDetails.Background=Brushes.Transparent;
        return Card(Stack(prior,Gap(10),turnDetails),12);
    }

    void UpdateTrace(Snapshot s,Readout? live,double? speed)
    {
        bool changed=!ReferenceEquals(displayed,s);
        if(changed)recent=s.Messages.TakeLast(32).Where(m=>m.Speed>=0 && double.IsFinite(m.Speed)).ToArray();
        if(!changed && live==null && !streaming)return;
        streaming=live!=null;
        var data=live==null?recent.Select(m=>m.Speed).ToArray():
            live.History.TakeLast(32).Where(v=>v>=0 && double.IsFinite(v)).ToArray();
        bool ready=data.Length>=2;
        plot.Visibility=ready?Visibility.Visible:Visibility.Hidden;
        waiting!.Visibility=ready?Visibility.Hidden:Visibility.Visible;
        waiting.Text=streaming?"正在采样…":data.Length==0?"输出两段正文后显示趋势":"下一段输出后显示趋势";
        if(!ready && inspecting>=0)plot.InspectAt(-1);
        Set("range",streaming?"实时趋势":$"最近 {data.Length} 段");
        Set("peak",ready?$"峰值 {data.Max():0.0} tok/s":"");
        plot.Update(data,B(StatusStrip.ColorFor(StatusStrip.Stage("速度",speed))),streaming);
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
        if(QuotaCard!=null){
            Trend(shortGauge!,s.Short);
            Trend(weekGauge!,s.Week);
        }
        if(ReferenceEquals(displayed,s))return;
        displayed=s;
        if(allowances!=null)
            allowances.Visibility=s.Short!=null || s.Week!=null?Visibility.Visible:Visibility.Collapsed;
        if(meter!=null){
            var u=s.Latest?.U;
            bool available=u is {MissingTotals:0} && s.Window>0;
            Set("method",!available?"":s.Breakdown!=null?"分类估算":"按调用");
            fields["method"].ToolTip=s.Breakdown==null?"当前记录只有调用用量":s.Breakdown.Counts.Sum()>u?.Total?
                "本地分类已按记录总量等比折算。":"可见文本在本地分词，图片和加密内容等差额计入其他。";
            fields["window"].Visibility=fields["percent"].Visibility=((Border)fields["method"].Parent).Visibility=
                available?Visibility.Visible:Visibility.Collapsed;
            meter.Update(u,s.Window,s.Breakdown);
        }

        if(costCard!=null){
            var latest=s.Latest;
            var cost=latest==null?default:UsageCost.ForCall(latest);
            Set("cost",cost.Priced>0?cost.CallDollars:"—");
            costCard.ToolTip=latest==null?"暂无调用记录":$"最近一次调用 · {latest.At:HH:mm:ss}\n{cost.CallTip}";
        }
        Set("hit",P(s.Total.Hit));
        Set("tokens",Recorded(s.Total.Total,s.Total.MissingTotals));
        if(sessionHeading!=null){
            Set("total",Recorded(s.Total.Total,s.Total.MissingTotals));
            Set("calls",$"{s.Calls.Length:N0}");
            Set("turns",$"{s.Turns.Length:N0}");
            Set("sessionHit",P(s.Total.Hit));
            Set("compactions",$"{s.Compacts.Length:N0}");
            sessionHeading.ToolTip=(s.Total.CacheKnown?$"缓存 {s.Total.Cached:N0}":"缓存用量未完整记录")+
                $" / 输入 {Exact(s.Total.KnownInput)}"+string.Concat(s.Compacts.Reverse().Take(10)
                .Select(m=>$"\n{m.At:MM/dd HH:mm}  压缩前后    {Tokens(m.Before)} → "+(m.Waiting?"等待下一次调用":Tokens(m.After))));
        }
        if(turnDetails!=null){
            var x=s.Turns.LastOrDefault();
            Set("completed",x==null?"暂无完成记录":x.At.ToString("MM/dd HH:mm:ss 结束"));
            Set("duration",Sec(x?.Duration));
            Set("tools",Sec(x?.Tools));
            Set("output",Tokens(x?.Output));
            Set("requests",x==null?"—":$"{x.Count:N0}");
            turnDetails.ToolTip=x==null?null:$"{x.At:MM/dd HH:mm:ss}    输出 {Exact(x.Output)} tokens\n工具耗时按重叠区间合并。";
        }
    }
}
