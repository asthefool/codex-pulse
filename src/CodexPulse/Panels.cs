using System.Windows.Threading;
using static CodexPulse.UI;
namespace CodexPulse;
class Panels(Preferences preferences, Action refresh, Action exit)
{
    public static readonly string[] Metrics = ["速度", "首字", "上下文", "5 小时", "周额度", "命中率", "会话", "模型"];
    public static readonly string[] Tabs = ["概览", "调用明细", "用量统计", "代理与会话", "设置"];
    public int Tab, Page, Days = 1;
    public string? Pin;
    public bool Anomalies, SaveFailed;
    public bool Standalone, LocalOnly, Interactive;
    DispatcherOperation? tabSave;
    public Snapshot? Selected(Frame f) => Pin == null ? f.Current : f.All.FirstOrDefault(s => s.Info.Id == Pin);
    public void Navigate(int tab)
    {
        Tab = tab >= 0 && tab < Tabs.Length ? tab : 0;
        Page = 0;
        bool changed = preferences.LastTab != Tab;
        preferences.LastTab = Tab;
        refresh();
        // 先提交这一帧。密集点击时只需要保存队列执行时的最后一个标签。
        if (changed && tabSave?.Status != DispatcherOperationStatus.Pending)
            tabSave = Dispatcher.CurrentDispatcher.InvokeAsync(SavePreferences, DispatcherPriority.Background);
    }
    public void FlushPreferences()
    {
        // 关闭窗口时调度器可能尚未执行保存，先把最后一次选择送入串行写队列。
        if (tabSave?.Abort() == true) _ = preferences.SaveAsync();
        preferences.Flush();
    }
    public async void SavePreferences()
    {
        bool failed = !await preferences.SaveAsync();
        if (failed == SaveFailed) return;
        SaveFailed = failed;
        if (Tab == 4) refresh();
    }
    void Change(double themeStart) { priorTheme=themeStart; SavePreferences(); refresh(); }
    public Action Collapse=()=>{};
    public Readout? Stream;
    public Readout? Active(Snapshot? s)=>s!=null && Stream is {Fresh:true} m && m.Thread==s.Info.Id ? m:null;
    public FrameworkElement Capsule(Snapshot? s,double available=600,StatusStrip? previous=null)
    {
        var strip=previous is { MatchesTheme:true } ? previous : new StatusStrip();
        strip.Update(preferences.Slots,s,Active(s),available);
        return strip;
    }
    internal HoverSheet? Summary;
    static string ToneFor(string key,double? n)=>StatusStrip.ColorFor(StatusStrip.Stage(key,n));
    FrameworkElement Overview(Snapshot s)
    {
        Summary=new HoverSheet(true,preferences.Layout);
        Summary.Refresh(s,Active(s));
        return Summary;
    }
    public FrameworkElement Preview(Snapshot? s,HoverSheet? old=null)
    {
        if(s==null)return Box(T("等待 Codex 打开本地会话",13,Muted),Surface,16,14,true);
        var sheet=old?.Matches(preferences.Layout)==true?old:new HoverSheet(false,preferences.Layout);
        sheet.Refresh(s,Active(s));return sheet;
    }
    public const double Width=644,Height=616;
    // 高度不足时先缩短表格视口。只在连最小布局也容纳不下时才让外层 Viewbox 缩放。
    internal static Size DashboardSize(double availableWidth,double availableHeight)=>
        new(Math.Clamp(availableWidth,604,Width),Math.Clamp(availableHeight,444,Height));
    // 滑块与文字分层，换页时从上次实际显示的位置接续。
    Action? selectTab,focusTab;
    internal PanelSettings? Options;
    PanelLayout renderedLayout=preferences.Layout;
    Snapshot? headerSession;
    string? headerPin,headerIssue;
    bool headerDark;
    FrameworkElement Navigation(){
        string[] icons=[
            "M1 8 H4 L6 2 L9 14 L11 8 H15",
            "M3 2 H13 Q14.5 2 14.5 3.5 V12.5 Q14.5 14 13 14 H3 Q1.5 14 1.5 12.5 V3.5 Q1.5 2 3 2 M2 6 H14 M6 6 V14",
            "M1 14 H15 M4 11 V7 M8 11 V2 M12 11 V5",
            "M3 2 H11 Q12 2 12 3 V9 Q12 10 11 10 H6 L3 13 V10 H2 Q1 10 1 9 V4 Q1 2 3 2 M15 6 V12 Q15 13 14 13 H9",
            "M2 4 H5 M9 4 H14 M2 12 H8 M12 12 H14 M5 4 A2 2 0 1 0 9 4 A2 2 0 1 0 5 4 M8 12 A2 2 0 1 0 12 12 A2 2 0 1 0 8 12"
        ];
        var nav=new System.Windows.Controls.Primitives.UniformGrid{Rows=1};
        var track=new System.Windows.Controls.Primitives.UniformGrid{Rows=1,IsHitTestVisible=false};
        var mark=Plate(15);
        var move=new TranslateTransform();
        var stretch=new ScaleTransform();
        mark.RenderTransformOrigin=new(.5,.5);
        mark.RenderTransform=new TransformGroup{Children={stretch,move}};
        var actions=new Action<bool>[Tabs.Length];
        int selected=Tab;
        focusTab=()=>nav.Children[Tab].Focus();
        double Position(int i)=>VisualTreeHelper.GetOffset(track.Children[i]).X-VisualTreeHelper.GetOffset(mark).X;
        selectTab=()=>{
            if(selected==Tab)return;
            actions[selected](false);
            actions[Tab](true);
            selected=Tab;
            Motion.MoveTab(move,stretch,Position(selected),mark.ActualWidth);
        };
        mark.SizeChanged+=(_,_)=>{
            move.BeginAnimation(TranslateTransform.XProperty,null);
            stretch.BeginAnimation(ScaleTransform.ScaleXProperty,null);
            stretch.ScaleX=1;
            move.X=Position(selected);
        };
        for(int i=0;i<Tabs.Length;i++){
            int j=i;
            bool active=i==Tab;
            string ink=active?Accent:Muted;
            track.Children.Add(active?mark:new Border());
            var icon=Icon(icons[i],ink);
            var label=T(Tabs[i],13.5,ink,active);
            var tint=new SolidColorBrush(B(ink).Color);
            icon.Stroke=label.Foreground=tint;
            var row=Row(icon,Gap(6),label);row.HorizontalAlignment=HorizontalAlignment.Center;
            var tab=Box(row,"#00000000",0,14);tab.Focusable=true;tab.Cursor=Cursors.Hand;
            Motion.PressFeedback(tab);
            System.Windows.Automation.AutomationProperties.SetName(tab,Tabs[i]);
            actions[j]=on=>{
                Motion.Tint(tint,on?Accent:Muted);
                label.FontWeight=on?FontWeights.Bold:FontWeights.Normal;
                if(on && tab.IsMouseOver)Motion.Soft(tab,"#00000000");
            };
            tab.MouseEnter+=(_,_)=>{if(Tab!=j)Motion.Soft(tab,Dark?"#16FFFFFF":"#65FFFFFF");};
            tab.MouseLeave+=(_,_)=>Motion.Soft(tab,"#00000000");
            // 只在原标签内松开时确认，拖过相邻标签或丢失捕获时撤销预览。
            bool pending=false;
            tab.MouseLeftButtonDown+=(_,e)=>{
                e.Handled=true;
                if(Tab==j || !tab.CaptureMouse())return;
                pending=true;
                Motion.MoveTab(move,stretch,Position(j),mark.ActualWidth,preview:true);
            };
            tab.LostMouseCapture+=(_,_)=>{
                if(!pending)return;
                pending=false;
                Motion.MoveTab(move,stretch,Position(selected),mark.ActualWidth);
            };
            tab.MouseLeftButtonUp+=(_,e)=>{
                e.Handled=true;
                if(!pending)return;
                bool commit=new Rect(tab.RenderSize).Contains(e.GetPosition(tab)) && Tab!=j;
                pending=!commit;
                tab.ReleaseMouseCapture();
                if(commit)Navigate(j);
            };
            tab.KeyDown+=(_,e)=>{if(e.Key is Key.Enter or Key.Space){e.Handled=true;if(Tab!=j)Navigate(j);}};
            nav.Children.Add(tab);
        }
        return Box(new Grid{Height=30,Children={track,nav}},Rail,3,18);
    }
    static readonly ControlTemplate ScrollTemplate=(ControlTemplate)Application.LoadComponent(
        new Uri("/CodexPulse;component/Scroll.xaml",UriKind.Relative));
    bool resetCalls;
    public FrameworkElement Dashboard(Frame frame,bool slide=false,DockPanel? current=null,bool reopening=false)
    {
        var s=Selected(frame);
        var dock=current??new DockPanel{Margin=new(10,8,10,10)};
        if(current==null || headerDark!=Dark){
            Summary=null;
            Options=null;
            historyHost=null;
            historyValues.Clear();
            bands.Clear();
            HistoryChart=null;
        }
        if(current==null){
            RenderOptions.SetBitmapScalingMode(dock,BitmapScalingMode.HighQuality);
            dock.Children.Add(new PageStack());
        }
        // 同一会话内点击时保留导航、焦点及滑块动画时钟，不重建标题栏。
        if(current!=null && headerDark==Dark && headerIssue==frame.Issue && selectTab!=null){
            selectTab();
            if(!slide || headerPin!=Pin || !ReferenceEquals(headerSession,s)){
                var top=(StackPanel)dock.Children[0];
                top.Children.RemoveAt(0);
                top.Children.Insert(0,Header(s));
            }
        }else{
            if(current!=null)dock.Children.RemoveAt(0);
            headerDark=Dark;
            headerIssue=frame.Issue;
            dock.Background=B(Motion.Paper);
            var top=Stack(Header(s),Gap(6),Navigation(),Gap(CardGap));
            if (frame.Issue != "") { top.Children.Add(T(frame.Issue, 12, Amber)); top.Children.Add(Gap()); }
            DockPanel.SetDock(top,Dock.Top);
            dock.Children.Insert(0,top);
        }
        var pages=Pages(dock);
        pages.SetTheme(Dark);
        // 结构编辑期间仍保留设置面板和未受影响页的阅读位置、筛选与曲线指针。
        if(renderedLayout!=preferences.Layout){
            for(int i=0;i<4;i++){
                if(renderedLayout.SamePage(preferences.Layout,i))continue;
                pages.Discard(i);
                if(i==0)Summary=null;
                if(i==2){historyHost=null;HistoryChart=null;reportRevision++;}
            }
            renderedLayout=preferences.Layout;
        }
        if(Interactive && Tab!=2 && (current==null || reopening))PrepareReport(frame);
        if(reopening){
            resetCalls=true;
            if(!pages.Matches(2,frame) && (historyHost?.Tag is not UsageReport saved || !saved.Matches(frame,Days,DateTime.Now))){
                historyHost=null;
                pages.Discard(2);
            }
        }
        // 同一会话的概览原位刷新，保留曲线指针、滚动位置和读数动画。
        if(Tab==0 && s!=null && Summary is {Matching:true} summary && pages.CanShow(Tab,s)){
            summary.Refresh(s,Active(s));
            pages.Updated(Tab,frame,s);
        }else if(Tab==1 && s!=null && pages.CanShow(Tab,s) && pages.Body(Tab) is CallTable table){
            if(resetCalls)table.Reopen();
            Page=table.Update(s,Anomalies,Page,slide || reopening,frame:frame);
            pages.Updated(Tab,frame,s);
        }else if(Tab==2 && historyHost!=null && pages.Body(Tab) is WheelScroll history){
            UpdateHistory(frame,historyHost,history);
            pages.Updated(Tab,frame,s);
        }else if(Tab==3 && pages.Body(Tab) is SessionList sessions){
            sessions.Update(frame,Pin,reopening);
            pages.Updated(Tab,frame,s);
        }else if(Tab==4 && Options!=null && pages.Has(4)){
            Options.Update(frame.Current,Active(frame.Current),SaveFailed,priorTheme);
            priorTheme=double.NaN;
            pages.Updated(Tab,frame,s);
        }else if(!pages.CanShow(Tab,s) || !slide && !reopening){
            pages.Replace(Tab,BuildPage(Tab,frame,s,slide || reopening || current==null),frame,s);
        }
        if(Tab==1)resetCalls=false;
        // 隐藏页仍在视觉树内，切走后不能让输入继续落到会话搜索框。
        if(Standalone && slide && Tab!=3 && pages.Current?.Child is SessionList)focusTab?.Invoke();
        pages.Show(Tab,slide,reopening);
        if(Interactive && Tab!=2 && !pages.Has(2) && (current==null || reopening))ScheduleHistory(dock,frame);
        return dock;
    }

    FrameworkElement Header(Snapshot? s)
    {
        headerSession=s;
        headerPin=Pin;
        var close=Btn("收起面板",Collapse,false,null,Hover,Line);
        close.ToolTip="收起面板";close.Width=close.Height=28;close.Padding=new(0);
        close.Child=Icon("M4 4 L12 12 M12 4 L4 12",Muted);
        var name=string.IsNullOrWhiteSpace(s?.Info.Name)?"Codex Pulse":s.Info.Name;
        var title=Btn("选择会话",()=>Navigate(3));
        title.Child=Pair(T(name,14,Ink),Icon("M4 6 L8 10 12 6",Muted));
        title.ToolTip=name+" · 选择会话";
        title.Padding=new(8,0,5,0);
        var model=ModelLabel(Model(s),12.5,Muted);model.MaxWidth=169;
        if(s==null)model.Visibility=Visibility.Collapsed;
        bool active=s?.Busy==true;
        var state=Pin==null?(FrameworkElement)T(LocalOnly?"本地记录":Status(s),12,active?Teal:Muted,active):
            Btn(LocalOnly?"返回会话列表":"回到当前会话",()=>{Pin=null;Navigate(LocalOnly?3:0);},true);
        FrameworkElement light=active?Icon("M1 8 H4 L6 3 L9 13 L11 8 H15",Teal):
            new Border{Background=B(Slate),Width=6,Height=6,CornerRadius=new(3)};
        var badge=Box(Pin==null?Row(light,Gap(5),state):state,active?(Dark?"#183D30":"#DEF6E9"):Hover,0,8);
        badge.VerticalAlignment=VerticalAlignment.Center;
        badge.Padding=Pin==null?new(8,3,8,3):new(0);
        var header=Pair(title,Standalone ? Row(Gap(8),model,Gap(9),badge) :
            Row(Gap(8),model,Gap(9),badge,Gap(6),close));
        if(Pin==null && state is TextBlock status && s?.Busy==true && s.Started is DateTime start){
            status.Text="进行中  "+(DateTime.Now-start).ToString(@"hh\:mm\:ss");
            status.ToolTip="本轮已记录工具耗时 "+Sec(s.Tools);
        }
        var head=Sheet(header,0);head.Padding=new(5,4,6,4);head.Height=36;
        return head;
    }

    Border EmptyOverview()
    {
        var symbol=new System.Windows.Shapes.Path{
            Data=Geometry.Parse("M2 3 H28 Q31 3 31 6 V21 Q31 24 28 24 H14 L7 29 V24 H4 Q1 24 1 21 V6 Q1 3 4 3 M6 14 H10 L13 9 L17 19 L20 14 H25"),
            Stroke=B(Slate),StrokeThickness=1.7,StrokeLineJoin=PenLineJoin.Round,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
            Width=32,Height=31,HorizontalAlignment=HorizontalAlignment.Center};
        var title=H(LocalOnly?"选择要查看的会话":"等待本地会话");
        var help=T(LocalOnly?"从列表选择一条记录即可查看概览和调用明细。":"在 Codex 中打开聊天，或从「代理与会话」选择已有会话。",12,Muted);
        title.HorizontalAlignment=help.HorizontalAlignment=HorizontalAlignment.Center;
        var content=Stack(symbol,Gap(15),title,Gap(7),help);
        var choose=Btn("选择本地会话",()=>Navigate(3),true);
        choose.HorizontalAlignment=HorizontalAlignment.Center;
        content.Children.Add(Gap(15));
        content.Children.Add(choose);
        content.VerticalAlignment=VerticalAlignment.Center;
        return Sheet(content,18);
    }

    Border BuildPage(int tab,Frame frame,Snapshot? s,bool entering)
    {
        if(tab==0 && (s==null || entering))Summary=null;
        if(tab==2 && entering){
            historyValues.Clear();
            bands.Clear();
            HistoryChart=null;
        }
        UIElement? body=tab switch {
            2=>historyHost=new Border(),
            3=>null,
            4=>Settings(frame.Current),
            _ when s==null=>EmptyOverview(),
            1=>null,
            _=>Overview(s)
        };
        bool grouped=tab is 0 or 2 or 4 || tab==1 && s==null;
        var scroll=new WheelScroll{
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Margin=new(0,0,-8,0),
            Padding=new(0,0,8,1),Focusable=false,Template=ScrollTemplate,
            Background=B(grouped?Motion.Paper:Surface)
        };
        Border well;
        if(tab==1 && s!=null){
            var table=new CallTable(scroll,(filter,page)=>{Anomalies=filter;Page=page;},preferences.Layout);
            int number=table.Update(s,Anomalies,Tab==1?Page:0,true,frame:frame);
            if(Tab==1)Page=number;
            well=Box(table,Motion.Paper,0,10);
        }else if(tab==3){
            var sessions=new SessionList(scroll,id=>{Pin=id;Navigate(0);},LocalOnly || Standalone,preferences.Layout);
            sessions.Update(frame,Pin,true);
            well=Box(sessions,Motion.Paper,0,10);
        }else well=Box(scroll,Motion.Paper,0,10);
        // 只放大滚动内容。滚动条与导航共用宿主坐标，避免高 DPI 下外侧拖动区被裁掉。
        if(body is FrameworkElement content)content.LayoutTransform=new ScaleTransform(1.12,1.12);
        scroll.Attach(well);
        if(tab==2)UpdateHistory(frame,historyHost!,scroll);
        if(tab is 0 or 2 && body is FrameworkElement report){
            scroll.SetReport(report);
            return well;
        }
        if(body!=null)scroll.Content=body;
        // 静止页直接绘制文字。整页位图在 125% 等缩放下会让表格被二次采样。
        return well;
    }

    // 面板展开动画结束后优先排第一屏。只用现有快照，不提前读取历史文件。
    DispatcherTimer? warmHistory;
    void ScheduleHistory(DockPanel dock,Frame frame)
    {
        warmHistory?.Stop();
        warmHistory=new DispatcherTimer(TimeSpan.FromMilliseconds(260),DispatcherPriority.ApplicationIdle,(sender,_)=>{
            ((DispatcherTimer)sender!).Stop();
            if(sender!=warmHistory)return;
            warmHistory=null;
            var pages=Pages(dock);
            if(Tab==2 || pages.Has(2) || !dock.IsLoaded || !dock.IsVisible ||
               pages.Viewer is WheelScroll {Moving:true} || Mouse.LeftButton==MouseButtonState.Pressed)return;
            var selected=Selected(frame);
            pages.Replace(2,BuildPage(2,frame,selected,true),frame,selected);
        },dock.Dispatcher);
    }

    // 空闲时只准备还没打开的标签。历史索引仍由实际选中的标签控制。
    public void PrepareNext(DockPanel dock,Frame frame)
    {
        var pages=Pages(dock);
        for(int tab=0;tab<Tabs.Length;tab++){
            if(tab==Tab || pages.Has(tab))continue;
            var selected=Selected(frame);
            pages.Replace(tab,BuildPage(tab,frame,selected,true),frame,selected);
            break;
        }
    }

    public static PageStack Pages(FrameworkElement root)=>(PageStack)((DockPanel)root).Children[1];
    public static ScrollViewer Viewer(FrameworkElement root)=>Pages(root).Viewer;
    static Border Section(UIElement content,double vertical=8){
        var panel=Sheet(content,0);
        panel.Padding=new(Inset,vertical,Inset,vertical);
        return panel;
    }
    readonly Dictionary<string,string> historyValues=[];
    // 整个统计页共享同一组图形比例。切换时读取分隔点当前的位置。
    readonly List<Border> bands=[];
    void FillDistribution(Grid distribution)
    {
        var previous=bands.ToArray();
        bands.Clear();
        foreach(Border bar in distribution.Children)bands.Add(bar);
        if(!Motion.On || previous.Length!=bands.Count || previous.Length<2)return;
        for(int i=0;i<bands.Count;i++){
            var bar=bands[i];
            var old=previous[i];
            if(!old.IsLoaded || old.ActualWidth<=0 || !Equals(bar.Tag,old.Tag))continue;
            var parent=(Grid)old.Parent;
            double left=old.TranslatePoint(new Point(),parent).X;
            double right=old.TranslatePoint(new Point(old.ActualWidth,0),parent).X;
            bar.Loaded+=(_,_)=>{
                if(bar.ActualWidth<=0)return;
                double shift=left-bar.TranslatePoint(new Point(),distribution).X;
                var move=new TranslateTransform();
                var scale=new ScaleTransform();
                bar.RenderTransform=new TransformGroup{Children={scale,move}};
                scale.BeginAnimation(ScaleTransform.ScaleXProperty,Motion.Glide((right-left)/bar.ActualWidth,1,280));
                move.BeginAnimation(TranslateTransform.XProperty,Motion.Glide(shift,0,280));
            };
        }
    }
    internal SpeedTrace? HistoryChart {get;private set;}

    RollingValue Statistic(string key,string value,double size,string color)
    {
        historyValues.TryGetValue(key,out var previous);
        historyValues[key]=value;
        return new RollingValue(T(value,size,color,true),previous);
    }

    Border? historyHost;
    Frame? requested;
    int requestedDays;
    Task<UsageReport>? reportTask;
    int reportRevision;
    internal bool ReportExpired=>Tab==2 && historyHost?.Tag is UsageReport old && old.Expired(DateTime.Now)
        && reportTask is not {IsCompleted:false};
    Task<UsageReport> PrepareReport(Frame frame)
    {
        var now=DateTime.Now;
        if(reportTask is {IsCompletedSuccessfully:true} ready && ready.Result.Matches(frame,Days,now))return ready;
        if(requestedDays==Days && ReferenceEquals(requested,frame) && reportTask is {IsCompleted:false} running)return running;
        requested=frame;
        int days=requestedDays=Days;
        return reportTask=Task.Run(()=>new UsageReport(frame,days,now));
    }

    // 视口在实时更新中保持不变。慢任务只能提交给发起它的页面和时间范围。
    void UpdateHistory(Frame frame,Border host,WheelScroll scroll)
    {
        int revision=++reportRevision;
        if(host.Tag is UsageReport previous && previous.Matches(frame,Days,DateTime.Now)){
            priorRange=double.NaN;
            return;
        }
        if(!Interactive){
            Apply(new UsageReport(frame,Days,DateTime.Now));
            return;
        }
        var task=PrepareReport(frame);
        if(host.Child==null){
            var note=T("正在汇总本机记录…",12,Muted);
            note.Margin=new(15,12,15,12);
            host.Child=note;
        }
        if(task.IsCompletedSuccessfully && host.Tag==null && !scroll.IsLoaded)Apply(task.Result);
        else _=Complete();
        async Task Complete(){
            UsageReport report;
            try{report=await task.ConfigureAwait(false);}
            catch(Exception ex){
                await host.Dispatcher.InvokeAsync(()=>{
                    if(historyHost!=host || revision!=reportRevision)return;
                    host.Tag=null;
                    host.Child=T("用量汇总失败，切换标签后可重试。",12,Amber,false,ex.Message);
                });
                return;
            }
            await host.Dispatcher.InvokeAsync(()=>{
                if(historyHost!=host || revision!=reportRevision)return;
                scroll.WhenStill(()=>{
                    if(historyHost!=host || revision!=reportRevision || Days!=report.Days)return;
                    if(report.Expired(DateTime.Now))UpdateHistory(frame,host,scroll);
                    else Apply(report);
                });
            },DispatcherPriority.Background);
        }
        void Apply(UsageReport report){
            var first=host.Tag==null;
            host.Tag=report;
            host.Child=History(frame,report,first && Interactive);
        }
    }

    FrameworkElement History(Frame f,UsageReport report,bool lazy)
    {
        var since=report.Since;
        var now=since.AddDays(report.Days-1);
        int[] periods=[1,7,14,30];
        int period=Array.IndexOf(periods,Days);
        var range=Segments(["今天","近 7 天","近 14 天","近 30 天"],period,(i,start)=>{
            priorRange=start;
            Days=periods[i];
            refresh();
        },priorRange,current:()=>Array.IndexOf(periods,Days));
        bool rangeChanged=double.IsFinite(priorRange);
        priorRange=double.NaN;
        int skipped=f.All.Sum(s=>s.Skipped);
        var date=T(Days==1?$"{since:M月d日}":$"{since:MM/dd} – {now:MM/dd}",12,Ink);
        string read=f.HistoryReady || f.All.Length>=f.Indexed?$"本地 {f.All.Length} 个会话":$"读取中 {f.All.Length}/{f.Indexed}";
        var scope=T(read,11,skipped>0?Amber:Secondary);
        if(skipped>0)scope.Text+=$" · 跳过 {skipped}";
        var heading=Pair(Cells((0,date),(8,Gap(1)),(-1,scope)),range);
        scope.ToolTip=$"本机所有账号 · 已读取 {f.All.Length} / {f.Indexed} 份记录，跳过 {skipped} 条异常记录"+
            (f.MissingFiles>0?$"\n索引中的 {f.MissingFiles} 份文件在本机不可用，未计入统计。":"");
        // 时间范围始终可达。概况被隐藏或移到下方时，将范围控件单独置顶。
        var layout=preferences.Layout;
        var sections=layout.Visible("usage");
        var body=Stack();
        UsageTrend? trend=null;
        if(sections[0]!="totals")body.Children.Add(Section(heading,7));
        foreach(string key in sections){
            if(body.Children.Count>0)body.Children.Add(Gap(CardGap));
            FrameworkElement Build()=>key switch{
                "totals"=>HistoryTotals(report,layout,sections[0]=="totals"?heading:null),
                "trend"=>Section(trend=new UsageTrend(report.Buckets,Days==1,HistoryChart,rangeChanged),9),
                "rank"=>Rankings(report),
                "heat"=>HourlyUsage(report),
                _=>Performance(report)
            };
            // 异步构建首屏以下的大表格。用占位保留用户顺序，切换范围或布局后放弃旧结果。
            if(lazy && body.Children.Count>=4 && key is "rank" or "heat" or "performance"){
                var host=new Border();
                body.Children.Add(host);
                body.Dispatcher.InvokeAsync(()=>{
                    if(historyHost?.Tag==report)host.Child=Build();
                },DispatcherPriority.Background);
            }else body.Children.Add(Build());
        }
        HistoryChart=trend?.Chart;
        return trend==null?body:new Grid{Children={body,trend.Details}};
    }

    FrameworkElement HistoryTotals(UsageReport report,PanelLayout layout,Grid? heading)
    {
        var usage=report.Tokens;
        long input=usage.Input,cached=usage.Cached,output=usage.Output,total=usage.Total;
        var distribution=new Grid{Height=5.5};
        bool split=usage.HasInput && usage.HasOutput && usage.MissingTotals==0 && input+output==total;
        FrameworkElement Slice(string label,long? count,string shade){
            if(count==null)return Stack(Row(UsageTrend.Dot(shade),Gap(5),T(label,12,Muted)),Gap(3),T("—",17,Muted));
            if(split && count>0){
                distribution.ColumnDefinitions.Add(new(){Width=new(count.Value,GridUnitType.Star)});
                var bar=new Border{Tag=label,CornerRadius=new(2),Background=B(shade),ToolTip=$"{label}  {count:N0}"};
                Grid.SetColumn(bar,distribution.Children.Count);distribution.Children.Add(bar);
            }
            var ratio=T(P(split && total>0?100d*count/total:-1),11,Muted);
            ratio.VerticalAlignment=VerticalAlignment.Bottom;ratio.Margin=new(0,0,0,2);
            return Stack(Row(UsageTrend.Dot(shade),Gap(5),T(label,12,Muted)),Gap(3),
                Row(Statistic(label,Tokens(count),18,Ink),Gap(5),ratio));
        }
        var freshSlice=usage.CacheKnown?Slice("新输入",input-cached,UsageTrend.Fresh):Slice("总输入",usage.KnownInput,Slate);
        var cacheSlice=Slice("缓存读取",usage.CacheKnown?cached:null,UsageTrend.Cache);
        if(!usage.CacheKnown)cacheSlice.ToolTip="部分调用缺少有效缓存用量，无法拆分新输入和缓存。";
        var outputSlice=Slice("输出用量",usage.KnownOutput,UsageTrend.Output);
        outputSlice.ToolTip=!usage.HasOutput?"部分调用缺少输出用量。":
            usage.Reasoning is long thought?$"含推理 {thought:N0} Token":"部分调用缺少推理用量，显示总输出。";
        var slices=new System.Windows.Controls.Primitives.UniformGrid{Rows=1,Children={freshSlice,cacheSlice,outputSlice}};
        var cost=report.Cost;
        var headline=new System.Windows.Controls.Primitives.UniformGrid{Rows=1};
        foreach(string id in layout.Visible("headline")){
            var stat=id switch{
                "total"=>Stat(usage.MissingTotals>0?"已知 Token":"总 Token",Statistic(id,Recorded(total,usage.MissingTotals),19,Ink),$"{report.Count:N0} 次"),
                "cost"=>Stat(cost.Partial?$"预估费用 · {cost.Missing:N0} 次未计价":"预估费用",
                    Statistic(id,cost.Dollars,19,Accent),cost.Yuan),
                _=>Stat("缓存命中率",Statistic(id,P(usage.Hit),19,Accent),
                    usage.CacheKnown?$"命中 {K(cached)}":"缓存记录不全",UsageTrend.Cache)
            };
            if(id=="cost")stat.ToolTip=cost.Explanation;
            if(id=="total" && usage.MissingTotals>0)stat.ToolTip=$"有 {usage.MissingTotals:N0} 步未记录总量，仅合计已知用量。";
            headline.Children.Add(stat);
        }
        var totals=heading==null?Stack(headline):Stack(heading,Gap(8),headline);
        if(layout.Shows("distribution","numbers")){
            totals.Children.Add(Gap(9));totals.Children.Add(slices);
        }
        if(split && layout.Shows("distribution","bar")){
            FillDistribution(distribution);
            totals.Children.Add(Gap(8));totals.Children.Add(distribution);
        }
        return Section(totals,9);
    }
    static Border HourlyUsage(UsageReport report)
    {
        var heatColor=B(UsageTrend.Cache);
        // 同一透明度复用画刷。逐格 PushOpacity 会在重绘缓存时反复合成整层，30 天有 720 格。
        var colors=new Brush?[256];
        Brush Heat(long value){
            int alpha=value<=0?0:(int)Math.Round(51+204*Math.Sqrt((double)value/report.Peak));
            if(colors[alpha] is {} cached)return cached;
            var brush=(alpha==0?B(Line):heatColor).Clone();
            brush.Opacity=alpha==0?.7:alpha/255d;
            brush.Freeze();
            return colors[alpha]=brush;
        }
        var legend=Row(T("本地时间     少",11,Muted),Gap(4));
        foreach(double intensity in new[]{.12,.30,.5,.75,1})
            legend.Children.Add(new Border{Width=9,Height=9,CornerRadius=new(2),Background=heatColor,Opacity=intensity,Margin=new(1.5,0,1.5,0)});
        legend.Children.Add(T(" 多",11,Muted));
        var heat=Stack(Pair(SectionHeading("M2 4 H14 V14 H2 Z M2 7 H14 M5 2 V5 M11 2 V5","每小时用量"),legend),Gap(12));
        WheelScroll.PauseHover(heat);
        var hours=Enumerable.Range(0,8).Select(i=>(-1d,(UIElement)T((i*3).ToString("00"),10,Muted))).ToArray();
        heat.Children.Add(Cells((55,Gap(1)),(-1,Cells(hours))));
        for(int i=0;i<report.Days;i++){
            DateTime day=report.Since.AddDays(i);
            var band=new HourlyBand(day,report.Hours[i],report.MissingByHour[i],Heat);
            heat.Children.Add(Cells((55,T(day.ToString("MM/dd"),12,Muted)),(-1,band)));
        }
        return Section(heat,12);
    }
    static Border Performance(UsageReport report)
    {
        var perf = Stack(SectionHeading("M1 8 H4 L6 2 L9 14 L11 8 H15","模型表现"), Gap(5), T("仅统计整轮使用同一模型和档位的已完成轮次，含工具和等待时间。", 12, Muted), Gap());
        Grid PerfRow(string a,string b,string c,string d,double? rate=null,long? ms=null)=>Cells((-1,ModelLabel(a,12)),(8,Gap(1)),(58,T(b,12,Muted)),(103,T(c,12,ToneFor("速度",rate))),(132,T(d,12,ToneFor("首字",ms/1000d))));
        var header=PerfRow("模型 / 思考档位", "轮次", "轮均 t/s", "首字延迟中位数");
        header.ToolTip="轮均速度只计输出量和耗时完整的轮次，首字中位数只计有首字记录的轮次。";
        perf.Children.Add(header);
        foreach (var g in report.Models)
        {
            perf.Children.Add(Gap(6));
            perf.Children.Add(PerfRow(ProfileName(g.Profile),g.Count.ToString(),Rate(g.Speed),
                StatusStrip.FirstToken(g.Median),g.Speed,g.Median));
        }
        return Section(perf,12);
    }
    int rankGroup=1,rankMetric;
    FrameworkElement Rankings(UsageReport report)
    {
        var panel=new StackPanel();
        var list=new Border();
        var groupPicker=new Border();
        var metricPicker=new Border();
        void Render(bool animate)
        {
            var groups=report.Ranks[rankGroup];
            var ranked=groups.Select(g=>(g.Name,g.Tokens,g.Calls,g.Cost,g.MissingTotals,
                Value:rankMetric switch{0=>g.Tokens,1=>g.Calls,_=>g.Cost.Usd}));
            var ordered=ranked.OrderByDescending(g=>g.Value).ThenByDescending(g=>g.Tokens).ToArray();
            decimal sum=ordered.Sum(g=>g.Value);
            var content=Stack();
            foreach(var item in ordered.Take(8)){
                double share=sum>0?(double)(item.Value/sum):0;
                var name=rankGroup==1?ModelLabel(item.Name,12,Ink,true):
                    T(string.IsNullOrWhiteSpace(item.Name)?"未命名":item.Name,12,Ink,true,item.Name);
                bool unknown=sum<=0 || rankMetric==2 && item.Cost.Priced==0 || rankMetric==0 && report.Tokens.MissingTotals>0;
                var badge=Box(T(unknown?"—":P(share*100),11,Accent,true),SelectedFill,0,5);
                badge.Padding=new(5,2,5,2);
                var tokens=T(Recorded(item.Tokens,item.MissingTotals),12,rankMetric==0?Ink:Muted,rankMetric==0);
                if(item.MissingTotals>0)tokens.ToolTip=$"{item.MissingTotals:N0} 次调用缺少总量，仅合计已知用量。";
                var calls=T($"{item.Calls:N0} 次",12,rankMetric==1?Ink:Muted,rankMetric==1);
                var fee=T(item.Cost.Dollars+(item.Cost.Partial?"*":""),12,rankMetric==2?Accent:Ink,rankMetric==2,item.Cost.Explanation);
                fee.TextAlignment=calls.TextAlignment=tokens.TextAlignment=TextAlignment.Right;
                content.Children.Add(Gap(9));
                content.Children.Add(Cells((-1,name),(10,Gap(1)),(0,badge),(70,tokens),(68,calls),(84,fee)));
            }
            if(ordered.Length==0){content.Children.Add(Gap(10));content.Children.Add(T("此时段暂无调用记录",12,Muted));}
            if(ordered.Any(x=>x.Cost.Partial)){
                content.Children.Add(Gap(8));
                content.Children.Add(T("* 仅合计有价格的调用",11,Muted));
            }
            if(ordered.Length>8){
                content.Children.Add(Gap(8));
                content.Children.Add(T($"显示前 8 项，共 {ordered.Length} 项",11,Muted));
            }
            list.Child=content;
            if(animate)Motion.Reveal(content);
        }
        void Group(double from)=>groupPicker.Child=Segments(["模型","档位","项目","会话"],rankGroup,(i,x)=>{
            rankGroup=i;Group(x);Render(true);
        },from,54);
        void Metric(double from)=>metricPicker.Child=Segments(["Token","调用","费用"],rankMetric,(i,x)=>{
            rankMetric=i;Metric(x);Render(true);
        },from);
        Group(double.NaN);Metric(double.NaN);Render(false);
        panel.Children.Add(Pair(Row(H("排行"),Gap(10),groupPicker),metricPicker));
        panel.Children.Add(list);
        return Section(panel,9);
    }

    // 按天绘制，避免点选 30 天时同步构造 720 个独立控件。
    sealed class HourlyBand : FrameworkElement
    {
        readonly Brush[] colors;

        public HourlyBand(DateTime day,long[] counts,int[] missing,Converter<long,Brush> heat)
        {
            colors=Array.ConvertAll(counts,heat);
            Height=17;
            var detail=new ToolTip();
            ToolTip=detail;
            int previous=-1;
            MouseMove+=(_,e)=>{
                int hour=Math.Clamp((int)(e.GetPosition(this).X*24/Math.Max(1,ActualWidth)),0,23);
                if(hour==previous)return;
                previous=hour;
                string value=missing[hour]==0?$"{counts[hour]:N0} tokens":
                    (counts[hour]>0?$"已知 {counts[hour]:N0} tokens · ":"")+$"{missing[hour]:N0} 次未记录总量";
                detail.Content=$"{day:MM/dd} {hour:00}:00    {value}";
            };
        }

        protected override void OnRender(DrawingContext dc)
        {
            double width=ActualWidth/24;
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
            for(int i=0;i<24;i++){
                dc.DrawRoundedRectangle(colors[i],null,
                    new Rect(width*i+1.5,1.5,Math.Max(0,width-3),14),3,3);
            }
        }
    }

    double priorTheme=double.NaN,priorRange=double.NaN;
    FrameworkElement Settings(Snapshot? active)
    {
        Options=new PanelSettings(preferences,Change,exit,Standalone,LocalOnly);
        Options.Update(active,Active(active),SaveFailed,priorTheme);
        priorTheme=double.NaN;
        return Options;
    }
}
