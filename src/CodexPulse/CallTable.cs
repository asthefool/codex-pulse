using static CodexPulse.UI;
namespace CodexPulse;

// 调用按记录倒序显示。每一步独立计时，缓存、推理分别包含在输入、输出中。
sealed partial class CallTable : ListPage
{
    const int Count=30;
    const double CellSize=13.5, LabelSize=12.5, StepHeight=32, TurnHeight=36;
    static string RowFill(int index)=>index%2==0?Surface:Dark?"#26292E":"#F7F8FA";
    const string Threshold="命中率低于 60%、单次费用达到 $0.30 或单步首字超过 8 秒";
    const string SpeedGuide="单步速度 = 正文 Token ÷ 首字后的输出秒数，单位为 tok/s。正文包括工具参数。";
    const string FirstGuide="首字从本机 codex-lb 收到请求算到首个有效输出，可能是正文、推理或工具调用。";
    const string NoTiming="没有匹配到这一步的本地计时，速度与首字需要 codex-lb 记录";
    static string Seconds(long? ms)=>ms switch{
        null or <0=>"—", <100=>$"{ms}ms", >8000 and <8005=>$"{ms/1000d:0.000}s",
        <100000=>$"{ms/1000d:0.00}s", _=>$"{ms/60000}m{ms/1000%60:00}s"
    };
    static Brush SpeedInk(double? speed)=>speed switch{
        null=>B(Slate),>=60=>Paint(Shade.Blue),>=35=>B(Teal),>=20=>Paint(Shade.Warning),_=>Paint(Shade.Danger)};
    static string TimingTip(CallStep step){
        if(step.Timing is not {} time)return NoTiming+"。\n只显示单次请求的实测值，旧记录可能缺失。";
        string lines=$"本步耗时 {time.Duration:N0} ms";
        if(time.First==null)return lines+"  ·  未记录有效首字时间";
        lines+=$"  ·  首字 {time.First:N0} ms  ·  输出 {time.OutputTime:N0} ms";
        return lines+(step.Speed is double rate?
            $"\n正文 {step.Call.U.Body:N0} Token ÷ {time.OutputTime/1000d:0.000} 秒 = {Rate(rate)} tok/s"+
                (time.OutputTime<200?"\n输出不足 0.2 秒，短时速率波动较大。":""):
            "\n缺少有效正文用量或输出时长，无法计算速度。");
    }
    const string CacheGuide="缓存命中率  ·  85% 起绿色，60% 起蓝色，30% 起橙色，低于 30% 红色";
    const string CostGuide="单次估价  ·  $0.15 起橙色，$0.30 起红色，按未舍入金额判断。";
    readonly Action<bool,int> changed;
    readonly Border filterSlot=new(), previous, next, latest;
    readonly TextBlock count=T("",13,Ink), estimate=T("",13,Muted), number=T("",13,Ink,true);
    readonly Viewbox footerTotals;
    readonly TextBlock title=T("",13,Ink,true), duration=T("",12.5,Muted);
    readonly TextBlock delay=T("",12.5,Ink),outputTime=T("",12.5,Ink),rate=T("",13,Teal,true);
    readonly Grid phases=new(){Height=6,VerticalAlignment=VerticalAlignment.Center,Margin=new(16,0,16,0)};
    readonly FrameworkElement timeline;
    readonly TextBlock timingNote=T(NoTiming,12.5,Muted);
    const string SplitTip="思考 + 正文 = 总输出。正文为非推理输出，可能包含工具调用参数。\n记录缺少有效的思考用量时，两项均显示 —。";
    static readonly string[] Fields=["输入","含缓存","总输出","思考","正文","预估费用"];
    readonly TextBlock[] totals=Fields.Select(_=>T("",16,Ink,true)).ToArray();
    readonly Border inspector;
    readonly Grid list;
    const string AwaitingCall="记录首次调用后，即可查看用量与预估费用。";
    readonly TextBlock empty=H("暂无调用记录"), hint=T(AwaitingCall,12,Muted);
    readonly StackPanel message;
    Snapshot snapshot=null!;
    bool filtered;
    int page, pages, selected=-1;
    enum ViewMode { Turns, Steps, Summary }
    ViewMode mode=ViewMode.Steps;
    readonly Border switcher=new(), headings=new();
    readonly StackPanel pager;
    readonly Grid stepHeader;
    // 整个任务都没有逐步计时时，收起两列。翻页或筛选不会让表头来回跳动。
    internal bool TimedColumns {get;private set;}=true;
    readonly StackPanel rounds=new(), summaryRows=new();
    Frame? frame;
    CallIndex index=null!;
    CallKey? anchor, pinned;
    CallStep[] matches=[];
    internal CallTotals? SummaryTotals {get;private set;}
    internal bool DetailsOpen=>pinned!=null;
    internal int Pending {get;private set;}
    internal int VisibleCount {get;private set;}
    internal Call? Inspected=>mode==ViewMode.Steps && selected>=0 && selected<VisibleCount?((LineItem)rows.Children[selected]).Call:null;

    void Modes(double from=double.NaN)
    {
        switcher.Child=Segments(["按轮查看","按步查看","总汇总"],(int)mode,(i,x)=>{
            mode=(ViewMode)i;
            Modes(x);
            Choose(filtered,0,jump:true);
        },from,69,LabelSize,26);
    }

    public CallTable(ScrollViewer viewer,Action<bool,int> change):base(viewer,StepHeight)
    {
        Viewer.Content=null;
        Viewer.Content=new Grid{Children={rows,rounds,summaryRows}};
        changed=change;
        Border Arrow(bool back){
            string name=back?"上一页":"下一页";
            var b=Btn(name,()=>Choose(filtered,page+(back?-1:1)),false,null,Hover,Line);
            b.Width=b.Height=30;
            b.Padding=new(0);
            b.ToolTip=name;
            b.Child=new System.Windows.Shapes.Path{
                Data=Geometry.Parse(back?"M8 1 L3 6 L8 11":"M3 1 L8 6 L3 11"),Width=12,Height=12,
                Stroke=B(Ink),StrokeThickness=1.55,StrokeStartLineCap=PenLineCap.Round,
                StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,
                VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
            return b;
        }
        previous=Arrow(true);next=Arrow(false);
        number.TextAlignment=TextAlignment.Center;
        number.Width=65;number.Margin=new(2,0,2,0);
        latest=Btn("查看新调用",()=>Choose(filtered,0,jump:true),true);
        latest.ToolTip="回到第一条，继续跟随新调用";
        latest.Padding=new(4,4,4,4);
        Modes();
        for(int i=0;i<pickers.Length;i++)pickers[i]=Picker((Facet)i);
        var controls=Cells((0,switcher),(-1,Gap(1)),(91,pickers[0]),(6,Gap(1)),(105,pickers[1]),(6,Gap(1)),(91,pickers[2]));
        controls.Margin=new(5,0,5,6);
        pager=Row(previous,number,next);
        footerTotals=new Viewbox{Child=Row(count,estimate),StretchDirection=StretchDirection.DownOnly,
            HorizontalAlignment=HorizontalAlignment.Center,Margin=new(8,0,8,0)};
        latest.HorizontalAlignment=HorizontalAlignment.Center;
        var foot=Cells((132,filterSlot),(-1,new Grid{Children={footerTotals,latest}}),(132,pager));
        filterSlot.HorizontalAlignment=HorizontalAlignment.Left;
        pager.HorizontalAlignment=HorizontalAlignment.Right;
        foot.Margin=new(15,9,15,10);
        var bottom=Box(Stack(new Border{Height=1,Background=B(Line)},foot),Dark?"#25282D":"#F7F8FA",0,0);
        bottom.CornerRadius=new(0,0,11,11);bottom.Margin=new(-9,4,-9,-9);
        SetDock(bottom,Dock.Bottom);
        stepHeader=StepHeader();
        headings.BorderBrush=B(Line);
        headings.BorderThickness=new(0,0,0,1);
        headings.Margin=new(0,0,0,3);
        var head=Stack(controls,headings);
        SetDock(head,Dock.Top);

        var fields=new System.Windows.Controls.Primitives.UniformGrid{Rows=1};
        for(int i=0;i<Fields.Length;i++){
            var value=totals[i];
            value.FontWeight=FontWeights.SemiBold;
            if(i==3)value.Foreground=B(Purple);
            var fit=new Viewbox{Child=value,StretchDirection=StretchDirection.DownOnly,Height=24,
                Margin=new(0,0,5,0),HorizontalAlignment=HorizontalAlignment.Left};
            var field=Stack(T(Fields[i],LabelSize,Muted),Gap(2),fit);
            if(i is 2 or 3 or 4)field.ToolTip=SplitTip;
            fields.Children.Add(field);
        }
        title.Foreground=B(Accent);
        title.FontWeight=number.FontWeight=FontWeights.SemiBold;
        title.Margin=new(0,0,10,0);
        var close=Btn("收起详情",CloseDetail);
        close.Padding=new(4,0,4,0);
        close.Child=T("×",15,Muted);
        close.ToolTip="收起详情";
        title.MaxWidth=406;
        string waitColor=Dark?"#91B7FF":"#5089DF",outputColor=Dark?"#51CDB5":"#159E87";
        static StackPanel Phase(string label,string color,TextBlock value)=>Row(
            new Border{Background=B(color),Width=7,Height=7,CornerRadius=new(4),VerticalAlignment=VerticalAlignment.Center},
            Gap(5),T(label,LabelSize,Muted),Gap(5),value);
        foreach(string color in new[]{waitColor,outputColor}){
            var part=new Border{Background=B(color)};
            Grid.SetColumn(part,phases.ColumnDefinitions.Count);
            phases.ColumnDefinitions.Add(new());
            phases.Children.Add(part);
        }
        phases.SizeChanged+=(_,_)=>phases.Clip=new RectangleGeometry(new Rect(phases.RenderSize),3,3);
        timeline=Cells((0,Row(Phase("首字",waitColor,delay),Gap(16),Phase("输出",outputColor,outputTime))),
            (-1,phases),(0,rate));
        var times=new Grid{Height=22,Children={timeline,timingNote}};
        var detail=Stack(Pair(Fit(title,true),Row(duration,Gap(8),close)),Gap(3),times,Gap(6),fields);
        inspector=Sheet(detail,0);
        inspector.Padding=new(17,8,14,8);
        inspector.Margin=new(0,8,0,0);
        SetDock(inspector,Dock.Bottom);
        Children.Add(inspector);
        inspector.Visibility=Visibility.Collapsed;

        Viewer.ScrollChanged+=(_,a)=>{
            if(a.ViewportHeightChange!=0 && mode==ViewMode.Turns)AlignTurns();
            if(mode!=ViewMode.Steps || a.VerticalChange==0 || rows.IsMouseOver || VisibleCount==0)return;
            for(int i=0;i<VisibleCount;i++){
                var row=(LineItem)rows.Children[i];
                if(row.TranslatePoint(new Point(),Viewer).Y>=-.5){Inspect(i);break;}
            }
        };
        var clear=Btn("清除筛选",()=>{Array.Clear(keys);Choose(false,0,jump:true);},true);
        clear.HorizontalAlignment=HorizontalAlignment.Center;
        clear.Margin=new(0,12,0,0);
        message=Stack(empty,Gap(7),hint,clear);
        message.VerticalAlignment=VerticalAlignment.Center;
        empty.HorizontalAlignment=hint.HorizontalAlignment=HorizontalAlignment.Center;
        list=new Grid{Children={Viewer,message}};
        var body=new DockPanel{Children={head,bottom,list}};
        var table=Sheet(new Grid{Children={body,overlay}},0);
        table.Padding=new(10,11,10,10);
        Children.Add(table);
        PreviewMouseDown+=(_,e)=>{
            if(openPicker==null || e.OriginalSource is not DependencyObject hit)return;
            if(!overlay.IsAncestorOf(hit) && hit!=openPicker && !openPicker.IsAncestorOf(hit))CloseMenu();
        };
        PreviewKeyDown+=(_,e)=>{
            if(openPicker==null){
                if(e.Key==Key.Escape && pinned!=null){CloseDetail();e.Handled=true;}
                return;
            }
            if(e.Key==Key.Escape){openPicker.Focus();CloseMenu();e.Handled=true;}
            else if(e.Key==Key.Tab)CloseMenu();
        };
        IsHitTestVisibleChanged+=(_,_)=>{if(!IsHitTestVisible)CloseMenu();else PrepareRounds();};
        Loaded+=(_,_)=>PrepareRounds();
        SizeChanged+=(_,_)=>CloseMenu();
    }

    static Grid StepHeader()
    {
        var labels=Columns(new Border(),["步骤","模型 / 档位","输入","思考","正文","缓存","首字","速度","费用"],out var text,true);
        text[6].ToolTip=FirstGuide;
        text[7].ToolTip=SpeedGuide;
        text[7].Inlines.Add(new System.Windows.Documents.Run(" t/s"){FontFamily=StatusStrip.Face,FontSize=11.5,Foreground=B(Muted)});
        labels.Height=29;
        labels.ToolTip="点击单步展开或收起精确读数。主、子代理分别编号。输入含缓存。\n"+SplitTip+
            "\n"+SpeedGuide+" 费用按单次 API 用量估算。";
        return labels;
    }

    static Grid Columns(Border dot,string[] text,out TextBlock[] blocks,bool headings=false)
    {
        var cells=text.Select((label,i)=>{
            var value=T(label,headings?LabelSize:i==0?13:CellSize,headings||i==0?Muted:i==3?Purple:Ink);
            if(headings)value.FontWeight=FontWeights.Normal;
            if(i>=2)value.TextAlignment=TextAlignment.Right;
            if(!headings && i is 5 or 7 or 8)value.FontWeight=FontWeights.SemiBold;
            return value;
        }).ToArray();
        blocks=cells;
        cells[1].Margin=new(0,0,5,0);
        Viewbox Number(int i)=>new(){Child=cells[i],StretchDirection=StretchDirection.DownOnly,
            HorizontalAlignment=HorizontalAlignment.Right,Margin=new(7,0,0,0)};
        // 数字列与模型列按比例一起缩放，保留列间空白。步骤列容纳代理编号与四位步号。
        var grid=Cells((7,dot),(69,cells[0]),(-145,cells[1]),(-52,Number(7)),(-55,Number(6)),
            (-62,Number(2)),(-45,Number(3)),(-46,Number(4)),(-61,Number(5)),(-65,Number(8)));
        if(headings){
            foreach(int i in new[]{5,8}){
                var divider=new Border{Width=1,Height=12,Background=B(Line),VerticalAlignment=VerticalAlignment.Center,
                    HorizontalAlignment=HorizontalAlignment.Left,Margin=new(6,0,0,0)};
                Grid.SetColumn(divider,i);grid.Children.Add(divider);
            }
        }
        grid.Margin=new(4,0,9,0);
        return grid;
    }

    static void SetTimedColumns(Grid grid,bool visible)
    {
        var widths=grid.ColumnDefinitions;
        if ((widths[3].Width.Value>0)==visible)return;
        widths[3].Width=visible?new(52,GridUnitType.Star):new(0);
        widths[4].Width=visible?new(55,GridUnitType.Star):new(0);
        foreach(UIElement item in grid.Children)
            if(Grid.GetColumn(item) is 3 or 4)item.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
    }

    // 整行标记、单元格及筛选共同使用未舍入的读数。橙色费用只提示，不单独触发异常。
    internal enum Shade { Muted, Normal, Green, Blue, Warning, Danger }
    internal static Shade CacheShade(double hit)=>hit switch{
        >=85=>Shade.Green, >=60=>Shade.Blue, >=30=>Shade.Warning, >=0=>Shade.Danger, _=>Shade.Muted
    };
    internal static Shade CostShade(UsageCost cost)=>cost.Priced==0?Shade.Muted:cost.Usd switch{
        >=.30m=>Shade.Danger, >=.15m=>Shade.Warning, _=>Shade.Normal
    };
    static Brush Paint(Shade value)=>B(ShadeColor(value));
    static string ShadeColor(Shade value)=>value switch{
        Shade.Green=>Dark?"#55DA93":"#12804F",
        Shade.Blue=>Dark?"#5ACBFD":"#0070B0",
        Shade.Warning=>Dark?"#FFB64F":"#B45D00",
        Shade.Danger=>Dark?"#FF8589":"#D42E41",
        Shade.Muted=>Muted, _=>Ink
    };
    static bool Flag(Shade cache,Shade fee,StepTiming? timing)=>
        cache is Shade.Danger or Shade.Warning || fee==Shade.Danger || timing?.First>8000;

    // 长模型名只在名称末尾省略，右边的思考等级始终单独留位。
    sealed class ProfileLabel:Border
    {
        readonly TextBlock model=T("",CellSize,Ink),level=T("",LabelSize,Muted);
        public ProfileLabel(double limit)
        {
            MaxWidth=limit;
            level.FontWeight=FontWeights.Normal;
            level.MaxWidth=78;
            var badge=Box(level,Dark?"#12FFFFFF":"#0F394D74",0,4);
            badge.Padding=new(4,0,4,1);badge.VerticalAlignment=VerticalAlignment.Center;
            badge.Margin=new(5,0,0,0);
            Child=Pair(model,badge);
        }
        public void Set(ModelProfile profile)
        {
            model.Text=ModelName(profile.Model);
            level.Text=Level(profile.Effort);
        }
    }

    sealed class LineItem:Border
    {
        readonly TextDecorationCollection lowHitLine=LowHitLine();
        static TextDecorationCollection LowHitLine()
        {
            var pen=new Pen(Paint(Shade.Danger),1){DashStyle=DashStyles.Dot,DashCap=PenLineCap.Round};
            var lines=new TextDecorationCollection{new TextDecoration(TextDecorationLocation.Underline,pen,1,
                TextDecorationUnit.Pixel,TextDecorationUnit.Pixel)};
            lines.Freeze();
            return lines;
        }
        readonly Border dot=new(){Width=4,Height=4,CornerRadius=new(2),Background=B(Amber),
            HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center};
        readonly TextBlock time,input,thought,body,cache,first,speed,fee;
        readonly ProfileLabel model=new(158);
        public Call Call=null!;
        public UsageCost Cost {get;private set;}
        public Brush FeeColor=>fee.Foreground;
        public object FeeTip=>fee.ToolTip;
        public Turn? Turn;
        readonly Border source=new();
        readonly Viewbox stepNumber=new(){StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Left};
        public CallStep Step {get;private set;}=null!;
        readonly string rest;
        public LineItem(int index,Action<int> inspect,Action<LineItem> open)
        {
            var line=Columns(dot,["","","","","","","","",""],out var cells);
            (time,input,thought,body,cache,first,speed,fee)=
                (cells[0],cells[2],cells[3],cells[4],cells[5],cells[6],cells[7],cells[8]);
            line.Children.Remove(cells[1]);
            model.Margin=new(0,0,3,0);
            var identity=Fit(model,true);
            Grid.SetColumn(identity,2);
            line.Children.Add(identity);
            rest=RowFill(index);
            Height=StepHeight;CornerRadius=new(6);Background=B(rest);Child=line;
            Focusable=true;
            var slot=Cells((0,source),(5,Gap(1)),(-1,stepNumber));
            slot.Margin=new(0,0,5,0);
            source.CornerRadius=new(5);
            source.VerticalAlignment=VerticalAlignment.Center;
            source.HorizontalAlignment=HorizontalAlignment.Left;
            source.Padding=new(4,1,4,1);
            time.HorizontalAlignment=HorizontalAlignment.Right;
            line.Children.Remove(time);
            stepNumber.Child=time;
            Grid.SetColumn(slot,1);
            line.Children.Add(slot);
            Cursor=Cursors.Hand;
            MouseEnter+=(_,_)=>inspect(index);
            GotKeyboardFocus+=(_,_)=>inspect(index);
            MouseLeftButtonUp+=(_,e)=>{e.Handled=true;open(this);};
            KeyDown+=(_,e)=>{if(e.Key is Key.Space or Key.Enter){e.Handled=true;open(this);}};
        }
        public void Set(CallStep step,bool timed)
        {
            SetTimedColumns((Grid)Child,timed);
            model.MaxWidth=timed?158:205;
            var c=step.Call;
            var t=step.Turn;
            if(Step!=step){
                Step=step;
                Call=c;Turn=t;
                time.Text=$"#{step.Number}";
                var agent=T(step.Tag,11.5,step.Agent==0?Accent:Dark?"#FFB089":"#B95021",true);
                source.Child=new Viewbox{Child=agent,StretchDirection=StretchDirection.DownOnly,MaxWidth=23};
                source.Background=B(step.Agent==0?(Dark?"#293E56":"#E6EFFB"):(Dark?"#4C322D":"#FCEAE2"));
                source.ToolTip=step.Source.Name;
                time.ToolTip=$"{step.Tag} · 第 {step.Round} 轮 · {c.At:MM/dd HH:mm:ss}  点击查看详情";
                System.Windows.Automation.AutomationProperties.SetName(this,$"{step.Tag} 第 {step.Number} 步");
                var profile=c.Profile;
                model.Set(profile);
                model.ToolTip=ProfileName(profile)+(c.Effort=="persistent"?" · Persistent":"")
                    +(c.ContextModel!=""?" · 模型取自轮次记录":"");
                input.Text=K(c.U.Input);
                thought.Text=c.U.Reasoning is long r?K(r):"—";
                body.Text=c.U.Body is long b?K(b):"—";
                thought.ToolTip=body.ToolTip=SplitTip;
                Cost=UsageCost.ForCall(c);
                var money=CostShade(Cost);
                var hit=CacheShade(c.U.Hit);
                fee.Text=Cost.CallDollars;
                fee.Foreground=Paint(money);
                fee.ToolTip=Cost.Priced==0?Cost.CallTip:Cost.CallTip+"\n"+CostGuide;
                cache.Text=P(c.U.Hit);
                cache.Foreground=Paint(hit);
                cache.TextDecorations=hit==Shade.Danger?lowHitLine:null;
                cache.ToolTip=hit==Shade.Muted?"缺少有效的缓存或输入数据":
                    $"命中 {c.U.Cached:N0} / {c.U.Input:N0} Token   ·   {c.U.Hit:0.###}%\n"+CacheGuide;
                long? wait=step.Timing?.First;
                bool flagged=Flag(hit,money,step.Timing);
                dot.Opacity=flagged?(hit==Shade.Danger || money==Shade.Danger?1:.50):0;
                dot.Background=Paint(hit==Shade.Danger || money==Shade.Danger?Shade.Danger:Shade.Warning);
                dot.ToolTip=flagged?string.Join(" · ",new[]{
                    hit is Shade.Danger or Shade.Warning?"缓存命中率低":null,
                    money==Shade.Danger?"单次费用高":null,wait>8000?"本步首字超过 8 秒":null
                }.Where(reason=>reason!=null)):null;
                first.Text=Seconds(wait);
                first.Foreground=wait switch{null=>B(Slate),>=30000=>Paint(Shade.Danger),>8000=>Paint(Shade.Warning),_=>B(Ink)};
                speed.Text=step.Speed is double value && value>=1000?K(value):Rate(step.Speed);
                speed.Foreground=SpeedInk(step.Speed);
                var tip=TimingTip(step);
                speed.ToolTip=tip+"\n"+SpeedGuide;
                first.ToolTip=tip+"\n"+FirstGuide;
            }
        }
        bool highlighted;
        public void Highlight(bool active)
        {
            if(active==highlighted)return;
            highlighted=active;
            time.Foreground=B(active?Accent:Muted);
            string fill=active?SelectedFill:rest;
            if(IsLoaded)Motion.Soft(this,fill);else Background=B(fill);
        }
    }

    internal void Inspect(int i)
    {
        if(i<0 || i>=VisibleCount)return;
        if(mode!=ViewMode.Steps || pinned!=null)return;
        var item=(LineItem)rows.Children[i];
        bool moved=i!=selected;
        if(selected>=0 && selected<VisibleCount && moved)((LineItem)rows.Children[selected]).Highlight(false);
        selected=i;
        item.Highlight(true);
    }

    LineItem? activeDetail;
    void CloseDetail()
    {
        activeDetail?.Highlight(false);
        activeDetail=null;
        pinned=null;
        inspector.Visibility=Visibility.Collapsed;
    }
    void Detail(LineItem item)
    {
        bool close=pinned==item.Step.Key;
        CloseDetail();
        if(close)return;
        if(mode==ViewMode.Steps && selected>=0)((LineItem)rows.Children[selected]).Highlight(false);
        pinned=item.Step.Key;
        ShowDetail(item);
        if(Motion.On && IsLoaded)Motion.Reveal(inspector);
        if(IsLoaded)Dispatcher.InvokeAsync(()=>{if(activeDetail==item && item.IsVisible)item.BringIntoView();},
            System.Windows.Threading.DispatcherPriority.Loaded);
    }
    void ShowDetail(LineItem item)
    {
        activeDetail=item;
        item.Highlight(true);
        inspector.Visibility=Visibility.Visible;
        var c=item.Call;
        title.Text=$"{item.Step.Tag} #{item.Step.Number}  ·  {c.At:HH:mm:ss}  ·  {ProfileName(c.Profile)}";
        title.ToolTip=$"{c.At:yyyy/MM/dd HH:mm:ss}  ·  {ProfileName(c.Profile)}\n{item.Step.Source.Name}"+
            $"\n整轮耗时 {Sec(item.Turn?.Duration)}  ·  工具 {Sec(item.Turn?.Tools)}";
        var step=item.Step;
        var time=step.Timing;
        duration.Text=time.HasValue?"本步耗时  "+Seconds(time.Value.Duration):"";
        duration.ToolTip=timeline.ToolTip=timingNote.ToolTip=TimingTip(step);
        bool measured=time?.First!=null;
        timeline.Visibility=measured?Visibility.Visible:Visibility.Collapsed;
        timingNote.Visibility=measured?Visibility.Collapsed:Visibility.Visible;
        timingNote.Text=time.HasValue?"这一步未记录有效首字时间":NoTiming;
        if(time is {First:long first} data){
            delay.Text=Seconds(first);
            outputTime.Text=Seconds(data.OutputTime);
            rate.Text=step.Speed is double speed?Rate(speed)+" tok/s":"—";
            rate.Foreground=SpeedInk(step.Speed);
            phases.ColumnDefinitions[0].Width=new(first,GridUnitType.Star);
            phases.ColumnDefinitions[1].Width=new(data.Duration-first,GridUnitType.Star);
        }
        totals[0].Text=$"{c.U.Input:N0}";totals[1].Text=c.U.Hit>=0?$"{c.U.Cached:N0}":"—";
        totals[2].Text=$"{c.U.Output:N0}";
        totals[3].Text=c.U.Reasoning?.ToString("N0")??"—";
        totals[4].Text=c.U.Body?.ToString("N0")??"—";
        totals[5].Text=item.Cost.Priced>0?item.Cost.Yuan:"未定价";
        totals[5].Foreground=item.FeeColor;
        totals[5].ToolTip=item.FeeTip;
    }

    void Choose(bool filter,int number,double from=double.NaN,bool jump=false)
    {
        CloseMenu();
        if(jump)anchor=null;
        int actual=Update(snapshot,filter,number,jump,from,frame);
        changed(filtered,actual);
        if(Motion.On && IsLoaded)Motion.Reveal(list);
    }

    public int Update(Snapshot s,bool filter,int requested,bool entering=false,double from=double.NaN,Frame? frame=null)
    {
        if(entering)CloseMenu();
        bool rebuild=filterSlot.Child==null || filtered!=filter;
        bool reset=rebuild || entering || page!=requested;
        if(index==null || !ReferenceEquals(snapshot,s) || !ReferenceEquals(frame,this.frame))index=new(s,frame);
        snapshot=s;
        this.frame=frame;
        if(rebuild){
            filtered=filter;
            filterSlot.Child=Segments(["全部","仅异常"],filter?1:0,(i,x)=>Choose(i==1,0,x),from,56,LabelSize,26);
            filterSlot.ToolTip=Threshold;
        }
        if(reset){
            CloseDetail();
            expanded=null;
            openRound=null;
            ExpandedSteps=0;
            (Viewer as WheelScroll)?.Stop();
            Viewer.ScrollToTop();
        }
        var oldMatches=matches;
        matches=FilterCalls();
        bool timed=index.Steps.Any(x=>x.Timing?.First!=null);
        bool changedColumns=timed!=TimedColumns;
        TimedColumns=timed;
        if(changedColumns)SetTimedColumns(stepHeader,timed);
        if(!reset && !changedColumns && mode!=ViewMode.Steps && matches.SequenceEqual(oldMatches))return page;
        bool steps=mode==ViewMode.Steps, summary=mode==ViewMode.Summary;
        rows.Visibility=steps?Visibility.Visible:Visibility.Collapsed;
        rounds.Visibility=mode==ViewMode.Turns?Visibility.Visible:Visibility.Collapsed;
        summaryRows.Visibility=summary?Visibility.Visible:Visibility.Collapsed;
        headings.Child=summary?null:steps?stepHeader:turnHeader;
        headings.Visibility=summary?Visibility.Collapsed:Visibility.Visible;
        pager.Visibility=summary?Visibility.Collapsed:Visibility.Visible;
        var groups=mode==ViewMode.Turns?matches.GroupBy(x=>x.RoundKey).ToArray():null;
        int length=groups?.Length??matches.Length;
        // 读旧记录时锁定起点，新步骤不推走正在查看的记录。汇总始终使用全部匹配数据。
        bool hold=!summary && !entering && !rebuild && (Pending>0 || page>0 || Viewer.VerticalOffset>0 ||
            Viewer.IsMouseOver || Viewer.IsKeyboardFocusWithin || pinned!=null || expanded!=null);
        Pending=hold && anchor!=null?Math.Max(0,groups!=null?Array.FindIndex(groups,x=>x.Key==anchor):
            Array.FindIndex(matches,x=>x.Key==anchor)):0;
        int total=length-Pending;
        anchor=total==0 || summary?null:groups!=null?groups[Pending].Key:matches[Pending].Key;
        pages=summary?1:Math.Max(1,(total+Count-1)/Count);
        page=Math.Clamp(requested,0,pages-1);
        int start=Pending+page*Count;
        int shown=summary?total:Math.Min(Count,total-page*Count);
        SummaryTotals=null;
        if(steps){ShowSteps(start,shown,reset);PrepareRounds();}
        else{
            selected=-1;
            VisibleCount=shown;
            if(summary)ShowSummary();
            else ShowTurns(groups![start..(start+shown)]);
        }
        number.Text=$"{page+1} / {pages}";
        number.FontSize=pages>=100?11:13;
        count.Text=groups!=null?$"{length:N0} 轮 · {matches.Length:N0} 步":$"共 {length:N0} 步";
        // 与总汇总保持同一筛选范围，翻页时不显示容易误认成总额的单页小计。
        var cost=SummaryTotals?.Cost??UsageCost.Sum(matches.Select(x=>x.Call));
        estimate.Text=summary || cost.Priced==0?"":$"   ·   预估 {cost.CallDollars}{(cost.Partial?"*":"")}";
        footerTotals.ToolTip=$"匹配 {matches.Length:N0} 步，共 {index.Steps.Length:N0} 步，包含 {index.Labels.Count:N0} 个来源"+
            $"\n其中 {matches.Count(x=>x.Timing?.First!=null):N0} 步有首字时间，{matches.Count(x=>x.Speed!=null):N0} 步可测速。"+
            (timed?"":"\n没有匹配的 codex-lb 首字计时，已收起速度与首字列。")+
            (cost.Missing>0?$"\n{cost.Missing:N0} 步未定价，费用仅计已定价步骤。":"\n费用合计包括所有匹配页面。");
        footerTotals.Visibility=Pending==0?Visibility.Visible:Visibility.Collapsed;
        latest.Visibility=Pending==0?Visibility.Collapsed:Visibility.Visible;
        if(Pending>0)((TextBlock)latest.Child).Text=$"↑ {Pending:N0} 条新记录";
        previous.IsEnabled=page>0;next.IsEnabled=page+1<pages;
        previous.Opacity=previous.IsEnabled?1:.34;next.Opacity=next.IsEnabled?1:.34;
        message.Visibility=shown==0?Visibility.Visible:Visibility.Collapsed;
        bool constrained=filter || keys.Any(k=>k!=null);
        message.Children[3].Visibility=constrained?Visibility.Visible:Visibility.Collapsed;
        empty.Text=index.Steps.Length==0?"暂无调用记录":"没有符合条件的调用";
        hint.Text=index.Steps.Length==0?AwaitingCall:
            filter?Threshold:"请调整来源、模型或思考等级，或清除筛选查看全部调用。";
        return page;
    }

    void ShowSteps(int start,int shown,bool reset)
    {
        if(selected>=shown || reset)selected=-1;
        VisibleCount=shown;
        for(int i=shown;i<rows.Children.Count;i++)rows.Children[i].Visibility=Visibility.Collapsed;
        LineItem? detail=null;
        for(int i=0;i<shown;i++){
            var step=matches[start+i];
            if(i>=rows.Children.Count)rows.Children.Add(new LineItem(i,Inspect,Detail));
            var row=(LineItem)rows.Children[i];
            row.Visibility=Visibility.Visible;
            row.Set(step,TimedColumns);
            if(pinned==step.Key)detail=row;
            row.Highlight(pinned==step.Key || pinned==null && i==selected);
        }
        if(detail!=null)ShowDetail(detail);
        else if(pinned!=null)CloseDetail();
        FitRows();
        if(shown>0 && selected<0)Inspect(0);
    }
}
