using static CodexPulse.UI;
namespace CodexPulse;

sealed partial class CallTable
{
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

    static Grid TurnColumns(ColumnMap columns,UIElement? id=null,UIElement? model=null,NumberCell[]? values=null)
    {
        FrameworkElement[] cells=values!=null?values:new[]{"步数","耗时","输入","思考","正文","缓存","费用"}
            .Select(label=>Fit(ColumnTitle(label))).ToArray();
        var row=columns.Attach(Cells((86,Fit(id??ColumnTitle("轮次"),true)),
            (-145,Fit(model??ColumnTitle("模型 / 档位"),true))),cells);
        row.Margin=new(6,0,8,0);
        row.Height=values==null?29:TurnHeight;
        if(values==null)row.ToolTip="点击轮次查看匹配的步骤。用量和费用只计匹配步骤，耗时为整轮。\n费用颜色取本轮最高单步费用，* 表示部分未定价。";
        return row;
    }

    sealed class TurnContent
    {
        readonly SourceBadge source=new();
        readonly TextBlock title=T("",CellSize,Ink);
        readonly ProfileLabel model=new(163);
        readonly TextBlock multiple=T("多种模型",CellSize,Ink);
        readonly NumberCell[] values=Enumerable.Range(0,7).Select(i=>new NumberCell(Ink,i is 5 or 6){Margin=new(i==1?8:5,0,0,0)}).ToArray();
        public readonly Grid Line;
        public TurnContent(ColumnMap columns,bool open)
        {
            var chevron=new System.Windows.Shapes.Path{
                Data=Geometry.Parse(open?"M1 3 L5 7 L9 3":"M3 1 L7 5 L3 9"),Width=11,Height=11,
                Stroke=B(open?Accent:Muted),StrokeThickness=1.4,StrokeLineJoin=PenLineJoin.Round,
                VerticalAlignment=VerticalAlignment.Center};
            Line=TurnColumns(columns,Row(chevron,Gap(4),source,Gap(4),title),new Grid{Children={model,multiple}},values);
        }
        public void Set(Border button,IGrouping<CallKey,CallStep> group)
        {
            var step=group.First();
            var a=new CallTotals(group);
            source.Set(step);
            title.Text="#"+step.Round;
            var profiles=group.Select(x=>x.Call.Profile).Distinct().ToArray();
            bool single=profiles.Length==1;
            model.Visibility=single?Visibility.Visible:Visibility.Collapsed;
            multiple.Visibility=single?Visibility.Collapsed:Visibility.Visible;
            if(single)model.Set(profiles[0]);
            else multiple.Text=$"{profiles.Length} 种模型 / 档位";
            values[0].Text=a.Count.ToString();
            values[1].Text=step.Running?"进行中":Sec(step.Turn?.Duration);
            values[2].Text=K(a.Input);
            values[3].Text=Tokens(a.Thought);
            values[4].Text=Tokens(a.Body);
            values[5].Text=P(a.Hit);
            values[5].Foreground=Paint(CacheShade(a.Hit));
            values[6].Text=a.Dollars;
            values[6].Foreground=Paint(a.Cost.Priced==0?Shade.Muted:group.Max(x=>CostShade(UsageCost.ForCall(x.Call))));
            button.ToolTip=$"{step.Source.Name}  ·  {step.Call.At:MM/dd HH:mm:ss}\n"+
                string.Join("、",profiles.Select(p=>ProfileName(p)))+"\n"+Details(a)+
                (step.Turn is {} t?$"\n整轮首字 {Seconds(t.Ttft>=0?t.Ttft:null)}  ·  轮均速 {Rate(t.Speed)} tok/s  ·  工具 {Sec(t.Tools)}":"");
        }
    }

    StackPanel? openRound;
    bool warming,expandedTimed;
    static IGrouping<CallKey,CallStep> RoundOf(StackPanel row)=>(IGrouping<CallKey,CallStep>)row.Tag;
    IGrouping<CallKey,CallStep>[] MatchedRounds()=>matchedRounds??=matches.GroupBy(x=>x.RoundKey).ToArray();

    // 首次切到按轮之前，利用空闲时间预排当页行。每批最多两行，优先响应输入。
    void PrepareRounds()
    {
        if(warming || !IsLoaded || !IsVisible || !IsHitTestVisible ||
           mode!=ViewMode.Steps || matches.Length==0 || rounds.Children.Count>0)return;
        var groups=MatchedRounds();
        int count=Math.Min(Count,groups.Length);
        warming=true;
        var snapshot=matches;
        int index=0;
        void Prepare()
        {
            warming=false;
            if(mode!=ViewMode.Steps || !IsLoaded || !IsVisible || !IsHitTestVisible ||
               !ReferenceEquals(snapshot,matches) || index!=rounds.Children.Count)return;
            int until=Math.Min(count,index+2);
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
            if(index>=count)return;
            warming=true;
            Dispatcher.InvokeAsync(Prepare,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        Dispatcher.InvokeAsync(Prepare,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    void ShowTurns(IGrouping<CallKey,CallStep>[] groups)
    {
        // 折叠行按位置改数值。展开行跟随轮次移动，保留详情和键盘焦点。
        while(rounds.Children.Count<groups.Length)rounds.Children.Add(Stack());
        if(openRound!=null && expanded!=null){
            int position=Array.FindIndex(groups,g=>g.Key==expanded);
            int old=rounds.Children.IndexOf(openRound);
            if(position>=0 && old>=0){
                if(position!=old || !groups[position].SequenceEqual(RoundOf(openRound)))KeepStepPosition(openRound);
                if(position!=old){
                    // 只替换原位置和目标位置，其余按钮保留原来的行底色和事件。
                    rounds.Children.RemoveAt(old);
                    rounds.Children.Insert(old,Stack());
                    rounds.Children.RemoveAt(position);
                    rounds.Children.Insert(position,openRound);
                }
            }
        }
        openRound=null;
        for(int i=0;i<groups.Length;i++){
            var group=groups[i];
            var row=(StackPanel)rounds.Children[i];
            bool open=group.Key==expanded;
            bool wasOpen=row.Children.Count==2;
            bool same=row.Tag!=null && group.SequenceEqual(RoundOf(row));
            row.Tag=group;
            if(row.Children.Count==0 || open!=wasOpen){
                row.Children.Clear();
                row.Children.Add(RoundButton(row,group));
            }else if(!same){
                var button=(Border)row.Children[0];
                System.Windows.Automation.AutomationProperties.SetName(button,RoundName(group.First()));
                button.ToolTip=null;
                button.Tag=null;
            }
            if(!open)continue;
            openRound=row;
            if(!same || !wasOpen || expandedTimed!=TimedColumns)Expand(row,group);
        }

        if(rounds.Children.Count>groups.Length)
            rounds.Children.RemoveRange(groups.Length,rounds.Children.Count-groups.Length);
        if(openRound==null){expanded=null;ExpandedSteps=0;}
        if(pinned!=null && (activeDetail==null || !rounds.IsAncestorOf(activeDetail)))CloseDetail();
        AlignTurns();
        UpdateTurnViewport();
        PrepareExpansion();
    }

    bool ReadingExpanded()
    {
        if(openRound==null)return false;
        if(pinned!=null || openRound.IsKeyboardFocusWithin)return true;
        double top=openRound.TranslatePoint(new Point(),Viewer).Y;
        return top<Viewer.ViewportHeight && top+openRound.ActualHeight>0;
    }

    // 新步骤倒序插到前面时，用原来读到的第一条可见步骤校正偏移。等正常布局完成再量位置。
    void KeepStepPosition(StackPanel row)
    {
        if(Viewer.VerticalOffset<=0 || Viewer is WheelScroll {Moving:true} ||
           row.Children[1] is not Border {Child:StackPanel nested})return;
        foreach(var line in nested.Children.OfType<LineItem>()){
            double y=line.TranslatePoint(new Point(),Viewer).Y;
            if(y>=Viewer.ViewportHeight)break;
            if(y+line.ActualHeight<=0)continue;
            void Restore(object? sender,EventArgs args){
                Viewer.LayoutUpdated-=Restore;
                if(openRound!=row || !row.IsAncestorOf(line) || Viewer is WheelScroll {Moving:true})return;
                double shift=line.TranslatePoint(new Point(),Viewer).Y-y;
                if(Math.Abs(shift)>.5)Viewer.ScrollToVerticalOffset(Viewer.VerticalOffset+shift);
            }
            Viewer.LayoutUpdated+=Restore;
            break;
        }
    }

    void AlignTurns()
    {
        if(mode!=ViewMode.Turns || Viewer.ViewportHeight<TurnHeight)return;
        double height=Viewer.ViewportHeight;
        var n=(int)(height/TurnHeight);
        var dpi=VisualTreeHelper.GetDpi(this).DpiScaleY;
        double Edge(int i)=>Math.Round(i*Math.Floor(height*dpi+.001)/n)/dpi;
        int slot=0;
        double NextHeight(){
            slot++;
            return Edge(slot)-Edge(slot-1);
        }
        for(int i=0;i<rounds.Children.Count;i++){
            var row=(StackPanel)rounds.Children[i];
            ((Border)row.Children[0]).Height=NextHeight();
            // 短轮的展开区占完整轮次行的高度，保持后面的记录对齐视口底边。
            if(row==openRound && row.Children[1] is Border {Child:StackPanel nested} block){
                bool fit=ExpandedSteps<n && nested.Children.Count==ExpandedSteps+1;
                var header=(Grid)nested.Children[0];
                double inset=block.Padding.Top+block.Padding.Bottom+block.BorderThickness.Bottom;
                header.Height=fit?NextHeight()-inset:stepHeader.Height;
                for(int j=1;j<=ExpandedSteps;j++)
                    ((LineItem)nested.Children[j]).Height=fit?NextHeight():StepHeight;
            }
        }
    }

    // 长轮保留已访问的行，来回滚动不重复测量。跳到任意位置都从视口反推首行。
    void UpdateExpandedViewport()
    {
        if(openRound?.Children.Count!=2 || openRound.Children[1] is not Border {Child:StackPanel nested} ||
           ExpandedSteps==0 || Viewer.ViewportHeight<=0)return;
        double top=nested.TranslatePoint(new Point(0,((Grid)nested.Children[0]).Height),Viewer).Y;
        int first=Math.Max(0,(int)Math.Floor(-top/StepHeight)-2);
        int end=Math.Min(ExpandedSteps,(int)Math.Ceiling((Viewer.ViewportHeight-top)/StepHeight)+2);
        for(int i=first;i<end;i++)((LineItem)nested.Children[i+1]).ShowContent(true);
    }

    static string RoundName(CallStep step)=>$"{step.Tag} 第 {step.Round} 轮";
    Border RoundButton(StackPanel row,IGrouping<CallKey,CallStep> group)
    {
        bool open=expanded==group.Key;
        var button=Btn(RoundName(group.First()),()=>ToggleRound(row,RoundOf(row)),
            open,null,open?SelectedFill:RowFill(rounds.Children.IndexOf(row)),open?SelectedHover:Hover);
        button.Padding=new(0);
        button.CornerRadius=new(4);
        button.Height=TurnHeight;
        button.Child=null;
        button.GotKeyboardFocus+=(_,_)=>ShowRound(row);
        if(open || mode==ViewMode.Steps && rounds.Children.Count<=Math.Ceiling(Viewer.ViewportHeight/TurnHeight)+3)
            BindRound(button,group,open);
        return button;
    }

    void BindRound(Border button,IGrouping<CallKey,CallStep> group,bool open)
    {
        if(button.Tag!=null)return;
        if(button.Child is not Grid {Tag:TurnContent content}){
            content=new TurnContent(turnColumns,open);
            content.Line.Tag=content;
            button.Child=content.Line;
        }
        content.Set(button,group);
        button.Tag=group.Key;
    }
    void ShowRound(StackPanel row)
    {
        var button=(Border)row.Children[0];
        BindRound(button,RoundOf(row),row==openRound);
        button.Child.Visibility=Visibility.Visible;
    }
    void UpdateTurnViewport()
    {
        if(mode!=ViewMode.Turns || Viewer.ViewportHeight<=0)return;
        double y=-Viewer.VerticalOffset;
        foreach(StackPanel row in rounds.Children){
            var button=(Border)row.Children[0];
            if(y+button.Height>=-2*TurnHeight && y<Viewer.ViewportHeight+2*TurnHeight || button.IsKeyboardFocused)
                ShowRound(row);
            else if(button.Tag==null && button.Child!=null)button.Child.Visibility=Visibility.Collapsed;
            y+=button.Height;
            if(row==openRound)y+=((Border)row.Children[1]).ActualHeight;
        }
        UpdateExpandedViewport();
    }

    // 展开区独占一屏可复用的行。按轮浏览时分批准备，避免单击时同步构造十几套单元格。
    readonly Queue<LineItem> spareSteps=[];
    bool preparingSteps;
    int BufferRows=>(int)Math.Ceiling(Viewer.ViewportHeight/StepHeight)+2;
    LineItem StepRow(int i)
    {
        var line=new LineItem(stepColumns,i,_=>{},Detail);
        line.MouseEnter+=(_,_)=>line.Highlight(true);
        line.MouseLeave+=(_,_)=>line.Highlight(pinned==line.Step.Key);
        return line;
    }
    void PrepareExpansion()
    {
        if(preparingSteps || !IsLoaded || !IsVisible || !IsHitTestVisible || openRound!=null ||
           mode!=ViewMode.Turns || groups==null || Viewer.ViewportHeight<=0)return;
        var sample=groups.Skip(Pending+page*Count).Take(Count).MaxBy(g=>g.Count());
        if(sample==null || spareSteps.Count>=Math.Min(BufferRows,sample.Count()))return;
        var steps=sample.Take(BufferRows).ToArray();
        var prior=groups;
        void Prepare(){
            preparingSteps=false;
            if(mode!=ViewMode.Turns || openRound!=null || prior!=groups || !IsLoaded || !IsVisible ||
               !IsHitTestVisible || Viewer is WheelScroll {Moving:true})return;
            int end=Math.Min(steps.Length,spareSteps.Count+2);
            while(spareSteps.Count<end){
                int i=spareSteps.Count;
                var row=StepRow(i);
                row.Set(steps[i],TimedColumns);
                row.ShowContent(true);
                // 脱离视觉树时默认是 96 DPI。沿用真实视口，否则挂载后所有字形都要重排。
                VisualTreeHelper.SetRootDpi(row,VisualTreeHelper.GetDpi(Viewer));
                row.UseLayoutRounding=UseLayoutRounding;
                row.SnapsToDevicePixels=SnapsToDevicePixels;
                row.Measure(new Size(Viewer.ViewportWidth,double.PositiveInfinity));
                row.Arrange(new Rect(0,0,Viewer.ViewportWidth,StepHeight));
                spareSteps.Enqueue(row);
            }
            if(end<steps.Length)Schedule();
        }
        void Schedule(){
            preparingSteps=true;
            Dispatcher.InvokeAsync(Prepare,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        Schedule();
    }
    void RecycleExpansion()
    {
        if(openRound?.Children.Count!=2 || openRound.Children[1] is not Border {Child:StackPanel block})return;
        int count=BufferRows;
        while(spareSteps.Count<count && block.Children.Count>1 && block.Children[1] is LineItem line){
            block.Children.RemoveAt(1);
            line.Highlight(false);
            spareSteps.Enqueue(line);
        }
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
            RecycleExpansion();
            previous.Children.Clear();
            previous.Children.Add(RoundButton(previous,RoundOf(previous)));
            openRound=null;
        }
        if(!close){
            row.Children.Clear();
            row.Children.Add(RoundButton(row,group));
            Expand(row,group);
            if(Motion.On && IsLoaded)Motion.Reveal((Border)row.Children[1]);
        }
        AlignTurns();
        UpdateTurnViewport();
        Viewer.UpdateLayout();
        double target=Math.Clamp(y,0,Math.Max(0,Viewer.ViewportHeight-row.ActualHeight));
        Viewer.ScrollToVerticalOffset(Viewer.VerticalOffset+row.TranslatePoint(new Point(),Viewer).Y-target);
    }

    void Expand(StackPanel row,IGrouping<CallKey,CallStep> group)
    {
        openRound=row;
        if(row.Children.Count==1){
            var block=Box(Stack(StepHeader()),Surface,0,0);
            block.UseLayoutRounding=false;
            block.BorderBrush=B(Line);block.BorderThickness=new(0,0,0,1);
            block.Padding=new(0,1,0,5);
            row.Children.Add(block);
        }
        var nested=(StackPanel)((Border)row.Children[1]).Child;
        stepColumns.SetTiming((Grid)nested.Children[0],TimedColumns);
        var lines=nested.Children.OfType<LineItem>().ToDictionary(line=>line.Step.Key);
        int total=group.Count();
        // 追加记录把已选步骤挤出当前批次时，保留到该步为止。
        if(pinned is {} key && total>limit){
            int position=group.TakeWhile(x=>x.Key!=key).Count();
            if(position<total)limit=Math.Max(limit,position+1);
        }
        int i=0;
        foreach(var child in group.Take(limit)){
            var line=lines.GetValueOrDefault(child.Key);
            bool changed=line?.Step!=child;
            if(line==null){
                line=spareSteps.TryDequeue(out var spare)?spare:StepRow(i);
                line.Height=StepHeight;
            }
            if(changed || expandedTimed!=TimedColumns)line.Set(child,TimedColumns);
            if(i<BufferRows)line.ShowContent(true);
            if(line.Parent==null)nested.Children.Insert(i+1,line);
            else if(nested.Children[i+1]!=line){
                nested.Children.Remove(line);
                nested.Children.Insert(i+1,line);
            }
            line.Stripe(i++);
            if(pinned==child.Key && (changed || activeDetail!=line))ShowDetail(line);
        }
        expandedTimed=TimedColumns;
        ExpandedSteps=i;
        string label=$"再显示 {Math.Min(Count,total-i)} 步";
        if(total>i && nested.Children.Count==i+2 && nested.Children[i+1] is Border {Child:TextBlock t} button){
            if(t.Text!=label){
                t.Text=label;
                System.Windows.Automation.AutomationProperties.SetName(button,label);
            }
            return;
        }
        if(nested.Children.Count>i+1)nested.Children.RemoveRange(i+1,nested.Children.Count-i-1);
        if(total<=i)return;
        var more=Btn(label,()=>{
            limit+=Count;
            Expand(row,RoundOf(row));
            AlignTurns();
        },true);
        more.HorizontalAlignment=HorizontalAlignment.Center;
        nested.Children.Add(more);
    }

    // 色条和明细行共用费用排序，分母只包含能够计价的调用。
    void ShowSummary()
    {
        summaryRows.Children.Clear();
        if(matches.Length==0)return;
        var total=SummaryTotals=matchedTotals??=new CallTotals(matches);
        var parts=matches.GroupBy(x=>x.Call.Profile)
            .Select(g=>(Profile:g.Key,Data:new CallTotals(g)))
            .OrderByDescending(m=>m.Data.Cost.Usd).ThenByDescending(m=>m.Data.Tokens).ToArray();
        var sum=Stack();
        sum.Margin=new(5,10,5,9);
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
        sum.Children.Add(Rule());
        sum.Children.Add(Pair(H("费用构成"),T($"{parts.Length:N0} 组模型与档位",LabelSize,Muted)));
        sum.Children.Add(Gap(8));
        string[] colors=Dark?["#72ADFF","#55D6B0","#B29AF2","#F2B55D","#FB848C","#6FC8DD"]:
            ["#3982DE","#1AA689","#9070DA","#E79738","#DB6371","#389CB8"];
        var strip=new Grid{Height=7,Background=B(Line)};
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
            var row=SummaryRow(Row(chip,Gap(6),label),a,share,i);
            row.ToolTip=ProfileName(profile)+"\n"+Details(a);
            data.Children.Add(row);
        }
        strip.SizeChanged+=(_,_)=>strip.Clip=new RectangleGeometry(new Rect(strip.RenderSize),3.5,3.5);
        sum.Children.Add(strip);
        sum.Children.Add(Gap(8));
        sum.Children.Add(data);
        sum.Children.Add(new Border{Height=1,Background=B(Line)});
        sum.Children.Add(SummaryRow(T("合计",14,Ink,true),total,cost.Usd>0?1:null));
    }

    Border SummaryRow(UIElement? name=null,CallTotals? a=null,double? share=null,int index=0)
    {
        var line=Cells((-178,Fit(name??ColumnTitle("模型 / 档位"),true)));
        if(a==null)summaryColumns.Attach(line,new[]{"调用","输入","思考","正文","费用","占比"}
            .Select(label=>Fit(ColumnTitle(label))).ToArray());
        else summaryColumns.Attach(line,
            Fit(T(a.Count.ToString("N0"),CellSize)),Fit(T(K(a.Input),CellSize)),
            Fit(T(Tokens(a.Thought),CellSize)),Fit(T(Tokens(a.Body),CellSize)),
            Fit(T(a.Dollars,CellSize,Ink,true)),Fit(T(P(share*100),CellSize,Muted)));
        line.Height=a==null?30:34;
        var rest=RowFill(index);
        var box=Box(line,rest,0,4);
        box.Margin=new(-5,0,-5,0);box.Padding=new(5,0,5,0);
        if(a!=null){
            box.MouseEnter+=(_,_)=>Motion.Soft(box,Hover);
            box.MouseLeave+=(_,_)=>Motion.Soft(box,rest);
        }
        return box;
    }
}
