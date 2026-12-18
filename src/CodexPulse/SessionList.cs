using static CodexPulse.UI;
using System.Windows.Automation;
using Shape=System.Windows.Shapes.Path;
namespace CodexPulse;

// 当前聊天固定在列表上方。选定其他会话只改变面板的查看对象。
sealed class SessionList : ListPage
{
    readonly Action<string> open;
    readonly Dictionary<string,Tile> tiles=[];
    readonly TextBlock count=T("",12,Muted), heading=H("本地会话");
    readonly Border current;
    readonly Tile active;
    readonly StackPanel empty;
    internal string? ActiveId=>current.Visibility==Visibility.Visible?active.Id:null;
    internal int Count=>tiles.Count;

    public SessionList(ScrollViewer viewer,Action<string> choose,bool localOnly=false):base(viewer,51)
    {
        open=choose;
        active=new Tile(true,open);
        current=Sheet(active,1);
        current.Margin=new(0,0,0,8);
        SetDock(current,Dock.Top);
        Children.Add(current);

        var note=T(localOnly?"选择会话，查看概览和调用明细":"点击固定查看，不切换当前聊天",12,Muted);
        var label=Pair(Row(heading,Gap(7),count),note);
        label.Margin=new(8,3,8,10);
        var header=Stack(label,new Border{Height=1,Background=B(Line)},Gap(3));
        SetDock(header,Dock.Top);
        var title=H("暂无其他会话");
        title.HorizontalAlignment=HorizontalAlignment.Center;
        empty=Stack(Glyph(Tile.Chat,Slate),Gap(9),title,Gap(7),T("打开本地聊天后，记录会出现在这里。",12,Muted));
        empty.VerticalAlignment=VerticalAlignment.Center;
        empty.HorizontalAlignment=HorizontalAlignment.Center;
        var list=Sheet(new DockPanel{Children={header,new Grid{Children={Viewer,empty}}}},0);
        list.Padding=new(6,9,6,6);
        Children.Add(list);
    }

    public void Update(Frame frame,string? pinned,bool entering)
    {
        var byId=frame.All.ToDictionary(s=>s.Info.Id);
        var counts=frame.All.Where(s=>s.Info.Parent!="").GroupBy(s=>s.Info.Parent).ToDictionary(g=>g.Key,g=>g.Count());
        var currentSession=frame.Current;
        bool keep=!entering && ActiveId==currentSession?.Info.Id && (Viewer.IsMouseOver || Viewer.VerticalOffset>0 || Viewer.IsKeyboardFocusWithin);
        void Set(Tile row,Snapshot s)=>row.Update(s,byId.GetValueOrDefault(s.Info.Parent)?.Info.Name,
            counts.GetValueOrDefault(s.Info.Id),s.Info.Id==pinned);

        if(currentSession!=null)Set(active,currentSession);
        current.Visibility=currentSession==null?Visibility.Collapsed:Visibility.Visible;
        heading.Text=currentSession==null?"本地会话":"其他会话";

        foreach(string id in tiles.Keys.Where(id=>!byId.ContainsKey(id)||id==frame.Active).ToArray()){
            rows.Children.Remove(tiles[id]);tiles.Remove(id);
        }
        // 浏览期间只更新行内数字和状态，避免一次写入让鼠标下的会话突然换位。
        int i=0;
        foreach(var s in frame.All.Where(s=>s.Info.Id!=frame.Active).OrderByDescending(s=>s.Busy).ThenByDescending(s=>s.Last)){
            if(!tiles.TryGetValue(s.Info.Id,out var tile)){
                tile=tiles[s.Info.Id]=new Tile(false,open);
                rows.Children.Insert(keep?rows.Children.Count:i,tile);
            }else if(!keep && rows.Children[i]!=tile){
                rows.Children.Remove(tile);rows.Children.Insert(i,tile);
            }
            Set(tile,s);
            i++;
        }
        count.Text=$"{i:N0}";
        empty.Visibility=i==0?Visibility.Visible:Visibility.Collapsed;
        bool loading=frame.Issue=="正在读取本机会话";
        ((TextBlock)empty.Children[2]).Text=loading?"正在载入会话":currentSession==null?"暂无本地会话":"暂无其他会话";
        ((TextBlock)empty.Children[4]).Text=loading?"首次读取可能需要几秒钟。":
            currentSession!=null?"有更多本地会话后，记录会出现在这里。":
            frame.MissingFiles>0?$"有 {frame.MissingFiles:N0} 条索引找不到对应的本地记录。":
            "在 Codex 中打开本地聊天后，记录会出现在这里。";
        FitRows();
    }

    static Shape Glyph(string path,string color)=>new(){
        Data=Geometry.Parse(path),Width=16,Height=16,Stroke=B(color),StrokeThickness=1.35,
        StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,
        VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};

    sealed class Tile : Border
    {
        internal const string Chat="M3 2 H13 Q15 2 15 4 V10 Q15 12 13 12 H7 L3 15 V12 Q1 12 1 10 V4 Q1 2 3 2 M5 6 H11 M5 9 H8";
        const string Branch="M4 5 V10 Q4 13 7 13 H10 M4 5 V6 H10 M2 3 A2 2 0 1 0 6 3 A2 2 0 1 0 2 3 M10 6 A2 2 0 1 0 14 6 A2 2 0 1 0 10 6 M10 13 A2 2 0 1 0 14 13 A2 2 0 1 0 10 13";
        const string Target="M2 8 A6 6 0 1 0 14 8 A6 6 0 1 0 2 8 M6 8 A2 2 0 1 0 10 8 A2 2 0 1 0 6 8";
        const string Pin="M7 2 L14 9 M8 3 L4 7 L2 7 L9 14 L9 12 L13 8 M5.5 10.5 L1.5 14.5";
        readonly TextBlock name=H("会话"), role=T("项目",12,Muted), amount=T("",13,Ink,true), model=T("",12,Muted), time=T("",12,Muted);
        readonly TextBlock state=T("已完成",12,Muted);
        readonly Border dot=new(){Width=6,Height=6,CornerRadius=new(3)};
        readonly Shape symbol,pin=Glyph(Pin,Accent);
        readonly Border badge;
        readonly bool current;
        readonly TextBlock marker=T("当前会话",12,Accent,true);
        bool fixedHere,agent,busy;
        Snapshot? shown;
        string? owner;
        int childCount;
        public string Id {get;private set;}="";
        public Tile(bool main,Action<string> open)
        {
            current=main;
            Cursor=Cursors.Hand;Focusable=true;CornerRadius=new(main?11:8);
            symbol=Glyph(main?Target:Chat,main?Accent:Muted);
            pin.Opacity=0;
            badge=Box(new Grid{Children={symbol,pin}},main?Surface:Hover,0,8);
            badge.Width=badge.Height=main?16:30;
            badge.VerticalAlignment=VerticalAlignment.Center;
            badge.HorizontalAlignment=HorizontalAlignment.Left;
            amount.FontWeight=FontWeights.SemiBold;
            amount.Margin=new(10,0,0,0);
            amount.TextAlignment=TextAlignment.Right;
            role.Margin=new(0,0,9,0);
            time.TextAlignment=TextAlignment.Right;
            time.Margin=new(12,0,0,0);
            model.MaxWidth=162;
            var status=Row(dot,Gap(5),state);
            var meta=Pair(role,Row(model,time));
            if(main){
                Padding=new(13,9,13,10);
                name.FontSize=14;amount.FontSize=16;
                var total=Row(amount,Gap(4),T("tokens",12,Muted));
                Child=Stack(Pair(Row(badge,Gap(5),marker),status),Gap(5),Pair(name,total),Gap(4),meta);
            }else{
                Padding=new(8,0,8,0);
                amount.MinWidth=64;
                status.Margin=new(8,0,0,0);
                var data=Stack(Pair(name,Row(status,amount)),Gap(4),meta);
                data.VerticalAlignment=VerticalAlignment.Center;
                Child=Cells((40,badge),(-1,data));
            }
            MouseEnter+=(_,_)=>Paint(true,true);MouseLeave+=(_,_)=>Paint(true,false);
            IsKeyboardFocusedChanged+=(_,_)=>Paint(true);
            MouseLeftButtonUp+=(_,a)=>{a.Handled=true;open(Id);};
            KeyDown+=(_,a)=>{if(a.Key is Key.Enter or Key.Space){a.Handled=true;open(Id);}};
        }
        void Paint(bool animate,bool? entered=null)
        {
            bool over=(entered??IsMouseOver) || IsKeyboardFocused;
            string fill=fixedHere?over?SelectedHover:SelectedFill:over?Hover:Surface;
            if(animate && Motion.On && IsLoaded){
                Motion.Soft(this,fill);
                Motion.Fade(pin,over||fixedHere?1:0,110);
                Motion.Fade(symbol,over||fixedHere?0:1,95);
            }else{
                Background=B(fill);pin.Opacity=over||fixedHere?1:0;symbol.Opacity=1-pin.Opacity;
            }
            string shade=current?fill:over||fixedHere?SelectedFill:agent?(Dark?"#342F46":"#F1EEFC"):Hover;
            if(animate && IsLoaded)Motion.Soft(badge,shade);else badge.Background=B(shade);
        }
        public void Update(Snapshot s,string? parent,int children,bool pinned)
        {
            if(ReferenceEquals(shown,s) && owner==parent && childCount==children && busy==s.Busy && fixedHere==pinned)return;
            shown=s;owner=parent;childCount=children;busy=s.Busy;
            bool isAgent=s.Info.Parent!="";
            if(Id=="" || Id!=s.Info.Id || agent!=isAgent || fixedHere!=pinned){
                Id=s.Info.Id;fixedHere=pinned;agent=isAgent;
                if(!current){
                    symbol.Data=Geometry.Parse(agent?Branch:Chat);
                    symbol.Stroke=B(agent?Purple:Muted);
                }
                Paint(false);
            }
            marker.Text=pinned?"当前会话  ·  已固定":"当前会话";
            name.Text=string.IsNullOrWhiteSpace(s.Info.Name)?"未命名会话":s.Info.Name;
            name.ToolTip=name.Text;
            var project=string.IsNullOrWhiteSpace(s.Info.Project)?"本地会话":s.Info.Project;
            role.Text=agent?"子代理 · "+(parent??"父会话未保留"):project;
            if(children>0)role.Text+=$"  ·  {children} 个子代理";
            role.ToolTip=role.Text;
            role.Foreground=B(agent?Purple:Muted);
            amount.Text=K(s.Total.Total);
            amount.ToolTip=$"{s.Total.Total:N0} tokens";
            model.Text=Model(s);
            model.ToolTip=model.Text;
            time.Text=s.Last==default?"—":s.Last.ToString("MM/dd HH:mm");
            state.Text=Status(s);
            state.Foreground=B(busy?Teal:s.Started!=null?Amber:Muted);
            dot.Background=B(busy?(Dark?"#51D79A":"#17AD70"):s.Started!=null?Amber:Slate);
            AutomationProperties.SetName(this,$"{name.Text}，{role.Text}，{state.Text}，{amount.Text} tokens，{(pinned?"已固定":"固定查看")}");
        }
    }
}
