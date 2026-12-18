using static CodexPulse.UI;
namespace CodexPulse;

sealed partial class CallTable
{
    readonly Grid turnHeader=TurnColumns();
    CallKey? expanded;
    int limit=Count;
    internal CallKey? Expanded=>expanded;
    internal int ExpandedSteps {get;private set;}

    static Viewbox Fit(UIElement label,bool left=false)=>new(){
        Child=label,StretchDirection=StretchDirection.DownOnly,
        HorizontalAlignment=left?HorizontalAlignment.Left:HorizontalAlignment.Right,
        Margin=left?new(0,0,4,0):new(5,0,0,0)
    };
    static string Tokens(long? n)=>n is long v?K(v):"—";
    static string Exact(long? n)=>n?.ToString("N0")??"—";
    static string Details(CallTotals a)=>$"输入 {a.Input:N0}  ·  缓存 {Exact(a.HasCache?a.Cached:null)}\n"+
        $"输出 {a.Output:N0}  ·  思考 {Exact(a.Thought)}  ·  正文 {Exact(a.Body)}\n"+
        $"预估 {a.Cost.CallDollars}  {a.Cost.Yuan}  ·  {a.Cost.Missing:N0} 步未定价";

    static Grid TurnColumns(UIElement? id=null,UIElement? model=null,CallTotals? a=null,string elapsed="",Shade peak=Shade.Normal)
    {
        var ink=a==null?Muted:Ink;
        double size=a==null?LabelSize:CellSize;
        var cache=T(a==null?"缓存":P(a.Hit),size,Muted);
        if(a!=null)cache.Foreground=Paint(CacheShade(a.Hit));
        var fee=T(a==null?"费用":a.Dollars,size,ink,a!=null);
        if(a!=null)fee.Foreground=Paint(a.Cost.Priced==0?Shade.Muted:peak);
        var row=Cells((86,Fit(id??T("轮次",LabelSize,Muted),true)),
            (-145,Fit(model??T("模型 / 档位",LabelSize,Muted),true)),
            (-40,Fit(T(a==null?"步数":a.Count.ToString(),size,ink))),
            (-60,Fit(T(a==null?"耗时":elapsed,size,ink))),
            (-59,Fit(T(a==null?"输入":K(a.Input),size,ink))),
            (-47,Fit(T(a==null?"思考":Tokens(a.Thought),size,a==null?Muted:Purple))),
            (-47,Fit(T(a==null?"正文":Tokens(a.Body),size,ink))),
            (-57,Fit(cache)),(-68,Fit(fee)));
        row.Margin=new(6,0,8,0);
        row.Height=a==null?29:TurnHeight;
        if(a==null)row.ToolTip="点击轮次查看匹配的步骤。用量和费用只计匹配步骤，耗时为整轮。\n费用颜色取本轮最高单步费用，* 表示部分未定价。";
        return row;
    }

    StackPanel? openRound;
    bool warming;

    // 首次切到按轮之前，利用空闲时间预排当页行。每批最多两行，优先响应输入。
    void PrepareRounds()
    {
        if(warming || !IsLoaded || !IsVisible || !IsHitTestVisible ||
           mode!=ViewMode.Steps || matches.Length==0 || rounds.Children.Count>0)return;
        var groups=matches.GroupBy(x=>x.RoundKey).Take(Count).ToArray();
        warming=true;
        var snapshot=matches;
        int index=0;
        void Prepare()
        {
            warming=false;
            if(mode!=ViewMode.Steps || !IsLoaded || !IsVisible || !IsHitTestVisible ||
               !ReferenceEquals(snapshot,matches) || index!=rounds.Children.Count)return;
            int until=Math.Min(groups.Length,index+2);
            while(index<until){
                var group=groups[index++];
                var row=Stack();
                row.Tag=group;
                rounds.Children.Add(row);
                row.Children.Add(RoundButton(row,group));
                if(Viewer.ViewportWidth>0){
                    row.Measure(new Size(Viewer.ViewportWidth,double.PositiveInfinity));
                    row.Arrange(new Rect(0,0,Viewer.ViewportWidth,row.DesiredSize.Height));
                }
            }
            if(index>=groups.Length)return;
            warming=true;
            Dispatcher.InvokeAsync(Prepare,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        Dispatcher.InvokeAsync(Prepare,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    void ShowTurns(IGrouping<CallKey,CallStep>[] groups)
    {
        openRound=null;
        ExpandedSteps=0;
        if(rounds.Children.Count>groups.Length)
            rounds.Children.RemoveRange(groups.Length,rounds.Children.Count-groups.Length);
        for(int i=0;i<groups.Length;i++){
            var group=groups[i];
            var row=i<rounds.Children.Count?(StackPanel)rounds.Children[i]:Stack();
            if(row.Parent==null)rounds.Children.Add(row);
            // 不变的已折叠行保留字形和事件绑定，展开行在步骤变更时刷新。
            if(row.Children.Count==1 && group.Key!=expanded &&
                row.Tag is IGrouping<CallKey,CallStep> old && group.SequenceEqual(old))continue;
            row.Children.Clear();
            row.Tag=group;
            row.Children.Add(RoundButton(row,group));
            if(expanded==group.Key)Expand(row,group);
        }
        if(openRound==null)expanded=null;
        if(pinned!=null && (activeDetail==null || !rounds.IsAncestorOf(activeDetail)))CloseDetail();
        AlignTurns();
    }

    void AlignTurns()
    {
        if(mode!=ViewMode.Turns || Viewer.ViewportHeight<TurnHeight)return;
        double height=Viewer.ViewportHeight;
        var n=(int)(height/TurnHeight);
        var dpi=VisualTreeHelper.GetDpi(this).DpiScaleY;
        double Edge(int i)=>Math.Round(i*Math.Floor(height*dpi+.001)/n)/dpi;
        for(int i=0;i<rounds.Children.Count;i++){
            var row=(StackPanel)rounds.Children[i];
            ((Border)row.Children[0]).Height=Edge(i+1)-Edge(i);
            // 短轮的展开区占完整轮次行的高度，保持后面的记录对齐视口底边。
            if(row==openRound && ExpandedSteps<n && row.Children[1] is Border {Child:StackPanel nested}){
                nested.Children[0].SetValue(HeightProperty,Edge(1)-6);
                for(int j=1;j<=ExpandedSteps;j++)
                    ((LineItem)nested.Children[j]).Height=Edge(j+1)-Edge(j);
            }
        }
    }

    Border RoundButton(StackPanel row,IGrouping<CallKey,CallStep> group)
    {
        var step=group.First();
        var a=new CallTotals(group);
        bool open=expanded==group.Key;
        var profiles=group.Select(x=>x.Call.Profile).Distinct().ToArray();
        UIElement model;
        if(profiles.Length==1){
            var profile=new ProfileLabel(163);
            profile.Set(profiles[0]);
            model=profile;
        }else model=T($"{profiles.Length} 种模型 / 档位",CellSize,Ink);
        var chevron=new System.Windows.Shapes.Path{
            Data=Geometry.Parse(open?"M1 3 L5 7 L9 3":"M3 1 L7 5 L3 9"),Width=11,Height=11,
            Stroke=B(open?Accent:Muted),StrokeThickness=1.4,StrokeLineJoin=PenLineJoin.Round,
            VerticalAlignment=VerticalAlignment.Center};
        var id=Row(chevron,Gap(4),T(step.Tag+"  #"+step.Round,CellSize,step.Agent==0?Accent:Dark?"#FFB089":"#B95021",true));
        string elapsed=step.Running?"进行中":Sec(step.Turn?.Duration);
        var button=Btn($"{step.Tag} 第 {step.Round} 轮",()=>ToggleRound(row,group),
            open,null,open?SelectedFill:RowFill(rounds.Children.IndexOf(row)),open?SelectedHover:Hover);
        button.Padding=new(0);
        var peak=group.Max(x=>CostShade(UsageCost.ForCall(x.Call)));
        button.Child=TurnColumns(id,model,a,elapsed,peak);
        button.ToolTip=$"{step.Source.Name}  ·  {step.Call.At:MM/dd HH:mm:ss}\n"+
            string.Join("、",profiles.Select(p=>ProfileName(p)))+"\n"+Details(a)+
            (step.Turn is {} t?$"\n整轮首字 {Seconds(t.Ttft>=0?t.Ttft:null)}  ·  轮均速 {Rate(t.Speed)} tok/s  ·  工具 {Sec(t.Tools)}":"");
        return button;
    }

    // 折叠和展开只替换涉及的轮次。尽量保持点击位置，底部空间不足才滚动。
    void ToggleRound(StackPanel row,IGrouping<CallKey,CallStep> group)
    {
        CloseDetail();
        bool close=expanded==group.Key;
        double y=row.TranslatePoint(new Point(),Viewer).Y;
        expanded=close?null:group.Key;
        ExpandedSteps=0;
        limit=Count;
        if(openRound!=null){
            var previous=openRound;
            previous.Children.Clear();
            previous.Children.Add(RoundButton(previous,(IGrouping<CallKey,CallStep>)previous.Tag));
            openRound=null;
        }
        if(!close){
            row.Children.Clear();
            row.Children.Add(RoundButton(row,group));
            Expand(row,group);
            if(Motion.On && IsLoaded)Motion.Reveal((Border)row.Children[1]);
        }
        AlignTurns();
        Viewer.UpdateLayout();
        double target=Math.Clamp(y,0,Math.Max(0,Viewer.ViewportHeight-row.ActualHeight));
        Viewer.ScrollToVerticalOffset(Viewer.VerticalOffset+row.TranslatePoint(new Point(),Viewer).Y-target);
    }

    void Expand(StackPanel row,IGrouping<CallKey,CallStep> group)
    {
        openRound=row;
        var header=StepHeader();
        SetTimedColumns(header,TimedColumns);
        var nested=Stack(header);
        var block=Box(nested,Surface,0,0);
        block.BorderBrush=B(Line);block.BorderThickness=new(0,0,0,1);
        block.Padding=new(0,1,0,5);
        row.Children.Add(block);
        void Append(){
            foreach(var child in group.Skip(ExpandedSteps).Take(limit-ExpandedSteps)){
                var line=new LineItem(ExpandedSteps++,_=>{},Detail);
                line.Set(child,TimedColumns);
                line.MouseEnter+=(_,_)=>line.Highlight(true);
                line.MouseLeave+=(_,_)=>line.Highlight(pinned==child.Key);
                nested.Children.Add(line);
                if(pinned==child.Key)ShowDetail(line);
            }
            int remaining=group.Count()-ExpandedSteps;
            if(remaining<=0)return;
            var more=Btn($"再显示 {Math.Min(Count,remaining)} 步",()=>{
                nested.Children.RemoveAt(nested.Children.Count-1);
                limit+=Count;
                Append();
            },true);
            more.HorizontalAlignment=HorizontalAlignment.Center;
            nested.Children.Add(more);
        }
        Append();
    }

    // 色条和明细行共用费用排序，分母只包含能够计价的调用。
    void ShowSummary()
    {
        summaryRows.Children.Clear();
        if(matches.Length==0)return;
        var total=SummaryTotals=new CallTotals(matches);
        var parts=matches.GroupBy(x=>x.Call.Profile)
            .Select(g=>(Profile:g.Key,Data:new CallTotals(g)))
            .OrderByDescending(m=>m.Data.Cost.Usd).ThenByDescending(m=>m.Data.Tokens).ToArray();
        var sum=Stack();
        sum.Margin=new(9,10,9,9);
        summaryRows.Children.Add(sum);
        static FrameworkElement Metric(string label,string value,string caption,string color){
            var number=T(value,23,color,true);
            var note=T(caption,12.5,Muted);
            return Stack(T(label,LabelSize,Muted),Gap(3),new Viewbox{
                Height=31,StretchDirection=StretchDirection.DownOnly,Child=number,
                HorizontalAlignment=HorizontalAlignment.Left},Gap(2),note);
        }
        var cost=total.Cost;
        int turns=matches.Select(x=>x.RoundKey).Distinct().Count();
        int agents=matches.Select(x=>x.Source.Id).Distinct().Count();
        var stats=Cells((-1.16,Metric("预估费用",total.Dollars,cost.Priced==0?"暂无可用费率":cost.Yuan,Accent)),
            (-1,Metric("调用次数",total.Count.ToString("N0"),$"{turns} 轮 · {agents} 个来源",Ink)),
            (-1,Metric("总 Token",K(total.Tokens),"输出 "+K(total.Output),Ink)),
            (-.95,Metric("缓存命中率",P(total.Hit),"命中 "+Tokens(total.HasCache?total.Cached:null),
                ShadeColor(CacheShade(total.Hit)))));
        stats.ToolTip=Details(total);
        sum.Children.Add(stats);
        if(cost.Missing>0){
            sum.Children.Add(Gap(5));
            sum.Children.Add(T($"* {cost.Missing:N0} 步未定价，已计入用量，费用和占比仅统计已定价步骤。",11,Amber));
        }
        sum.Children.Add(Gap(20));
        sum.Children.Add(Pair(T("费用构成",14,Ink,true),T($"{parts.Length:N0} 组模型与档位",LabelSize,Muted)));
        sum.Children.Add(Gap(8));
        string[] colors=Dark?["#72ADFF","#55D6B0","#B29AF2","#F2B55D","#FB848C","#6FC8DD"]:
            ["#3982DE","#1AA689","#9070DA","#E79738","#DB6371","#389CB8"];
        var strip=new Grid{Height=9,Background=B(Line)};
        var header=SummaryRow();
        var data=Stack(header);
        for(int i=0;i<parts.Length;i++){
            var (profile,a)=parts[i];
            string color=colors[i%colors.Length];
            double? share=cost.Usd>0 && a.Cost.Priced>0?(double)(a.Cost.Usd/cost.Usd):null;
            if(share>0){
                var slice=new Border{Background=B(color),ToolTip=$"{ProfileName(profile)}   {a.Dollars}   {P(share*100)}"};
                Grid.SetColumn(slice,strip.ColumnDefinitions.Count);
                strip.ColumnDefinitions.Add(new(){Width=new(share.Value,GridUnitType.Star)});
                strip.Children.Add(slice);
            }
            var chip=new Border{Width=8,Height=8,CornerRadius=new(3),Background=B(color),VerticalAlignment=VerticalAlignment.Center};
            var label=new ProfileLabel(171);
            label.Set(profile);
            var row=SummaryRow(Row(chip,Gap(6),label),a,share);
            row.ToolTip=ProfileName(profile)+"\n"+Details(a);
            data.Children.Add(row);
        }
        strip.SizeChanged+=(_,_)=>strip.Clip=new RectangleGeometry(new Rect(strip.RenderSize),4.5,4.5);
        sum.Children.Add(strip);
        sum.Children.Add(Gap(8));
        sum.Children.Add(data);
        sum.Children.Add(new Border{Height=1,Background=B(Line)});
        sum.Children.Add(SummaryRow(T("合计",14,Ink,true),total,cost.Usd>0?1:null));
    }

    static Border SummaryRow(UIElement? name=null,CallTotals? a=null,double? share=null)
    {
        string ink=a==null?Muted:Ink;
        double size=a==null?LabelSize:CellSize;
        Grid line=Cells((-178,Fit(name??T("模型 / 档位",LabelSize,Muted),true)),
            (-48,Fit(T(a==null?"调用":a.Count.ToString("N0"),size,ink))),
            (-72,Fit(T(a==null?"输入":K(a.Input),size,ink))),
            (-60,Fit(T(a==null?"思考":Tokens(a.Thought),size,a==null?Muted:Purple))),
            (-60,Fit(T(a==null?"正文":Tokens(a.Body),size,ink))),
            (-80,Fit(T(a==null?"费用":a.Dollars,size,ink,a!=null))),
            (-65,Fit(T(a==null?"占比":P(share*100),size,Muted))));
        line.Height=a==null?32:35;
        var box=Box(line,Surface,0,5);
        if(a!=null){
            box.MouseEnter+=(_,_)=>Motion.Soft(box,Hover);
            box.MouseLeave+=(_,_)=>Motion.Soft(box,Surface);
        }
        return box;
    }
}
