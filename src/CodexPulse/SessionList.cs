using static CodexPulse.UI;
using System.Windows.Automation;
using Shape=System.Windows.Shapes.Path;
namespace CodexPulse;

// 当前聊天可以独立成卡，也可以留在列表中。固定查看只改变面板的查看对象。
sealed class SessionList : ListPage
{
    const double ListInset=6, RowInset=Inset-ListInset;

    sealed class Display(PanelLayout layout)
    {
        public readonly string[] Sections=layout.Visible("sessions");
        public readonly bool Role=layout.Shows("sessionFields","role");
        public readonly bool Status=layout.Shows("sessionFields","status");
        public readonly bool Tokens=layout.Shows("sessionFields","tokens");
        public readonly bool Model=layout.Shows("sessionFields","model");
        public readonly bool Time=layout.Shows("sessionFields","time");
        public bool TwoLines=>Role || Model;
    }

    readonly Action<string> open;
    readonly Display fields;
    readonly Dictionary<string,Tile> tiles=[];
    readonly TextBlock count=T("",12,Accent,true), heading=H("本地会话");
    readonly Border? current;
    readonly Tile? active;
    readonly StackPanel empty;
    internal string? ActiveId=>current?.Visibility==Visibility.Visible?active?.Id:null;
    internal int Count=>tiles.Count;

    public SessionList(ScrollViewer viewer,Action<string> choose,bool localOnly=false,PanelLayout? layout=null)
        :this(viewer,choose,localOnly,new Display(layout??new PanelLayout())){}

    SessionList(ScrollViewer viewer,Action<string> choose,bool localOnly,Display fields)
        :base(viewer,fields.TwoLines?54:40)
    {
        open=choose;
        this.fields=fields;
        var note=T(localOnly?"选择会话，查看概览和调用明细":"点击固定查看，不切换当前聊天",11.5,Secondary);
        var tally=Box(count,SelectedFill,0,ControlRadius);
        tally.Padding=new(6,1,6,1);
        var label=Pair(Row(Icon(TileContent.Chat),Gap(6),heading,Gap(8),tally),note);
        label.Margin=new(RowInset,2,RowInset,10);
        var header=Stack(label,new Border{Height=1,Background=B(Line),Margin=new(RowInset,0,RowInset,0)},Gap(3));
        SetDock(header,Dock.Top);
        var title=H("暂无其他会话");
        title.HorizontalAlignment=HorizontalAlignment.Center;
        empty=Stack(Icon(TileContent.Chat,Slate),Gap(9),title,Gap(7),T("打开本地聊天后，记录会出现在这里。",12,Muted));
        empty.VerticalAlignment=VerticalAlignment.Center;
        empty.HorizontalAlignment=HorizontalAlignment.Center;
        var list=Sheet(new DockPanel{Children={header,new Grid{Children={Viewer,empty}}}},0);
        list.Padding=new(ListInset,10,ListInset,ListInset);
        // 依显示顺序添加控件，置底时 Tab 键也会先遍历列表。
        var grid=new Grid();
        foreach(string section in fields.Sections){
            var card=list;
            if(section=="current"){
                active=new Tile(true,open,fields);
                card=current=Sheet(active,1);
                current.Margin=grid.Children.Count==0?new(0,0,0,CardGap):new(0,CardGap,0,0);
            }
            Grid.SetRow(card,grid.Children.Count);
            grid.RowDefinitions.Add(new(){Height=card==list?new(1,GridUnitType.Star):GridLength.Auto});
            grid.Children.Add(card);
        }
        Children.Add(grid);
    }

    public void Update(Frame frame,string? pinned,bool entering)
    {
        var byId=frame.All.ToDictionary(s=>s.Info.Id);
        var counts=frame.All.Where(s=>s.Info.Parent!="").GroupBy(s=>s.Info.Parent).ToDictionary(g=>g.Key,g=>g.Count());
        var currentSession=current==null?null:frame.Current;
        bool keep=!entering && ActiveId==currentSession?.Info.Id && (Viewer.IsMouseOver || Viewer.VerticalOffset>0 || Viewer.IsKeyboardFocusWithin);
        void Set(Tile row,Snapshot s)=>row.Update(s,byId.GetValueOrDefault(s.Info.Parent)?.Info.Name,
            counts.GetValueOrDefault(s.Info.Id),s.Info.Id==pinned);

        if(active!=null && currentSession!=null)Set(active,currentSession);
        if(current!=null)current.Visibility=currentSession==null?Visibility.Collapsed:Visibility.Visible;
        heading.Text=currentSession==null?"本地会话":"其他会话";

        string? separate=currentSession?.Info.Id;
        foreach(string id in tiles.Keys.Where(id=>!byId.ContainsKey(id)||id==separate).ToArray()){
            rows.Children.Remove(tiles[id]);tiles.Remove(id);
        }
        // 浏览期间只更新行内数字和状态，避免一次写入让鼠标下的会话突然换位。
        int i=0;
        foreach(var s in frame.All.Where(s=>s.Info.Id!=separate).OrderByDescending(s=>s.Busy).ThenByDescending(s=>s.Last)){
            if(!tiles.TryGetValue(s.Info.Id,out var tile)){
                tile=tiles[s.Info.Id]=new Tile(false,open,fields);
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

    protected override void SetRowVisible(Border row,bool visible)=>((Tile)row).ShowContent(visible);

    // 保留会话的点击目标和键盘顺序，首次接近视口时再创建图标、文字和布局。
    sealed class Tile : Border
    {
        readonly Display fields;
        Snapshot? snapshot;
        string? parent;
        int children;
        bool pinned;
        public string Id=>snapshot?.Info.Id??"";
        public Tile(bool main,Action<string> open,Display fields)
        {
            this.fields=fields;
            Cursor=Cursors.Hand;Focusable=true;
            if(main)Child=new TileContent(true,fields);
            IsKeyboardFocusedChanged+=(_,_)=>{
                if(IsKeyboardFocused){ShowContent(true);BringIntoView();}
                (Child as TileContent)?.Paint(true);
            };
            MouseLeftButtonUp+=(_,a)=>{a.Handled=true;open(Id);};
            KeyDown+=(_,a)=>{if(a.Key is Key.Enter or Key.Space){a.Handled=true;open(Id);}};
        }
        public void Update(Snapshot s,string? owner,int count,bool selected)
        {
            snapshot=s;parent=owner;children=count;pinned=selected;
            if(Child is TileContent {Visibility:Visibility.Visible} content)content.Update(s,parent,children,pinned);
            else if(Child==null)AutomationProperties.SetName(this,s.Info.Name);
        }
        public void ShowContent(bool visible)
        {
            if(!visible){
                if(Child!=null)Child.Visibility=Visibility.Collapsed;
                return;
            }
            if(snapshot==null)return;
            if(Child==null)Child=new TileContent(false,fields);
            Child.Visibility=Visibility.Visible;
            ((TileContent)Child).Update(snapshot,parent,children,pinned);
        }
    }

    sealed class TileContent : Border
    {
        internal const string Chat="M3 2 H13 Q15 2 15 4 V10 Q15 12 13 12 H7 L3 15 V12 Q1 12 1 10 V4 Q1 2 3 2 M5 6 H11 M5 9 H8";
        const string Branch="M4 5 V10 Q4 13 7 13 H10 M4 5 V6 H10 M2 3 A2 2 0 1 0 6 3 A2 2 0 1 0 2 3 M10 6 A2 2 0 1 0 14 6 A2 2 0 1 0 10 6 M10 13 A2 2 0 1 0 14 13 A2 2 0 1 0 10 13";
        const string Target="M2 8 A6 6 0 1 0 14 8 A6 6 0 1 0 2 8 M6 8 A2 2 0 1 0 10 8 A2 2 0 1 0 6 8";
        const string Pin="M7 2 L14 9 M8 3 L4 7 L2 7 L9 14 L9 12 L13 8 M5.5 10.5 L1.5 14.5";
        readonly Display fields;
        readonly TextBlock name=H("会话"), role=T("项目",12,Muted), amount=T("",14,Ink,true), time=T("",11.5,Secondary);
        readonly TextBlock state=T("已完成",11.5,Muted), model=T("",12,Muted), effort=T("",12,Muted);
        readonly Border dot=new(){Width=6,Height=6,CornerRadius=new(3)};
        readonly Shape symbol,pin=Icon(Pin,Accent);
        readonly Border badge;
        readonly bool current;
        readonly TextBlock marker=T("当前会话",13,Accent,true);
        bool fixedHere,agent,busy;
        Snapshot? shown;
        string? owner;
        int childCount;
        public string Id {get;private set;}="";
        public TileContent(bool main,Display fields)
        {
            this.fields=fields;
            current=main;
            CornerRadius=new(main?CardRadius-1:ControlRadius);
            symbol=Icon(main?Target:Chat,main?Accent:Muted);
            pin.Opacity=0;
            badge=Box(new Grid{Children={symbol,pin}},main?Surface:Hover,0,ControlRadius);
            badge.Width=badge.Height=main?16:fields.TwoLines?32:28;
            badge.VerticalAlignment=VerticalAlignment.Center;
            badge.HorizontalAlignment=HorizontalAlignment.Left;
            amount.FontWeight=FontWeights.SemiBold;
            amount.Margin=new(10,0,0,0);
            amount.TextAlignment=TextAlignment.Right;
            role.Margin=new(0,0,9,0);
            time.TextAlignment=TextAlignment.Right;
            time.Margin=new(12,0,0,0);
            if(!fields.Time)time.Visibility=Visibility.Collapsed;
            var status=Row(dot,Gap(5),state);
            status.Margin=new(12,0,0,0);
            if(!fields.Status)status.Visibility=Visibility.Collapsed;
            // 只保留时间时，与状态合并为一行，不为一个时间戳单独占一行。
            var info=fields.TwoLines?status:Row(time,status);
            var data=Stack();
            if(main){
                Padding=new(Inset-1,11,Inset-1,11);
                name.FontSize=15;amount.FontSize=18;
                var total=Row(amount,Gap(4),T("tokens",12,Muted));
                if(!fields.Tokens)total.Visibility=Visibility.Collapsed;
                data.Children.Add(Pair(Row(badge,Gap(6),marker),info));
                data.Children.Add(Gap(6));
                data.Children.Add(Pair(name,total));
                Child=data;
            }else{
                Padding=new(RowInset,0,RowInset,0);
                amount.MinWidth=64;
                if(!fields.Tokens)amount.Visibility=Visibility.Collapsed;
                data.Children.Add(Pair(name,Row(info,amount)));
                data.VerticalAlignment=VerticalAlignment.Center;
                Child=Cells((badge.Width+10,badge),(-1,data));
            }
            if(fields.TwoLines){
                // 长模型名只裁名称，思考档位保留在右侧。关闭项目后让模型靠左并用满余下空间。
                var profile=Pair(model,effort);
                if(!fields.Model)profile.Visibility=Visibility.Collapsed;
                if(fields.Role){
                    profile.MaxWidth=190;
                    profile.HorizontalAlignment=HorizontalAlignment.Right;
                }else profile.HorizontalAlignment=HorizontalAlignment.Left;
                data.Children.Add(Gap(4));
                data.Children.Add(fields.Role?Pair(role,Row(profile,time)):Pair(profile,time));
            }
            MouseEnter+=(_,_)=>Paint(true,true);MouseLeave+=(_,_)=>Paint(true,false);
        }
        public void Paint(bool animate,bool? entered=null)
        {
            bool over=(entered??IsMouseOver) || Parent is Tile {IsKeyboardFocused:true};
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
            amount.Text=Recorded(s.Total.Total,s.Total.MissingTotals);
            amount.ToolTip=s.Total.MissingTotals==0?$"{s.Total.Total:N0} tokens":
                $"有 {s.Total.MissingTotals:N0} 步未记录总量，仅合计已知用量。";
            var profile=s.Started!=null?s.ActiveProfile:s.Latest?.Profile;
            model.Text=profile is {} p?ModelName(p.Model):"—";
            effort.Text=profile is {} entry?$" ({Level(entry.Effort)})":"";
            model.ToolTip=effort.ToolTip=model.Text+effort.Text;
            time.Text=s.Last==default?"—":s.Last.ToString("MM/dd HH:mm");
            state.Text=Status(s);
            state.Foreground=B(busy?Teal:s.Started!=null?Amber:Muted);
            dot.Background=B(busy?(Dark?"#51D79A":"#17AD70"):s.Started!=null?Amber:Slate);
            AutomationProperties.SetName(Parent,name.Text+(fields.Role?"，"+role.Text:"")+
                (fields.Status?"，"+state.Text:"")+(fields.Tokens?$"，{amount.Text} tokens":"")+
                (fields.Model?"，"+model.Text+effort.Text:"")+(fields.Time?"，"+time.Text:"")+
                (pinned?"，已固定":"，固定查看"));
        }
    }
}
