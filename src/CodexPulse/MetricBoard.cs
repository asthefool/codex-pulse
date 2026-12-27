using System.Windows.Automation;
using static CodexPulse.UI;
namespace CodexPulse;

// 概览与设置预览使用相同的换行规则。未排满的一行按卡片权重填满余量。
static class MetricGrid
{
    internal static IEnumerable<string[]> Rows(PanelLayout layout)
    {
        var row=new List<string>();
        int used=0;
        foreach(string id in layout.Visible("metrics")){
            int span=layout.Span(id);
            if(used+span>12){
                yield return [..row];
                row.Clear();
                used=0;
            }
            row.Add(id);
            used+=span;
        }
        if(row.Count!=0)yield return [..row];
    }

    internal static Grid Row(PanelLayout layout,string[] row,Func<string,FrameworkElement> create,double gap=7)
    {
        var cells=new List<(double,UIElement)>();
        foreach(string id in row){
            if(cells.Count>0)cells.Add((gap,Gap(1)));
            cells.Add((-layout.Span(id),create(id)));
        }
        return Cells([..cells]);
    }
}

sealed class MetricBoard : StackPanel
{
    // 跨编辑器重建保留选中项，焦点只在用户主动操作时跟随，不写进布局。
    internal sealed class Selection
    {
        internal string Id="";
        internal bool Focus;
    }

    const string Guide="拖动交换，拖右下角调宽 · 每行 12 栏，自动补齐";
    static readonly int[] spans=[3,4,6,12];
    static LayoutGroup Metrics=>PanelLayout.Catalog["metrics"];
    readonly PanelLayout layout;
    readonly Action<PanelLayout> apply;
    readonly Selection selection;
    readonly string[] order;
    readonly StackPanel preview=Stack();
    readonly Border tools=new();
    readonly TextBlock hint=T(Guide,11,Secondary);
    readonly Dictionary<string,Border> cards=[];
    string Selected=>selection.Id;
    int Index=>Array.IndexOf(order,Selected);
    Point origin;
    string? target;
    bool resizing;
    int pendingSpan;

    public MetricBoard(PanelLayout layout,Action<PanelLayout> apply,Selection? selection=null)
    {
        this.layout=layout;
        this.apply=apply;
        this.selection=selection??new();
        order=layout.Visible("metrics");
        if(Index<0)this.selection.Id=order[0];
        Children.Add(Pair(Row(H("指标卡"),Gap(6),T("示例",11,Secondary)),hint));
        Children.Add(Gap(8));
        Children.Add(preview);
        Children.Add(Gap(8));
        Children.Add(tools);
        Render(layout);
        Toolbar();
        var choices=new WrapPanel{Margin=new(0,2,0,0)};
        foreach(var (key,label) in Metrics.Items){
            if(order.Contains(key))continue;
            var add=Btn("+  "+label,()=>Commit(layout.With("metrics",[..order,key]),key),true);
            add.Margin=new(0,6,6,0);
            AutomationProperties.SetName(add,"添加"+label);
            choices.Children.Add(add);
        }
        if(choices.Children.Count>0)Children.Add(choices);
        Focusable=true;
        KeyboardNavigation.SetIsTabStop(this,false);
        PreviewKeyDown+=(_,e)=>{
            if(!IsMouseCaptured)return;
            e.Handled=true;
            if(e.Key==Key.Escape)ReleaseMouseCapture();
        };
        Loaded+=(_,_)=>{
            if(!this.selection.Focus)return;
            this.selection.Focus=false;
            cards[Selected].Focus();
        };
        MouseMove+=(_,e)=>{if(IsMouseCaptured)Drag(e.GetPosition(this));};
        MouseLeftButtonUp+=(_,e)=>{
            if(!IsMouseCaptured)return;
            e.Handled=true;
            Drag(e.GetPosition(this));
            var next=target;
            int span=pendingSpan;
            pendingSpan=layout.Span(Selected);
            ReleaseMouseCapture();
            if(next!=null)Swap(Array.IndexOf(order,next));
            else Resize(span);
        };
        LostMouseCapture+=(_,e)=>{
            if(!ReferenceEquals(this,e.OriginalSource))return;
            hint.Text=Guide;
            target=null;
            if(pendingSpan!=layout.Span(Selected))Render(layout);
            else Paint();
            if(IsKeyboardFocused)cards[Selected].Focus();
        };
    }

    void Render(PanelLayout draft)
    {
        preview.Children.Clear();
        cards.Clear();
        foreach(var row in MetricGrid.Rows(draft)){
            if(preview.Children.Count>0)preview.Children.Add(Gap(6));
            preview.Children.Add(MetricGrid.Row(draft,row,id=>Card(id,draft.Span(id)),6));
        }
        Paint();
    }

    void Paint()
    {
        foreach(var (id,card) in cards){
            bool selected=id==Selected || id==target;
            card.BorderBrush=B(selected?Accent:Line);
            card.Background=B(id==target?SelectedHover:selected?SelectedFill:card.IsMouseOver?Hover:Surface);
        }
    }

    Border Card(string id,int span)
    {
        var (value,unit)=id switch {
            "speed"=>("80.7","tok/s"),"ttft"=>("7.9","s"),"avg"=>("72.1","tok/s"),
            "cost"=>("$0.052",""),"turn"=>("68.3","tok/s"),"hit"=>("91.5%",""),_=>("4.73M","")
        };
        string label=Metrics.Label(id);
        var color=unit=="tok/s"?StatusStrip.ColorFor(StatusStrip.Tone.Fast):Ink;
        var suffix=T(unit,11,Muted);
        suffix.VerticalAlignment=VerticalAlignment.Bottom;
        suffix.Margin=new(3,0,0,3);
        var number=new Viewbox{Child=Row(T(value,19,color,true),suffix),Height=25,
            StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Left};
        var body=Stack(T(label,12,Muted),Gap(2),number);
        body.Margin=new(9,7,11,8);
        var handle=new Border{Width=22,Height=22,Background=Brushes.Transparent,Cursor=Cursors.SizeWE,
            VerticalAlignment=VerticalAlignment.Bottom,HorizontalAlignment=HorizontalAlignment.Right,
            Child=Icon("M6 13 L13 6 M10 13 L13 10",Slate)};
        var card=cards[id]=Box(new Grid{Children={body,handle}},Surface,0,ControlRadius,true);
        card.Cursor=Cursors.Hand;
        card.Focusable=true;
        AutomationProperties.SetName(card,$"{label}，示例，{span} 栏");
        card.ToolTip=$"{label} · 占 {span} 栏，每行 12 栏，不满一行时按比例填满。\n左右键调整顺序，上下键调宽或调窄，Delete 移除。";
        card.MouseEnter+=(_,_)=>Paint();
        card.MouseLeave+=(_,_)=>Paint();
        void Select(){
            if(Selected==id)return;
            selection.Id=id;
            Paint();
            Toolbar();
        }
        card.GotKeyboardFocus+=(_,_)=>Select();
        card.MouseLeftButtonDown+=(_,e)=>{
            e.Handled=true;
            card.Focus();
            Select();
            resizing=new Rect(handle.RenderSize).Contains(e.GetPosition(handle));
            pendingSpan=span;
            origin=e.GetPosition(this);
            CaptureMouse();
        };
        card.KeyDown+=(_,e)=>{
            if(IsMouseCaptured)return;
            switch(e.Key){
                case Key.Left: Swap(Index-1);break;
                case Key.Right: Swap(Index+1);break;
                case Key.Up: case Key.Down:
                    Resize(spans[Math.Clamp(Array.IndexOf(spans,span)+(e.Key==Key.Up?1:-1),0,spans.Length-1)]);
                    break;
                case Key.Delete: Remove();break;
                default:return;
            }
            e.Handled=true;
        };
        return card;
    }

    // 捕获在外层。试排换行会更换卡片，松开前不写偏好，丢失捕获时复原。
    void Drag(Point at)
    {
        if(resizing){
            double width=layout.Span(Selected)+(at.X-origin.X)*12/Math.Max(1,ActualWidth);
            int span=spans.MinBy(x=>Math.Abs(x-width));
            if(span==pendingSpan)return;
            pendingSpan=span;
            hint.Text=$"松开设为 {span} 栏 · 每行 12 栏";
            if(IsKeyboardFocusWithin)Focus();
            Render(layout.WithSpan(Selected,span));
            return;
        }
        var next=cards.FirstOrDefault(item=>item.Key!=Selected &&
            new Rect(item.Value.TranslatePoint(new Point(),this),item.Value.RenderSize).Contains(at)).Key;
        if(next==target)return;
        target=next;
        hint.Text=target==null?Guide:$"松开与「{Metrics.Label(target)}」交换";
        Paint();
    }

    void Toolbar()
    {
        Border ActionButton(string text,Action action,bool enabled){
            var button=Btn(text,action,false,null,Hover,Line);
            button.IsEnabled=enabled;
            button.Opacity=enabled?1:.45;
            AutomationProperties.SetName(button,text+Metrics.Label(Selected));
            return button;
        }
        var widths=Segments(["3 栏","4 栏","6 栏","12 栏"],Array.IndexOf(spans,layout.Span(Selected)),
            (i,_)=>Resize(spans[i]),itemWidth:44);
        tools.Child=Pair(Row(T(Metrics.Label(Selected),12,Ink,true),Gap(8),widths),
            Row(ActionButton("前移",()=>Swap(Index-1),Index>0),Gap(4),
                ActionButton("后移",()=>Swap(Index+1),Index<order.Length-1),Gap(4),
                ActionButton("移除",Remove,order.Length>1)));
    }

    void Swap(int index)
    {
        if(index<0 || index>=order.Length || index==Index)return;
        string[] next=[..order];
        (next[Index],next[index])=(next[index],Selected);
        Commit(layout.With("metrics",next),Selected);
    }
    void Resize(int span)
    {
        if(span!=layout.Span(Selected))Commit(layout.WithSpan(Selected,span),Selected);
    }
    void Remove()
    {
        if(order.Length<2)return;
        var next=order.Where(id=>id!=Selected).ToArray();
        Commit(layout.With("metrics",next),next[Math.Min(Index,next.Length-1)]);
    }
    void Commit(PanelLayout next,string id)
    {
        selection.Id=id;
        selection.Focus=IsKeyboardFocusWithin;
        apply(next);
    }
}
