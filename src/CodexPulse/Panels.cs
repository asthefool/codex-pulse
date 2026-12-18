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
    public bool Standalone, LocalOnly;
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
        Summary=new HoverSheet(true);
        Summary.Refresh(s,Active(s));
        return Summary;
    }
    public FrameworkElement Preview(Snapshot? s,HoverSheet? old=null)
    {
        if(s==null)return Box(T("等待 Codex 打开本地会话",13,Muted),Surface,16,14,true);
        var sheet=old is {Matching:true}?old:new HoverSheet();
        sheet.Refresh(s,Active(s));return sheet;
    }
    public const double Width=680,Height=652;
    // 高度不足时先缩短表格视口。只在连最小布局也容纳不下时才让外层 Viewbox 缩放。
    internal static Size DashboardSize(double availableWidth,double availableHeight)=>
        new(Math.Clamp(availableWidth,604,Width),Math.Clamp(availableHeight,444,Height));
    // 滑块与文字分层，换页时从上次实际显示的位置接续。
    Action? selectTab;
    internal PanelSettings? Options;
    Snapshot? headerSession;
    string? headerPin,headerIssue;
    bool headerDark;
    FrameworkElement Navigation(){
        var rail=Dark?"#282B30":"#EDEEF1";
        string[] icons=[
            "M1 8 H4 L6 2 L9 14 L11 8 H15",
            "M2 2 H14 V14 H2 Z M2 6 H14 M6 6 V14",
            "M1 14 H15 M4 11 V7 M8 11 V2 M12 11 V5",
            "M2 2 H11 V10 H6 L3 13 V10 H2 Z M14 6 V13 H9",
            "M2 4 H5 M9 4 H14 M2 12 H8 M12 12 H14 M5 4 A2 2 0 1 0 9 4 A2 2 0 1 0 5 4 M8 12 A2 2 0 1 0 12 12 A2 2 0 1 0 8 12"
        ];
        var nav=new System.Windows.Controls.Primitives.UniformGrid{Rows=1};
        var track=new System.Windows.Controls.Primitives.UniformGrid{Rows=1,IsHitTestVisible=false};
        var mark=Plate(14);
        var move=new TranslateTransform();
        var stretch=new ScaleTransform();
        mark.RenderTransformOrigin=new(.5,.5);
        mark.RenderTransform=new TransformGroup{Children={stretch,move}};
        var actions=new Action<bool>[Tabs.Length];
        int selected=Tab;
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
            string ink=active?Accent:(Dark?"#B8B9BF":"#68696D");
            track.Children.Add(active?mark:new Border());
            var icon=new System.Windows.Shapes.Path{Data=Geometry.Parse(icons[i]),Width=16,Height=16,
                Stroke=B(ink),StrokeThickness=1.45,StrokeLineJoin=PenLineJoin.Round,
                StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
                VerticalAlignment=VerticalAlignment.Center};
            var label=T(Tabs[i],13,ink,active);
            var tint=new SolidColorBrush(B(ink).Color);
            icon.Stroke=label.Foreground=tint;
            var row=Row(icon,Gap(6),label);row.HorizontalAlignment=HorizontalAlignment.Center;
            var tab=Box(row,"#00000000",0,14);tab.Focusable=true;tab.Cursor=Cursors.Hand;
            Motion.PressFeedback(tab);
            System.Windows.Automation.AutomationProperties.SetName(tab,Tabs[i]);
            actions[j]=on=>{
                Motion.Tint(tint,on?Accent:Dark?"#B8B9BF":"#68696D");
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
        return Box(new Grid{Height=29,Children={track,nav}},rail,2.5,17);
    }
    static readonly ControlTemplate ScrollTemplate=(ControlTemplate)Application.LoadComponent(
        new Uri("/CodexPulse;component/Scroll.xaml",UriKind.Relative));
    public FrameworkElement Dashboard(Frame frame,bool slide=false,DockPanel? current=null)
    {
        var s=Selected(frame);
        var dock=current??new DockPanel{Margin=new(10,8,10,10)};
        if(current==null || headerDark!=Dark){
            Summary=null;
            Options=null;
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
            var top=Stack(Header(s),Gap(5),Navigation(),Gap(9));
            if (frame.Issue != "") { top.Children.Add(T(frame.Issue, 12, Amber)); top.Children.Add(Gap()); }
            DockPanel.SetDock(top,Dock.Top);
            dock.Children.Insert(0,top);
        }
        var pages=Pages(dock);
        pages.SetTheme(Dark);
        // 同一会话的概览原位刷新，保留曲线指针、滚动位置和读数动画。
        if(Tab==0 && s!=null && Summary is {Matching:true} summary && pages.CanShow(Tab,s)){
            summary.Refresh(s,Active(s));
            pages.Updated(Tab,frame,s);
        }else if(Tab==1 && s!=null && pages.CanShow(Tab,s) && pages.Body(Tab) is CallTable table){
            Page=table.Update(s,Anomalies,Page,slide,frame:frame);
            pages.Updated(Tab,frame,s);
        }else if(Tab==3 && pages.Body(Tab) is SessionList sessions){
            sessions.Update(frame,Pin,slide);
            pages.Updated(Tab,frame,s);
        }else if(Tab==4 && Options!=null && pages.Has(4)){
            Options.Update(frame.Current,Active(frame.Current),SaveFailed,priorTheme);
            priorTheme=double.NaN;
            pages.Updated(Tab,frame,s);
        }else if(!slide || !pages.CanShow(Tab,s)){
            pages.Replace(Tab,BuildPage(Tab,frame,s,slide || current==null),frame,s);
        }
        pages.Show(Tab,slide);
        return dock;
    }

    FrameworkElement Header(Snapshot? s)
    {
        headerSession=s;
        headerPin=Pin;
        var close=Btn(Standalone?"关闭窗口":"收起面板",Collapse,false,null,"#00000000",Hover);
        close.ToolTip=Standalone?"关闭窗口":"收起面板";close.Width=close.Height=23;close.Padding=new(0);
        close.Child=new System.Windows.Shapes.Path{Data=Geometry.Parse("M2 2 L10 10 M10 2 L2 10"),Stroke=B(Muted),
            StrokeThickness=1.5,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
            Width=12,Height=12,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
        var title=T(s?.Info.Name??"Codex Pulse",14,Ink,false,s?.Info.Name);
        title.FontWeight=FontWeights.Medium;
        var model=T(Model(s),12.5,Muted,false,Model(s));model.MaxWidth=180;
        if(s==null)model.Visibility=Visibility.Collapsed;
        var state=Pin==null?(FrameworkElement)T(LocalOnly?"本地记录":Status(s),12,s?.Busy==true?Teal:Muted):
            Btn(LocalOnly?"返回会话列表":"回到当前会话",()=>{Pin=null;Navigate(LocalOnly?3:0);});
        var light=new Border{Background=B(s?.Busy==true?(Dark?"#51D79A":"#17AD70"):Slate),Width=6,Height=6,CornerRadius=new(3)};
        var badge=Box(Pin==null?Row(light,Gap(6),state):state,s?.Busy==true?(Dark?"#153B32":"#E4F7EE"):Motion.Paper,0,8);
        badge.Padding=Pin==null?new(8,3,8,3):new(0);
        var header=Pair(title,Standalone ? Row(Gap(8),model,Gap(9),badge) :
            Row(Gap(8),model,Gap(9),badge,Gap(6),close));
        if(Pin==null && state is TextBlock status && s?.Busy==true && s.Started is DateTime start){
            status.Text="进行中  "+(DateTime.Now-start).ToString(@"hh\:mm\:ss");
            status.ToolTip="本轮已记录工具耗时 "+Sec(s.Tools);
        }
        var head=Box(header,Motion.Paper,0);head.Padding=new(8,2,4,3);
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
            2=>History(frame),
            3=>null,
            4=>Settings(frame.Current),
            _ when s==null=>EmptyOverview(),
            1=>null,
            _=>Overview(s)
        };
        bool grouped=tab is 0 or 2 or 4 || tab==1 && s==null;
        var scroll=new WheelScroll{
            Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Margin=new(0,0,-8,0),
            Padding=new(0,0,8,1),Focusable=false,Template=ScrollTemplate,
            Background=B(grouped?Motion.Paper:Surface)
        };
        Border well;
        if(tab==1 && s!=null){
            var table=new CallTable(scroll,(filter,page)=>{Anomalies=filter;Page=page;});
            int number=table.Update(s,Anomalies,Tab==1?Page:0,true,frame:frame);
            if(Tab==1)Page=number;
            well=Box(table,Motion.Paper,0,10);
        }else if(tab==3){
            var sessions=new SessionList(scroll,id=>{Pin=id;Navigate(0);},LocalOnly);
            sessions.Update(frame,Pin,true);
            well=Box(sessions,Motion.Paper,0,10);
        }else well=Box(scroll,Motion.Paper,0,10);
        // 只放大滚动内容。滚动条与导航共用宿主坐标，避免高 DPI 下外侧拖动区被裁掉。
        if(body is FrameworkElement content)content.LayoutTransform=new ScaleTransform(1.12,1.12);
        scroll.Attach(well);
        well.Loaded+=(_,_)=>{
            if(well.CacheMode==null && VisualTreeHelper.GetDpi(well).DpiScaleX<1.75 && RenderCapability.Tier>0)
                // 明细的汉字和数字对齐物理像素。二倍缓存再缩小会把“查看”的横画合在一起。
                well.CacheMode=new BitmapCache{RenderAtScale=tab==1?1:2,SnapsToDevicePixels=false};
        };
        return well;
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
        panel.Padding=new(14,vertical,14,vertical);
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
        var number=T(value,size,color);
        number.FontFamily=StatusStrip.Face;
        number.FontWeight=FontWeights.SemiBold;
        return new RollingValue(number,previous);
    }

    FrameworkElement History(Frame f)
    {
        var now = DateTime.Now;
        var since = now.Date.AddDays(1 - Days);
        var a = f.All.SelectMany(s => s.Calls.Where(c => c.At >= since && c.At <= now).Select(c => (c, s.Info))).DistinctBy(x => x.c.Response.StartsWith("legacy-") ? x.c.At.Ticks.ToString() + x.c.Response : x.c.Response).ToArray();
        int[] periods=[1,7,14,30];
        int period=Array.IndexOf(periods,Days);
        var range=Segments(["今天","近 7 天","近 14 天","近 30 天"],period,(i,start)=>{
            priorRange=start;
            Days=periods[i];
            refresh();
        },priorRange);
        bool rangeChanged=double.IsFinite(priorRange);
        priorRange=double.NaN;
        int skipped=f.All.Sum(s=>s.Skipped);
        var date=T(Days==1?$"{since:M月d日}":$"{since:MM/dd} – {now:MM/dd}",12,Ink,true);
        string read=f.HistoryReady || f.All.Length>=f.Indexed?$"本地 {f.All.Length} 个会话":$"读取中 {f.All.Length}/{f.Indexed}";
        var scope=T(read,11,skipped>0?Amber:Muted);
        if(skipped>0)scope.Text+=$" · 跳过 {skipped}";
        var heading=Pair(Cells((0,date),(8,Gap(1)),(-1,scope)),range);
        scope.ToolTip=$"本机所有账号 · 已读取 {f.All.Length} / {f.Indexed} 份记录，跳过 {skipped} 条异常记录"+
            (f.MissingFiles>0?$"\n索引中的 {f.MissingFiles} 份文件在本机不可用，未计入统计。":"");
        var usage=Usage.Sum(a.Select(x=>x.c.U));
        long input=usage.Input,cached=usage.Cached,output=usage.Output,total=usage.Total;
        var distribution=new Grid{Height=5};
        FrameworkElement Slice(string label,long count,string shade){
            if(count>0){
                distribution.ColumnDefinitions.Add(new(){Width=new(count,GridUnitType.Star)});
                var bar=new Border{Tag=label,CornerRadius=new(2),Background=B(shade),ToolTip=$"{label}  {count:N0}"};
                Grid.SetColumn(bar,distribution.Children.Count);distribution.Children.Add(bar);
            }
            var ratio=T(P(input+output>0?100d*count/(input+output):-1),11,Muted);
            ratio.VerticalAlignment=VerticalAlignment.Bottom;ratio.Margin=new(0,0,0,2);
            return Stack(Row(UsageTrend.Dot(shade),Gap(5),T(label,12,Muted)),Gap(4),
                Row(Statistic(label,K(count),17,Ink),Gap(5),ratio));
        }
        var freshSlice=usage.CacheKnown?Slice("新输入",input-cached,UsageTrend.Fresh):Slice("总输入",input,Slate);
        var cacheSlice=usage.CacheKnown?Slice("缓存读取",cached,UsageTrend.Cache):
            Stack(Row(UsageTrend.Dot(UsageTrend.Cache),Gap(5),T("缓存读取",12,Muted)),Gap(4),T("—",17,Muted));
        if(!usage.CacheKnown)cacheSlice.ToolTip="部分调用缺少有效缓存用量，无法拆分新输入和缓存。";
        var outputSlice=Slice("输出用量",output,UsageTrend.Output);
        outputSlice.ToolTip=usage.Reasoning is long thought?$"含推理 {thought:N0} Token":"部分调用缺少推理用量，显示总输出。";
        var slices=Tri(freshSlice,cacheSlice,outputSlice);
        FillDistribution(distribution);
        var cost=UsageCost.Sum(a.Select(x=>x.c));
        var estimate=Stat(cost.Partial?$"预估费用 · {cost.Missing:N0} 次未计价":"预估费用",
            Statistic("cost",cost.Dollars,18,UsageTrend.Cache),cost.Yuan);
        estimate.ToolTip=cost.Explanation;
        var headline=Tri(
            Stat("总 Token",Statistic("total",K(total),18,Ink),$"{a.Length:N0} 次"),
            estimate,
            Stat("缓存命中率",Statistic("hit",P(usage.Hit),18,UsageTrend.Cache),usage.CacheKnown?$"命中 {K(cached)}":"缓存记录不全"));
        var totals=Stack(heading,Gap(9),headline,Gap(10),slices,Gap(9),distribution);
        var buckets=UsageBucket.Build(a.Select(x=>x.c),since,Days,now);
        var trend=new UsageTrend(buckets,Days==1,HistoryChart,rangeChanged);
        HistoryChart=trend.Chart;
        var body=Stack(Section(totals,11),Gap(8),Section(trend,11),Gap(8),Rankings(a),Gap(8));
        var bins = a.GroupBy(x => (x.c.At.Date, x.c.At.Hour)).ToDictionary(g => g.Key, g => g.Sum(x => x.c.U.Total));
        var max = Math.Max(1, bins.Values.DefaultIfEmpty().Max());
        var heatColor=B(Dark?"#77B4FF":"#337BE0");
        var legend=Row(T("本地时间     少",11,Muted),Gap(4));
        foreach(double intensity in new[]{.12,.30,.5,.75,1})
            legend.Children.Add(new Border{Width=9,Height=9,CornerRadius=new(2),Background=heatColor,Opacity=intensity,Margin=new(1.5,0,1.5,0)});
        legend.Children.Add(T(" 多",11,Muted));
        var heat=Stack(Pair(H("每小时用量"),legend),Gap(12));
        var hours=Enumerable.Range(0,8).Select(i=>(-1d,(UIElement)T((i*3).ToString("00"),10,Muted))).ToArray();
        heat.Children.Add(Cells((55,Gap(1)),(-1,Cells(hours))));
        for(int i=0;i<Days;i++){
            DateTime day=since.AddDays(i);
            var counts=Enumerable.Range(0,24).Select(hour=>bins.GetValueOrDefault((day,hour))).ToArray();
            var band=new HourlyBand(day,counts,max,heatColor);
            heat.Children.Add(Cells((55,T(day.ToString("MM/dd"),12,Muted)),(-1,band)));
        }
        body.Children.Add(Section(heat,12));body.Children.Add(Gap(8));
        var perf = Stack(H("模型表现"), Gap(5), T("仅统计整轮使用同一模型和档位的已完成轮次，含工具和等待时间。", 12, Muted), Gap());
        var samples = f.All.SelectMany(s =>
        {
            var groups = s.Calls.GroupBy(c => c.Turn).ToDictionary(g => g.Key, g => g.Select(c => c.Profile).Distinct().ToArray());
            return s.Turns.Where(t => t.At >= since && t.At <= now && t.Duration > 0 && groups.GetValueOrDefault(t.Id)?.Length == 1).Select(t => (model: groups[t.Id][0], t));
        });
        Grid PerfRow(string a,string b,string c,string d,double? rate=null,long? ms=null)=>Cells((-1,T(a,12)),(58,T(b,12,Muted)),(103,T(c,12,ToneFor("速度",rate))),(132,T(d,12,ToneFor("首字",ms/1000d))));
        perf.Children.Add(PerfRow("模型 / 思考档位", "轮次", "轮均 t/s", "首字延迟中位数"));
        foreach (var g in samples.GroupBy(x => x.model).OrderByDescending(g => g.Count()))
        {
            var times = g.Select(x => x.t.Ttft).Where(x => x >= 0).Order().ToArray();
            long med = times.Length == 0 ? -1 : (times[times.Length / 2] + times[(times.Length - 1) / 2]) / 2;
            perf.Children.Add(Gap(6));
            double rate=1000d*g.Sum(x=>x.t.Output)/g.Sum(x=>x.t.Duration);
            perf.Children.Add(PerfRow(ProfileName(g.Key),g.Count().ToString(),Rate(rate),StatusStrip.FirstToken(med),rate,med));
        }
        body.Children.Add(Section(perf));
        return new Grid { Children={body, trend.Details} };
    }
    int rankGroup=1,rankMetric;
    FrameworkElement Rankings((Call c, Meta Info)[] rows)
    {
        var panel=new StackPanel();
        var list=new Border();
        var groupPicker=new Border();
        var metricPicker=new Border();
        void Render(bool animate)
        {
            var groups=rows.GroupBy(x=>rankGroup switch {
                0=>x.c.Profile with{Effort=""}, 1=>x.c.Profile,
                _=>new ModelProfile(rankGroup==2?x.Info.Project:x.Info.Id,"")
            }).Select(g=>(
                Name:rankGroup switch{0=>ModelName(g.Key.Model),1=>ProfileName(g.Key),2=>g.Key.Model,_=>g.First().Info.Name},
                Tokens:g.Sum(x=>x.c.U.Total),Calls:g.Count(),Cost:UsageCost.Sum(g.Select(x=>x.c))
            )).ToArray();
            var ranked=groups.Select(g=>(g.Name,g.Tokens,g.Calls,g.Cost,
                Value:rankMetric switch{0=>g.Tokens,1=>g.Calls,_=>g.Cost.Usd}));
            var ordered=ranked.OrderByDescending(g=>g.Value).ThenByDescending(g=>g.Tokens).ToArray();
            decimal sum=ordered.Sum(g=>g.Value);
            var content=Stack();
            foreach(var item in ordered.Take(8)){
                double share=sum>0?(double)(item.Value/sum):0;
                var name=T(string.IsNullOrWhiteSpace(item.Name)?"未命名":item.Name,12,Ink,true,item.Name);
                var badge=Box(T(rankMetric==2 && item.Cost.Priced==0?"—":P(share*100),11,Accent,true),SelectedFill,0,5);
                badge.Padding=new(5,2,5,2);
                var tokens=T(K(item.Tokens),12,rankMetric==0?Ink:Muted,rankMetric==0);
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
        return Section(panel,11);
    }

    // 按天绘制，避免点选 30 天时同步构造 720 个独立控件。
    sealed class HourlyBand : FrameworkElement
    {
        readonly long[] counts;
        readonly long max;
        readonly Brush ink;

        public HourlyBand(DateTime day,long[] counts,long max,Brush ink)
        {
            this.counts=counts;
            this.max=max;
            this.ink=ink;
            Height=17;
            var detail=new ToolTip();
            ToolTip=detail;
            int previous=-1;
            MouseMove+=(_,e)=>{
                int hour=Math.Clamp((int)(e.GetPosition(this).X*24/Math.Max(1,ActualWidth)),0,23);
                if(hour==previous)return;
                previous=hour;
                detail.Content=$"{day:MM/dd} {hour:00}:00    {counts[hour]:N0} tokens";
            };
        }

        protected override void OnRender(DrawingContext dc)
        {
            double width=ActualWidth/24;
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
            for(int i=0;i<24;i++){
                long v=counts[i];
                dc.PushOpacity(v>0?.2+.8*Math.Sqrt((double)v/max):.7);
                dc.DrawRoundedRectangle(v==0?B(Line):ink,null,
                    new Rect(width*i+1.5,1.5,Math.Max(0,width-3),14),3,3);
                dc.Pop();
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
