using System.Windows.Automation;
using static CodexPulse.UI;
namespace CodexPulse;

sealed partial class CallTable
{
    // null 表示不限制，空字符串是日志中确实没有记录的模型或档位。
    enum Facet { Source, Model, Level }
    readonly Border[] pickers=new Border[3];
    readonly Canvas overlay=new();
    Border? openPicker;
    internal bool MenuOpen=>openPicker!=null;
    readonly string?[] keys=new string?[3];
    readonly Dictionary<string,int>[] counts=[[],[],[]];
    readonly List<(string? Key,TextBlock Count,Border Row)> menuRows=[];
    static readonly string[] order=["none","minimal","low","medium","high","xhigh","ultra","persistent",""];
    string Label(Facet facet,string? key)=>facet switch{
        Facet.Source=>key==null?"全部来源":index.Labels.GetValueOrDefault(key,"已离开"),
        Facet.Model=>key==null?"全部模型":ModelName(key),
        _=>key==null?"全部等级":Level(key)
    };
    string Tip(Facet facet,string? key,int n)=>$"{Label(facet,key)} · {n:N0} 次调用"+
        (facet==Facet.Source && key!=null?"\n"+index.Names.GetValueOrDefault(key):"");

    CallStep[] FilterCalls()
    {
        foreach(var map in counts)map.Clear();
        foreach(var id in index.Labels.Keys)counts[0][id]=0;
        var result=new List<CallStep>();
        foreach(var step in index.Steps){
            var call=step.Call;
            var p=call.Profile;
            counts[1].TryAdd(p.Model,0);
            counts[2].TryAdd(p.Effort,0);
            if(filtered && !Flag(CacheShade(call.U.Hit),CostShade(UsageCost.ForCall(call)),step.Timing))continue;
            bool source=keys[0]==null || keys[0]==step.Source.Id;
            bool model=keys[1]==null || keys[1]==p.Model;
            bool level=keys[2]==null || keys[2]==p.Effort;
            if(model && level)counts[0][step.Source.Id]++;
            if(source && level)counts[1][p.Model]++;
            if(source && model)counts[2][p.Effort]++;
            if(source && model && level)result.Add(step);
        }
        for(int i=0;i<3;i++){
            if(keys[i] is string key)counts[i].TryAdd(key,0);
            PaintPicker((Facet)i);
        }
        if(openPicker!=null){
            int i=Array.IndexOf(pickers,openPicker);
            foreach(var (key,count,row) in menuRows){
                int n=key==null?counts[i].Values.Sum():counts[i].GetValueOrDefault(key);
                count.Text=$"{n:N0}";
                row.ToolTip=Tip((Facet)i,key,n);
            }
        }
        return result.ToArray();
    }

    Border Picker(Facet facet)
    {
        var button=Btn(Label(facet,null),()=>ToggleMenu(facet),false,null,"#00000000","#00000000");
        button.Padding=new(0);
        button.Height=30;
        button.VerticalAlignment=VerticalAlignment.Center;
        button.KeyDown+=(_,e)=>{
            if(e.Key!=Key.Down)return;
            if(openPicker!=button)ToggleMenu(facet);
            e.Handled=true;
        };
        return button;
    }

    void PaintPicker(Facet facet)
    {
        var picker=pickers[(int)facet];
        string? key=keys[(int)facet];
        string label=Label(facet,key);
        bool opened=openPicker==picker;
        if(picker.Tag is ValueTuple<string?,bool> state && state==(label,opened))return;
        picker.Tag=(label,opened);
        string ink=key!=null || opened?Accent:Muted;
        var text=T(facet==Facet.Model && key!=null?label.Replace("GPT-",""):label,LabelSize,ink);
        var arrow=new System.Windows.Shapes.Path{
            Width=10,Height=7,Data=Geometry.Parse(opened?"M1 5 L5 1 L9 5":"M1 1 L5 5 L9 1"),
            Stroke=B(ink),StrokeThickness=1.4,StrokeLineJoin=PenLineJoin.Round,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
            VerticalAlignment=VerticalAlignment.Center,Margin=new(4,0,0,0)};
        bool active=key!=null || opened;
        string rest=active?SelectedFill:Surface;
        var face=Box(Pair(text,arrow),rest,0,9,true);
        face.BorderBrush=B(active?(Dark?"#385E85":"#C8DFFA"):(Dark?"#40434A":"#DFE3EA"));
        face.Padding=new(9,0,9,0);
        face.MouseEnter+=(_,_)=>Motion.Soft(face,active?SelectedHover:Hover);
        face.MouseLeave+=(_,_)=>Motion.Soft(face,rest);
        picker.Child=face;
        picker.ToolTip=label;
        AutomationProperties.SetName(picker,(facet switch{Facet.Source=>"来源筛选，",Facet.Model=>"模型筛选，",_=>"思考等级筛选，"})+label);
    }

    void CloseMenu()
    {
        if(openPicker==null)return;
        var picker=openPicker;
        openPicker=null;
        menuRows.Clear();
        overlay.Children.Clear();
        PaintPicker((Facet)Array.IndexOf(pickers,picker));
    }

    // 弹层留在嵌入窗口内，避免独立 Popup 被宿主当作外部点击。
    void ToggleMenu(Facet facet)
    {
        var picker=pickers[(int)facet];
        bool close=openPicker==picker;
        CloseMenu();
        if(close)return;
        (Viewer as WheelScroll)?.Stop();
        openPicker=picker;
        string? current=keys[(int)facet];
        PaintPicker(facet);
        var map=counts[(int)facet];
        var options=Stack();
        Border? active=null;
        void AddOption(string? key,int n)
        {
            bool on=current==key;
            string label=Label(facet,key);
            var item=Btn(label,()=>{
                if(options.IsKeyboardFocusWithin)picker.Focus();
                if(current==key){CloseMenu();return;}
                keys[(int)facet]=key;
                Choose(filtered,0,jump:true);
            },on);
            if(on)active=item;
            item.Height=33;item.Padding=new(6,0,8,0);
            var mark=new System.Windows.Shapes.Path{
                Data=Geometry.Parse("M1 6 L4.5 9.5 L11 2"),Stroke=B(Accent),StrokeThickness=1.6,
                StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
                Width=13,Height=12,Opacity=on?1:0,VerticalAlignment=VerticalAlignment.Center,
                HorizontalAlignment=HorizontalAlignment.Left};
            var amount=T($"{n:N0}",12.5,on?Accent:Muted);
            amount.Margin=new(8,0,0,0);
            item.Child=Cells((19,mark),(-1,T(label,13,on?Accent:Ink,on)),(0,amount));
            item.ToolTip=Tip(facet,key,n);
            menuRows.Add((key,amount,item));
            item.KeyDown+=(_,e)=>{
                if(e.Key is not (Key.Down or Key.Up))return;
                int index=options.Children.IndexOf(item);
                int target=Math.Clamp(index+(e.Key==Key.Down?1:-1),0,options.Children.Count-1);
                var row=(Border)options.Children[target];
                row.Focus();row.BringIntoView();e.Handled=true;
            };
            options.Children.Add(item);
        }
        AddOption(null,map.Values.Sum());
        static int Position(string key){
            int index=Array.IndexOf(order,key);
            return index<0?order.Length:index;
        }
        IEnumerable<string> optionsInOrder=facet switch{
            Facet.Model=>map.Keys.OrderByDescending(k=>map[k]).ThenBy(k=>k),
            Facet.Level=>map.Keys.OrderBy(Position).ThenBy(k=>k),
            _=>map.Keys
        };
        foreach(var key in optionsInOrder)AddOption(key,map[key]);
        var scroll=new WheelScroll{Template=Viewer.Template,Content=options,Focusable=false,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            MaxHeight=Math.Min(264,Math.Max(40,overlay.ActualHeight-60)),Padding=new(0,0,8,0),Margin=new(0,0,-6,0)};
        var box=Box(scroll,Surface,5,10,true);
        scroll.Attach(box);
        box.Width=facet==Facet.Model?222:176;
        box.Effect=new System.Windows.Media.Effects.DropShadowEffect{
            BlurRadius=15,ShadowDepth=3,Direction=270,Opacity=Dark?.45:.15};
        var at=picker.TranslatePoint(new Point(0,picker.ActualHeight),overlay);
        Canvas.SetLeft(box,Math.Min(at.X,Math.Max(0,overlay.ActualWidth-box.Width-4)));
        Canvas.SetTop(box,at.Y+4);
        overlay.Children.Add(box);
        if(active!=null){
            if(picker.IsKeyboardFocused)active.Focus();
            int index=options.Children.IndexOf(active);
            if(index>=scroll.MaxHeight/33)scroll.ScrollToVerticalOffset((index+1)*33-scroll.MaxHeight);
        }
        if(IsLoaded && Motion.On)Motion.Reveal(box);
    }
}
