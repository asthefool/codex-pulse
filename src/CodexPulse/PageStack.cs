namespace CodexPulse;

// 固定表头和详情区，只有中间的记录参与滚动。
abstract class ListPage : DockPanel
{
    public ScrollViewer Viewer {get;}
    protected readonly StackPanel rows=new(){UseLayoutRounding=false};
    internal StackPanel Rows=>rows;
    readonly double minimum;
    protected ListPage(ScrollViewer viewer,double minimum)
    {
        Viewer=viewer;
        this.minimum=minimum;
        Viewer.Content=rows;
        Viewer.SizeChanged+=(_,_)=>FitRows();
        Viewer.ScrollChanged+=(_,a)=>{if(a.ViewportHeightChange!=0)FitRows();};
    }
    // 让首屏恰好容纳整数行，按物理像素累计舍入，避免高缩放时尾行只露半截。
    protected void FitRows()
    {
        if(rows.Visibility!=Visibility.Visible)return;
        double height=Viewer.ViewportHeight;
        if(height<minimum)return;
        int n=Math.Max(1,(int)(height/minimum));
        double scale=VisualTreeHelper.GetDpi(this).DpiScaleY;
        double Edge(int i)=>Math.Round(i*Math.Floor(height*scale+.001)/n)/scale;
        for(int i=0;i<rows.Children.Count;i++)((FrameworkElement)rows.Children[i]).Height=Edge(i+1)-Edge(i);
    }
}

// 在同一个详情窗口内保留各页的布局。每个标签最多占一个视口，隐藏页不响应输入。
sealed class PageStack : Grid
{
    sealed record Entry(Border Page, Frame Data, Snapshot? Selected, DateTime Built);
    readonly Dictionary<int,Entry> entries = [];
    bool dark = UI.Dark;
    int activeTab;
    public Border Current { get; private set; } = null!;
    public bool Has(int tab) => entries.ContainsKey(tab);
    public UIElement? Body(int tab)=>entries.GetValueOrDefault(tab)?.Page.Child;
    public ScrollViewer Viewer=>Current.Child is ListPage list?list.Viewer:(ScrollViewer)Current.Child;

    public PageStack()
    {
        // 滚动条借用右侧 8 DIP。保留拖动区，同时裁掉滑出窗口的内容。
        SizeChanged += (_, _) => Clip = new RectangleGeometry(new Rect(0, 0, ActualWidth + 8, ActualHeight));
    }

    public void SetTheme(bool value)
    {
        if (dark == value) return;
        dark = value;
        entries.Clear();
        Children.Clear();
        Current = null!;
    }

    public bool CanShow(int tab, Snapshot? selected)
    {
        if (!entries.TryGetValue(tab, out var entry)) return false;
        // 跨会话、跨日期时直接构建对应内容，避免误呈现另一个会话的读数。
        return tab switch {
            0 or 1 => entry.Selected?.Info.Id == selected?.Info.Id,
            2 => entry.Built.Date == DateTime.Today && entry.Built.Hour == DateTime.Now.Hour,
            _ => true
        };
    }

    public bool NeedsRefresh(Frame frame, Snapshot? selected)
    {
        var entry = entries[activeTab];
        return activeTab switch {
            0 => !ReferenceEquals(selected, entry.Selected),
            1 => !ReferenceEquals(frame, entry.Data) ||
                 (selected?.Busy == true && (DateTime.Now - entry.Built).TotalSeconds >= 1),
            2 or 3 => !ReferenceEquals(frame, entry.Data),
            _ => false
        };
    }

    public void Updated(int tab,Frame frame, Snapshot? selected)
    {
        entries[tab] = entries[tab] with { Data=frame, Selected=selected, Built=DateTime.Now };
    }

    public void Replace(int tab, Border page, Frame data, Snapshot? selected)
    {
        if (entries.TryGetValue(tab, out var old)) Children.Remove(old.Page);
        entries[tab] = new(page, data, selected, DateTime.Now);
        page.Opacity = 0;
        page.IsHitTestVisible = false;
        page.Focusable = false;
        System.Windows.Input.KeyboardNavigation.SetTabNavigation(page, System.Windows.Input.KeyboardNavigationMode.None);
        Children.Add(page);
    }

    public void Show(int tab, bool slide)
    {
        var previous = Current;
        int direction = tab > activeTab ? 1 : -1;
        activeTab = tab;
        Current = entries[tab].Page;
        if (slide && Viewer.VerticalOffset>0) Viewer.ScrollToTop();
        if (slide && previous?.Parent == this && previous.Opacity < .5)
            previous = entries.Values.Select(e => e.Page).Where(p => p != Current)
                .MaxBy(p => p.Opacity) ?? previous;
        bool animate = slide && Motion.On && previous?.Parent == this && previous != Current;
        foreach (var entry in entries.Values)
        {
            var page = entry.Page;
            bool active = page == Current;
            page.IsHitTestVisible = active;
            System.Windows.Input.KeyboardNavigation.SetTabNavigation(page, active
                ? System.Windows.Input.KeyboardNavigationMode.Continue
                : System.Windows.Input.KeyboardNavigationMode.None);
            if (animate && (active || page == previous)) continue;
            page.BeginAnimation(OpacityProperty, null);
            page.Opacity = active ? 1 : 0;
            page.RenderTransform = Transform.Identity;
        }
        if (animate) Motion.Turn(Current, previous!, direction);
    }
}
