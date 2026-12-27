using System.Windows.Automation.Peers;
using static CodexPulse.UI;
namespace CodexPulse;

// 调用按记录倒序显示。每一步独立计时，缓存、推理分别包含在输入、输出中。
sealed partial class CallTable : ListPage
{
    const int Count=30;
    const double CellSize=13.5, LabelSize=12.5, StepHeight=28, TurnHeight=30;
    static string RowFill(int index)=>index%2==0?Surface:Dark?"#2A2D33":"#F8F8F9";
    static TextBlock ColumnTitle(string label)=>T(label,LabelSize,Ink,true);
    const string Threshold="命中率低于 60%、单次费用达到 $0.30 或单步首字超过 8 秒";
    const string SpeedGuide="单步速度 = 正文 Token ÷ 首字后的输出秒数，单位为 tok/s。正文包括工具参数。";
    const string FirstGuide="首字从本机 codex-lb 收到请求算到首个有效输出，可能是正文、推理或工具调用。";
    const string NoTiming="没有匹配到这一步的本地计时，速度与首字需要 codex-lb 记录";
    static string Seconds(long? ms)=>ms switch{
        null or <0=>"—", <100=>$"{ms}ms", >8000 and <8005=>$"{ms/1000d:0.000}s",
        <100000=>$"{ms/1000d:0.00}s", _=>$"{ms/60000}m{ms/1000%60:00}s"
    };
    static Brush SpeedInk(double? speed)=>speed switch{
        null=>B(Muted),>=35=>B(Ink),>=20=>Paint(Shade.Warning),_=>Paint(Shade.Danger)};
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
    readonly TextBlock detailLevel=T("",13,Accent,true),detailTotal=T("",12.5,Muted);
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
    readonly Grid stepHeader,turnHeader;
    readonly ColumnMap stepColumns,turnColumns,summaryColumns;
    // 整个任务都没有逐步计时时，收起两列。翻页或筛选不会让表头来回跳动。
    internal bool TimedColumns {get;private set;}=true;
    readonly StackPanel rounds=new(), summaryRows=new();
    Frame? frame;
    CallIndex index=null!;
    CallKey? anchor, pinned;
    CallStep[] matches=[];
    (string? source,string? model,string? effort) facets;
    CallTotals? matchedTotals;
    IGrouping<CallKey,CallStep>[]? matchedRounds;
    IGrouping<CallKey,CallStep>[]? groups;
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
        },from,67,LabelSize,26);
    }

    public CallTable(ScrollViewer viewer,Action<bool,int> change,PanelLayout? layout=null):base(viewer,StepHeight)
    {
        var config=layout??new PanelLayout();
        // 这里按数据字段顺序声明宽度。表头、正文与合计都复用同一份展示顺序。
        stepColumns=new(config.Visible("steps"),("input",62),("thought",45),("body",46),("cache",61),
            ("ttft",55),("speed",52),("cost",65));
        // 轮次耗时经常达到四位秒数，给步数和耗时之间留出清晰的列缝。
        turnColumns=new(config.Visible("rounds"),("count",36),("duration",70),("input",60),
            ("thought",46),("body",46),("cache",57),("cost",63));
        summaryColumns=new(config.Visible("summary"),("count",48),("input",72),("thought",60),
            ("body",60),("cost",80),("share",65));
        turnHeader=TurnColumns(turnColumns);
        Viewer.Content=null;
        Viewer.Content=new Grid{Children={rows,rounds,summaryRows}};
        changed=change;
        Border Arrow(bool back){
            string name=back?"上一页":"下一页";
            var b=Btn(name,()=>MovePage(back?-1:1),false,null,Hover,Line);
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
        controls.Margin=new(4,1,4,5);
        pager=Row(previous,number,next);
        footerTotals=new Viewbox{Child=Row(count,estimate),StretchDirection=StretchDirection.DownOnly,
            HorizontalAlignment=HorizontalAlignment.Center,Margin=new(8,0,8,0)};
        latest.HorizontalAlignment=HorizontalAlignment.Center;
        var foot=Cells((132,filterSlot),(-1,new Grid{Children={footerTotals,latest}}),(132,pager));
        filterSlot.HorizontalAlignment=HorizontalAlignment.Left;
        pager.HorizontalAlignment=HorizontalAlignment.Right;
        foot.Margin=new(4,6,4,0);
        var bottom=Stack(new Border{Height=1,Background=B(Line)},foot);
        bottom.Margin=new(0,4,0,0);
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
        var identity=Pair(title,detailLevel);
        identity.HorizontalAlignment=HorizontalAlignment.Left;
        identity.Margin=new(0,0,10,0);
        var close=Btn("收起详情",CloseDetail);
        close.Width=close.Height=26;
        close.Padding=new(0);
        close.Child=new System.Windows.Shapes.Path{
            Data=Geometry.Parse("M2 2 L10 10 M10 2 L2 10"),Width=12,Height=12,Stroke=B(Muted),StrokeThickness=1.5,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        close.ToolTip="收起详情";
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
        var detail=Stack(Pair(identity,Row(detailTotal,duration,Gap(8),close)),Gap(1),times,Gap(5),fields);
        inspector=Sheet(detail,0);
        inspector.Padding=new(15,6,14,8);
        inspector.Margin=new(0,CardGap,0,0);
        SetDock(inspector,Dock.Bottom);
        Children.Add(inspector);
        inspector.Visibility=Visibility.Collapsed;

        Viewer.ScrollChanged+=(_,a)=>{
            if(mode==ViewMode.Turns){
                if(a.ViewportHeightChange!=0)AlignTurns();
                UpdateTurnViewport();
                return;
            }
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
        table.Padding=new(10,9,10,8);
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
        IsVisibleChanged+=(_,_)=>{if(IsVisible)PrepareRounds();};
        Loaded+=(_,_)=>PrepareRounds();
        SizeChanged+=(_,_)=>CloseMenu();
    }

    Grid StepHeader()
    {
        var text=new[]{"步骤","模型 / 档位","输入","思考","正文","缓存","首字","速度","费用"}
            .Select(ColumnTitle).ToArray();
        text[1].Margin=new(0,0,5,0);
        var labels=Columns(stepColumns,new Border(),text[0],text[1],text.Skip(2).Select(t=>new Viewbox{Child=t,
            StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Right,
            Margin=new(7,0,0,0)}).ToArray());
        text[6].ToolTip=FirstGuide;
        text[7].ToolTip=SpeedGuide;
        text[7].Inlines.Add(new System.Windows.Documents.Run(" t/s"){FontFamily=ReadingFace,FontSize=11,FontWeight=FontWeights.Normal,Foreground=B(Muted)});
        labels.Height=29;
        labels.ToolTip="点击单步展开或收起精确读数。主、子代理分别编号。输入含缓存。\n"+SplitTip+
            "\n"+SpeedGuide+" 费用按单次 API 用量估算。";
        return labels;
    }

    // 数字固定单行，文本变化只重绘单元格，不让整张表重排。
    internal sealed class NumberCell:FrameworkElement
    {
        static readonly Typeface normal=new(ReadingFace,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal);
        static readonly Typeface bold=new(ReadingFace,FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
        readonly Typeface face;
        string text="";
        Brush ink;
        public string Text {
            get=>text;
            set{if(text==value)return;text=value;System.Windows.Automation.AutomationProperties.SetName(this,value);InvalidateVisual();}
        }
        public Brush Foreground {
            get=>ink;
            set{if(ink==value)return;ink=value;InvalidateVisual();}
        }
        public bool Underline {
            get;
            set{if(field==value)return;field=value;InvalidateVisual();}
        }
        sealed class Peer(NumberCell cell):FrameworkElementAutomationPeer(cell)
        {
            protected override AutomationControlType GetAutomationControlTypeCore()=>AutomationControlType.Text;
            protected override string GetClassNameCore()=>"TextBlock";
        }
        protected override AutomationPeer OnCreateAutomationPeer()=>new Peer(this);
        public NumberCell(string color,bool strong=false)
        {
            ink=B(color);
            face=strong?bold:normal;
            TextOptions.SetTextRenderingMode(this,TextRenderingMode.Grayscale);
        }
        // 只缓存界面线程上的短读数。字重、颜色、DPI 和低命中标记不能混用。
        readonly record struct Key(string Text,Typeface Face,Brush Ink,double Dpi,bool Underline);
        static readonly Dictionary<Key,(DrawingGroup Drawing,double Width,double Height)> labels=[];
        static readonly Queue<Key> order=[];
        protected override void OnRender(DrawingContext dc)
        {
            if(text.Length==0 || ActualWidth<=0 || ActualHeight<=0)return;
            var dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var key=new Key(text,face,ink,dpi,Underline);
            if(!labels.TryGetValue(key,out var entry)){
                var run=new FormattedText(text,System.Globalization.CultureInfo.CurrentCulture,FlowDirection.LeftToRight,face,CellSize,ink,dpi);
                var group=new DrawingGroup();
                using(var g=group.Open()){
                    g.DrawText(run,new Point());
                    if(Underline)g.DrawLine(new Pen(ink,1){DashStyle=DashStyles.Dot},new(0,run.Baseline+1),new(run.Width,run.Baseline+1));
                }
                group.Freeze();
                if(labels.Count>=2048)labels.Remove(order.Dequeue());
                order.Enqueue(key);
                labels[key]=entry=(group,run.Width,run.Height);
            }
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
            double scale=Math.Min(1,Math.Min(ActualWidth/entry.Width,ActualHeight/entry.Height));
            double x=ActualWidth-scale*entry.Width,y=(ActualHeight-scale*entry.Height)/2;
            dc.PushTransform(new MatrixTransform(scale,0,0,scale,x,y));
            dc.DrawDrawing(entry.Drawing);
            dc.Pop();
        }
    }

    // 每个视图只解析一次布局。隐去的列不挂进视觉树，未到达的计时列保留位置以便原位恢复。
    sealed class ColumnMap
    {
        readonly record struct Slot(int Index,GridLength Width,bool Timed);
        readonly Slot[] slots;

        public ColumnMap(string[] visible,params (string Key,double Width)[] fields)
        {
            var byKey=fields.Select((f,i)=>(f.Key,Slot:new Slot(i,new(f.Width,GridUnitType.Star),f.Key is "speed" or "ttft")))
                .ToDictionary(pair=>pair.Key,pair=>pair.Slot);
            slots=visible.Select(key=>byKey[key]).ToArray();
        }
        public Grid Attach(Grid row,params FrameworkElement[] values)
        {
            foreach(var slot in slots){
                var cell=values[slot.Index];
                Grid.SetColumn(cell,row.ColumnDefinitions.Count);
                row.ColumnDefinitions.Add(new(){Width=slot.Width});
                row.Children.Add(cell);
            }
            return row;
        }
        public void SetTiming(Grid row,bool visible)
        {
            int offset=row.ColumnDefinitions.Count-slots.Length;
            for(int i=0;i<slots.Length;i++){
                if(!slots[i].Timed)continue;
                var column=row.ColumnDefinitions[offset+i];
                if(column.Width.IsStar==visible)continue;
                column.Width=visible?slots[i].Width:new(0);
                row.Children[offset+i].Visibility=visible?Visibility.Visible:Visibility.Collapsed;
            }
        }
    }

    static Grid Columns(ColumnMap columns,Border dot,UIElement number,UIElement model,FrameworkElement[] values)
    {
        var grid=columns.Attach(Cells((7,dot),(69,number),(-145,model)),values);
        grid.Margin=new(4,0,9,0);
        return grid;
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
        Shade.Green=>Teal,
        Shade.Blue=>Dark?"#63C7F6":"#006FAB",
        Shade.Warning=>Amber,
        Shade.Danger=>Red,
        Shade.Muted=>Muted, _=>Ink
    };
    static bool Flag(Shade cache,Shade fee,StepTiming? timing)=>
        cache is Shade.Danger or Shade.Warning || fee==Shade.Danger || timing?.First>8000;

    // 步骤与轮次使用相同的来源标识。即使色相重复，也能按编号辨认代理。
    sealed class SourceBadge:Border
    {
        readonly TextBlock label=T("主",11.5,Accent,true);
        public SourceBadge()
        {
            CornerRadius=new(7);
            VerticalAlignment=VerticalAlignment.Center;
            HorizontalAlignment=HorizontalAlignment.Left;
            Padding=new(5,1,5,1);
            Child=new Viewbox{Child=label,StretchDirection=StretchDirection.DownOnly,MaxWidth=23};
        }
        public void Set(CallStep step)
        {
            var (ink,fill)=step.Agent==0?(Accent,Dark?"#314C6C":"#DCEBFF"):(step.Agent%3) switch{
                1=>(Teal,Dark?"#1D4039":"#DDF5ED"),
                2=>(Dark?"#FFB28A":"#A64A1A",Dark?"#4C322D":"#FDEBE1"),
                _=>(Purple,Dark?"#393150":"#F0EAFF")
            };
            label.Text=step.Tag;
            label.Foreground=B(ink);
            Background=B(fill);
            ToolTip=step.Source.Name;
        }
    }

    // 长模型名只在名称末尾省略，右边的思考等级始终单独留位。
    sealed class ProfileLabel:Border
    {
        readonly TextBlock model=T("",CellSize,Ink),level=T("",LabelSize,Muted);
        public ProfileLabel(double limit)
        {
            MaxWidth=limit;
            level.FontWeight=FontWeights.Normal;
            level.MaxWidth=78;
            var badge=Box(level,Dark?"#10FFFFFF":"#0A30303C",0,4);
            badge.Padding=new(4,.5,4,.5);badge.VerticalAlignment=VerticalAlignment.Center;
            badge.Margin=new(4,0,0,0);
            Child=Pair(model,badge);
        }
        public void Set(ModelProfile profile)
        {
            model.Text=ModelName(profile.Model);
            level.Text=Level(profile.Effort);
        }
    }

    protected override void SetRowVisible(Border row,bool visible)=>((LineItem)row).ShowContent(visible);

    // 外层始终保留步号、焦点和命中区域。进入视口附近时才创建、填充单元格。
    sealed class LineItem:Border
    {
        readonly ColumnMap columns;
        public CallStep Step {get;private set;}=null!;
        public Call Call=>Step.Call;
        bool timed,highlighted;
        string rest;
        LineContent? content;
        public LineItem(ColumnMap columns,int index,Action<int> inspect,Action<LineItem> open)
        {
            this.columns=columns;
            rest=RowFill(index);
            Height=StepHeight;CornerRadius=new(4);Background=B(rest);
            Focusable=true;
            Cursor=Cursors.Hand;
            MouseEnter+=(_,_)=>inspect(index);
            GotKeyboardFocus+=(_,_)=>{ShowContent(true);inspect(index);};
            MouseLeftButtonUp+=(_,e)=>{e.Handled=true;open(this);};
            KeyDown+=(_,e)=>{if(e.Key is Key.Space or Key.Enter){e.Handled=true;open(this);}};
        }
        public void Set(CallStep step,bool showTiming)
        {
            if(timed==showTiming && Step==step)return;
            timed=showTiming;
            if(Step?.Key!=step.Key || Step.Agent!=step.Agent)
                System.Windows.Automation.AutomationProperties.SetName(this,$"{step.Tag} 第 {step.Number} 步");
            Step=step;
            if(content?.Line.Visibility==Visibility.Visible)content.Set(step,timed);
        }
        public void ShowContent(bool visible)
        {
            if(!visible){
                if(content!=null)content.Line.Visibility=Visibility.Collapsed;
                return;
            }
            if(content==null){
                content=new LineContent(columns);
                Child=content.Line;
                content.Highlight(highlighted);
            }else if(content.Line.Visibility==Visibility.Visible)return;
            content.Line.Visibility=Visibility.Visible;
            content.Set(Step,timed);
        }
        public void Stripe(int index)
        {
            string fill=RowFill(index);
            if(rest==fill)return;
            rest=fill;
            if(!highlighted)Background=B(rest);
        }
        public void Highlight(bool active)
        {
            if(active==highlighted)return;
            highlighted=active;
            content?.Highlight(active);
            string fill=active?SelectedFill:rest;
            if(IsLoaded)Motion.Soft(this,fill);else Background=B(fill);
        }
    }

    sealed class LineContent
    {
        readonly ColumnMap columns;
        readonly Border dot=new(){Width=4,Height=4,CornerRadius=new(2),Background=B(Amber),
            HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center};
        readonly TextBlock time=T("",13,Ink);
        readonly NumberCell input,thought,body,cache,first,speed,fee;
        readonly ProfileLabel model=new(158);
        public readonly Grid Line;
        readonly SourceBadge source=new();
        readonly Viewbox stepNumber=new(){StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Left};
        CallStep? shown;
        bool timed;
        public LineContent(ColumnMap columns)
        {
            this.columns=columns;
            var values=Enumerable.Range(0,7).Select(i=>new NumberCell(Ink,i is 3 or 5 or 6){Margin=new(7,0,0,0)}).ToArray();
            (input,thought,body,cache,first,speed,fee)=
                (values[0],values[1],values[2],values[3],values[4],values[5],values[6]);
            model.Margin=new(0,0,3,0);
            var slot=Cells((0,source),(5,Gap(1)),(-1,stepNumber));
            slot.Margin=new(0,0,5,0);
            time.HorizontalAlignment=HorizontalAlignment.Right;
            stepNumber.Child=time;
            Line=Columns(columns,dot,slot,Fit(model,true),values);
            thought.ToolTip=body.ToolTip=SplitTip;
        }
        public void Highlight(bool active)=>time.Foreground=B(active?Accent:Ink);
        public void Set(CallStep step,bool showTiming)
        {
            if(shown==null || timed!=showTiming){
                timed=showTiming;
                columns.SetTiming(Line,timed);
                model.MaxWidth=timed?158:205;
            }
            var c=step.Call;
            if(shown!=step){
                shown=step;
                time.Text=$"#{step.Number}";
                source.Set(step);
                time.ToolTip=$"{step.Tag} · 第 {step.Round} 轮 · {c.At:MM/dd HH:mm:ss}  点击查看详情";
                var profile=c.Profile;
                model.Set(profile);
                model.ToolTip=ProfileName(profile)+(c.Effort=="persistent"?" · Persistent":"")
                    +(c.ContextModel!=""?" · 模型取自轮次记录":"");
                input.Text=Tokens(c.U.KnownInput);
                thought.Text=Tokens(c.U.Reasoning);
                body.Text=Tokens(c.U.Body);
                var cost=UsageCost.ForCall(c);
                var money=CostShade(cost);
                var hit=CacheShade(c.U.Hit);
                fee.Text=cost.CallDollars;
                fee.Foreground=Paint(money);
                fee.ToolTip=FeeTip(cost);
                cache.Text=P(c.U.Hit);
                cache.Foreground=Paint(hit);
                cache.Underline=hit==Shade.Danger;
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
                first.Foreground=wait switch{null=>B(Muted),>=30000=>Paint(Shade.Danger),>8000=>Paint(Shade.Warning),_=>B(Ink)};
                speed.Text=step.Speed is double value && value>=1000?K(value):Rate(step.Speed);
                speed.Foreground=SpeedInk(step.Speed);
                var tip=TimingTip(step);
                speed.ToolTip=tip+"\n"+SpeedGuide;
                first.ToolTip=tip+"\n"+FirstGuide;
            }
        }
    }
    static string FeeTip(UsageCost cost)=>cost.Priced==0?cost.CallTip:cost.CallTip+"\n"+CostGuide;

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
        title.Text=$"{item.Step.Tag} #{item.Step.Number}  ·  {c.At:HH:mm:ss}  ·  {ModelName(c.Profile.Model)}";
        detailLevel.Text=$" ({Level(c.Effort)})";
        detailTotal.Text=c.U.MissingTotals==0?$"总计 {c.U.Total:N0} Token":"总量未记录";
        title.ToolTip=detailLevel.ToolTip=$"{c.At:yyyy/MM/dd HH:mm:ss}  ·  {ProfileName(c.Profile)}\n{item.Step.Source.Name}"+
            $"\n整轮耗时 {Sec(item.Step.Turn?.Duration)}  ·  工具 {Sec(item.Step.Turn?.Tools)}";
        var step=item.Step;
        var time=step.Timing;
        duration.Text=time.HasValue?"本步耗时  "+Seconds(time.Value.Duration):"";
        duration.Margin=new(time.HasValue?14:0,0,0,0);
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
        totals[0].Text=Exact(c.U.KnownInput);
        totals[1].Text=Exact(c.U.CacheKnown?c.U.Cached:null);
        totals[2].Text=Exact(c.U.KnownOutput);
        totals[3].Text=Exact(c.U.Reasoning);
        totals[4].Text=Exact(c.U.Body);
        var cost=UsageCost.ForCall(c);
        totals[5].Text=cost.Priced>0?cost.Yuan:"未定价";
        totals[5].Foreground=Paint(CostShade(cost));
        totals[5].ToolTip=FeeTip(cost);
    }

    void Choose(bool filter,int number,double from=double.NaN,bool jump=false)
    {
        CloseMenu();
        if(jump)anchor=null;
        int actual=Update(snapshot,filter,number,jump,from,frame);
        changed(filtered,actual);
        if(IsLoaded)Motion.Reveal(list,replace:true);
    }

    void ResetPage()
    {
        CloseDetail();
        RecycleExpansion();
        expanded=null;
        openRound=null;
        ExpandedSteps=0;
        (Viewer as WheelScroll)?.Stop();
        Viewer.ScrollToTop();
    }

    internal void Reopen()
    {
        // 复用控件时仍按原来的入口打开第一页，清除上一次的临时筛选和展开状态。
        Array.Clear(keys);
        if(mode==ViewMode.Steps)return;
        mode=ViewMode.Steps;
        Modes();
    }

    // 同一批数据内翻页只换行，保留筛选、汇总和正在浏览的起点。
    void MovePage(int delta)
    {
        int target=page+delta;
        if(target<0 || target>=pages)return;
        CloseMenu();
        ResetPage();
        page=target;
        ShowPage(true);
        changed(filtered,page);
        if(IsLoaded)Motion.Reveal(list,horizontal:true,direction:delta,replace:true);
    }

    void ShowPage(bool reset)
    {
        int start=Pending+page*Count;
        int remaining=(groups?.Length??matches.Length)-start;
        int shown=mode==ViewMode.Summary?remaining:Math.Min(Count,remaining);
        if(mode==ViewMode.Steps)ShowSteps(start,shown,reset);
        else{
            selected=-1;
            VisibleCount=shown;
            if(mode==ViewMode.Summary)ShowSummary();
            else ShowTurns(groups![start..(start+shown)]);
        }
        number.Text=$"{page+1} / {pages}";
        number.FontSize=pages>=100?11:13;
        previous.IsEnabled=page>0;next.IsEnabled=page+1<pages;
        previous.Opacity=previous.IsEnabled?1:.34;next.Opacity=next.IsEnabled?1:.34;
        message.Visibility=shown==0?Visibility.Visible:Visibility.Collapsed;
    }

    public int Update(Snapshot s,bool filter,int requested,bool entering=false,double from=double.NaN,Frame? frame=null)
    {
        if(entering)CloseMenu();
        bool rebuild=filterSlot.Child==null || filtered!=filter;
        bool reset=rebuild || entering || page!=requested;
        snapshot=s;
        this.frame=frame;
        var prior=index;
        if(index==null || !index.Matches(s,frame))index=new(s,frame);
        bool newIndex=!ReferenceEquals(index,prior);
        var selection=(keys[0],keys[1],keys[2]);
        bool refilter=newIndex || rebuild || facets!=selection;
        if(!refilter && !reset)return page;
        if(rebuild){
            filtered=filter;
            filterSlot.Child=Segments(["全部","仅异常"],filter?1:0,(i,x)=>Choose(i==1,0,x),from,56,LabelSize,26);
            filterSlot.ToolTip=Threshold;
        }
        if(reset)ResetPage();
        // 按步、按轮和汇总共用同一批匹配记录。仅切换视图时不重新筛选和计价。
        bool unchanged=false;
        if(newIndex){
            TimedColumns=index.Steps.Any(x=>x.Timing?.First!=null);
            stepColumns.SetTiming(stepHeader,TimedColumns);
        }
        if(refilter){
            facets=selection;
            var next=FilterCalls();
            unchanged=!reset && mode==ViewMode.Summary && matches.SequenceEqual(next);
            if(!unchanged){
                matches=next;
                matchedTotals=null;
                matchedRounds=null;
            }
        }
        bool steps=mode==ViewMode.Steps, summary=mode==ViewMode.Summary;
        // 轮内展开和按步列表会同时缓存同一条记录，只有当前视图接受输入和自动化定位。
        static void Activate(StackPanel panel,bool active){
            panel.Visibility=active?Visibility.Visible:Visibility.Collapsed;
            panel.IsHitTestVisible=active;
        }
        Activate(rows,steps);
        Activate(rounds,mode==ViewMode.Turns);
        Activate(summaryRows,summary);
        headings.Child=summary?null:steps?stepHeader:turnHeader;
        headings.Visibility=summary?Visibility.Collapsed:Visibility.Visible;
        pager.Visibility=summary?Visibility.Collapsed:Visibility.Visible;
        groups=mode==ViewMode.Turns?MatchedRounds():null;
        int length=groups?.Length??matches.Length;
        // 读旧记录时锁定起点，新步骤不推走正在查看的记录。汇总始终使用全部匹配数据。
        bool hold=!summary && !entering && !rebuild && (Pending>0 || page>0 || Viewer.VerticalOffset>0 ||
            Viewer.IsMouseOver || Viewer.IsKeyboardFocusWithin || pinned!=null || expanded!=null);
        Pending=hold && anchor!=null?Math.Max(0,groups!=null?Array.FindIndex(groups,x=>x.Key==anchor):
            Array.FindIndex(matches,x=>x.Key==anchor)):0;
        // 另一页上的旧轮次收到新步骤时会排到最前面，不能把正在看的轮次藏进“新记录”。
        if(!reset && groups!=null && expanded!=null && ReadingExpanded()){
            int position=Array.FindIndex(groups,g=>g.Key==expanded);
            if(position>=0){
                Pending=Math.Min(Pending,position);
                requested=(position-Pending)/Count;
            }
        }
        int total=length-Pending;
        anchor=total==0 || summary?null:groups!=null?groups[Pending].Key:matches[Pending].Key;
        pages=summary?1:Math.Max(1,(total+Count-1)/Count);
        page=Math.Clamp(requested,0,pages-1);
        if(!unchanged){
            SummaryTotals=null;
            ShowPage(reset);
        }
        if(steps)PrepareRounds();
        count.Text=groups!=null?$"{length:N0} 轮 · {matches.Length:N0} 步":$"共 {length:N0} 步";
        // 与总汇总保持同一筛选范围，翻页时不显示容易误认成总额的单页小计。
        var cost=(matchedTotals??=new CallTotals(matches)).Cost;
        estimate.Text=summary || cost.Priced==0?"":$"   ·   预估 {cost.CallDollars}{(cost.Partial?"*":"")}";
        footerTotals.ToolTip=$"匹配 {matches.Length:N0} 步，共 {index.Steps.Length:N0} 步，包含 {index.Labels.Count:N0} 个来源"+
            $"\n其中 {matches.Count(x=>x.Timing?.First!=null):N0} 步有首字时间，{matches.Count(x=>x.Speed!=null):N0} 步可测速。"+
            (TimedColumns?"":"\n没有匹配的 codex-lb 首字计时，已收起速度与首字列。")+
            (cost.Missing>0?$"\n{cost.Missing:N0} 步未定价，费用仅计已定价步骤。":"\n费用合计包括所有匹配页面。");
        footerTotals.Visibility=Pending==0?Visibility.Visible:Visibility.Collapsed;
        latest.Visibility=Pending==0?Visibility.Collapsed:Visibility.Visible;
        if(Pending>0)((TextBlock)latest.Child).Text=$"↑ {Pending:N0} 条新记录";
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
            if(i>=rows.Children.Count)rows.Children.Add(new LineItem(stepColumns,i,Inspect,Detail));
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
