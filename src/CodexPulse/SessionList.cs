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
    readonly Stack<Tile> spare=[];
    readonly Dictionary<string,Snapshot> byId=[];
    readonly Dictionary<string,int> counts=[];
    List<Snapshot> matches=[],buffer=[];
    readonly HashSet<string> included=[];
    readonly Border picker=new();
    readonly TextBox? input;
    Frame? latest;
    string? lastPin;
    string[] terms=[];
    int kind;
    readonly TextBlock count=T("",12,Accent,true), heading=H("本地会话");
    readonly Border? current;
    readonly Tile? active;
    readonly StackPanel empty;
    internal string? ActiveId=>current?.Visibility==Visibility.Visible?active?.Id:null;
    internal int Count=>matches.Count;

    public SessionList(ScrollViewer viewer,Action<string> choose,bool searchable=false,PanelLayout? layout=null)
        :this(viewer,choose,searchable,new Display(layout??new PanelLayout())){}

    SessionList(ScrollViewer viewer,Action<string> choose,bool searchable,Display fields)
        :base(viewer,fields.TwoLines?54:40)
    {
        open=choose;
        this.fields=fields;
        stride=minimum;
        Focusable=true;
        KeyboardNavigation.SetIsTabStop(this,false);
        var tally=Box(count,SelectedFill,0,ControlRadius);
        tally.Padding=new(6,1,6,1);
        var titleRow=Row(Icon(TileContent.Chat),Gap(6),heading,Gap(7),tally);
        titleRow.VerticalAlignment=VerticalAlignment.Center;
        titleRow.ToolTip="选择会话查看概览和调用明细，不切换当前聊天。";
        BuildPicker();
        Grid label;
        if(searchable){
            input=new TextBox();
            label=Cells((0,titleRow),(10,Gap(1)),(-1,SearchBox(input)),(10,Gap(1)),(0,picker));
        }else label=Pair(titleRow,picker);
        label.Margin=new(RowInset,0,RowInset,8);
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
                active=new Tile(true,this);
                card=current=Sheet(active,1);
                current.Margin=grid.Children.Count==0?new(0,0,0,CardGap):new(0,CardGap,0,0);
            }
            Grid.SetRow(card,grid.Children.Count);
            grid.RowDefinitions.Add(new(){Height=card==list?new(1,GridUnitType.Star):GridLength.Auto});
            grid.Children.Add(card);
        }
        Children.Add(grid);
    }

    void BuildPicker(double from=double.NaN)
    {
        picker.Child=Segments(["全部","主会话","子代理"],kind,(i,x)=>{
            kind=i;
            BuildPicker(x);
            Filter();
        },from,56,11.5,24);
    }

    Border SearchBox(TextBox box)
    {
        const string hint="搜索标题、项目或模型";
        AutomationProperties.SetName(box,hint);
        box.Background=Brushes.Transparent;
        box.Foreground=box.CaretBrush=B(Ink);
        box.BorderThickness=box.Padding=new(0);
        box.FontFamily=ReadingFace;
        box.FontSize=12;
        box.VerticalContentAlignment=VerticalAlignment.Center;
        box.MaxLength=160;
        box.FocusVisualStyle=null;
        var placeholder=T(hint,11.5,Secondary);
        placeholder.IsHitTestVisible=false;
        var clear=Btn("清空搜索",()=>{box.Clear();box.Focus();},false,null,"#00000000");
        clear.Child=Icon("M4 4 L12 12 M4 12 L12 4",Muted);
        clear.ToolTip="清空搜索 (Esc)";
        clear.Width=clear.Height=24;
        clear.Padding=new(0);
        clear.Visibility=Visibility.Collapsed;
        var content=Cells((24,Icon("M7 2 A5 5 0 1 1 6.99 2 M11 11 L15 15",Muted)),
            (-1,new Grid{Children={placeholder,box}}),(0,clear));
        var border=Box(content,Hover,0,ControlRadius);
        border.BorderThickness=new(1);
        border.BorderBrush=Brushes.Transparent;
        border.Padding=new(2,0,3,0);
        border.Height=29;
        border.ToolTip="按标题、项目、模型、档位、上级标题或会话 ID 查找。多个关键词用空格分隔。Ctrl+F 聚焦，回车打开第一项。";
        box.IsKeyboardFocusWithinChanged+=(_,_)=>border.BorderBrush=box.IsKeyboardFocusWithin?B(Accent):Brushes.Transparent;
        border.MouseLeftButtonDown+=(_,e)=>{if(!box.IsMouseOver && !clear.IsMouseOver){box.Focus();e.Handled=true;}};
        box.TextChanged+=(_,_)=>{
            bool any=box.Text.Length>0;
            clear.Visibility=any?Visibility.Visible:Visibility.Collapsed;
            placeholder.Visibility=any?Visibility.Collapsed:Visibility.Visible;
            terms=box.Text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            Filter();
        };
        PreviewKeyDown+=(_,e)=>{
            if(e.Key!=Key.Escape || box.Text.Length==0)return;
            e.Handled=true;
            box.Clear();
            box.Focus();
        };
        box.PreviewKeyDown+=(_,e)=>{
            if(e.Key is Key.Enter or Key.Down && Count>0){
                e.Handled=true;
                if(e.Key==Key.Down)FocusRow(0);else open(matches[0].Info.Id);
            }
        };
        return border;
    }
    internal void FocusSearch(){input?.Focus();input?.SelectAll();}
    void Filter()
    {
        if(latest==null)return;
        if(Viewer is WheelScroll wheel)wheel.Stop();
        Update(latest,lastPin,true);
    }
    bool Matches(Snapshot s)
    {
        var meta=s.Info;
        if(kind==1 && meta.Parent!="" || kind==2 && meta.Parent=="")return false;
        if(terms.Length==0)return true;
        string? parent=byId.GetValueOrDefault(meta.Parent)?.Info.Name;
        var profile=s.Started!=null?s.ActiveProfile:s.Latest?.Profile;
        foreach(string term in terms){
            bool Has(string? text)=>text?.Contains(term,StringComparison.OrdinalIgnoreCase)==true;
            if(Has(meta.Name) || Has(meta.Project) || Has(parent) || Has(meta.Id))continue;
            if(profile is {} p && (Has(p.Model) || Has(p.Effort) ||
                p.Effort is "persistent" or "" && Has(Level(p.Effort))))continue;
            return false;
        }
        return true;
    }

    public void Update(Frame frame,string? pinned,bool entering)
    {
        bool changed=latest?.All!=frame.All;
        latest=frame;
        lastPin=pinned;
        if(changed){
            byId.Clear();counts.Clear();
            foreach(var item in frame.All){
                byId[item.Info.Id]=item;
                if(item.Info.Parent!="")counts[item.Info.Parent]=counts.GetValueOrDefault(item.Info.Parent)+1;
            }
        }
        var currentSession=current==null?null:byId.GetValueOrDefault(frame.Active);
        if(active!=null && currentSession!=null)Set(active,currentSession);
        if(current!=null)current.Visibility=currentSession==null?Visibility.Collapsed:Visibility.Visible;
        heading.Text=currentSession==null?"本地会话":"其他会话";

        string? separate=currentSession?.Info.Id;
        bool keep=!entering && (Viewer.IsMouseOver || Viewer.VerticalOffset>0 || Viewer.IsKeyboardFocusWithin);
        double offset=entering?0:Viewer.VerticalOffset;
        // 浏览期间保留原顺序。若上方记录消失，用第一条仍在屏内的完整行校准滚动位置。
        var prior=matches;
        matches=buffer;
        buffer=prior;
        matches.Clear();included.Clear();
        if(keep){
            int anchor=offset>0?(int)Math.Ceiling(offset/stride):-1;
            for(int i=0;i<prior.Count;i++){
                string id=prior[i].Info.Id;
                if(id==separate || !byId.TryGetValue(id,out var row) || !Matches(row))continue;
                if(anchor>=0 && i>=anchor){
                    offset=Math.Max(0,offset+Edge(matches.Count)-Edge(i));
                    anchor=-1;
                }
                matches.Add(row);included.Add(id);
            }
        }
        prior.Clear();
        foreach(var item in frame.All)
            if(item.Info.Id!=separate && (!keep || !included.Contains(item.Info.Id)) && Matches(item))matches.Add(item);
        if(!keep){
            long now=DateTime.Now.Ticks;
            matches.Sort((a,b)=>{
                int order=(b.BusyUntilTicks>now).CompareTo(a.BusyUntilTicks>now);
                if(order==0)order=b.Last.CompareTo(a.Last);
                return order!=0?order:string.CompareOrdinal(a.Info.Id,b.Info.Id);
            });
        }
        Render(offset);
        if(offset!=Viewer.VerticalOffset)Viewer.ScrollToVerticalOffset(offset);
        bool filtering=terms.Length!=0 || kind!=0;
        int available=frame.All.Length-(currentSession==null?0:1);
        count.Text=filtering?$"{Count:N0}/{available:N0}":$"{Count:N0}";
        empty.Visibility=Count==0?Visibility.Visible:Visibility.Collapsed;
        bool loading=frame.Issue=="正在读取本机会话";
        bool noMatch=filtering && available>0;
        ((TextBlock)empty.Children[2]).Text=loading?"正在载入会话":noMatch?"没有匹配的会话":currentSession==null?"暂无本地会话":"暂无其他会话";
        ((TextBlock)empty.Children[4]).Text=loading?"首次读取可能需要几秒钟。":
            noMatch?(terms.Length==0?"选择「全部」查看其他类型。":"试试更短的关键词，或清空搜索。"):
            currentSession!=null?"有更多本地会话后，记录会出现在这里。":
            frame.MissingFiles>0?$"有 {frame.MissingFiles:N0} 条索引找不到对应的本地记录。":
            "在 Codex 中打开本地聊天后，记录会出现在这里。";
    }

    void Set(Tile tile,Snapshot s)=>tile.Update(s,byId.GetValueOrDefault(s.Info.Parent)?.Info.Name,
        counts.GetValueOrDefault(s.Info.Id),s.Info.Id==lastPin);

    double stride,scale=1;
    bool atBottom;
    double Edge(int i)=>Math.Round(i*stride*scale)/scale;
    protected override void FitRows()
    {
        double height=Viewer.ViewportHeight,offset=Viewer.VerticalOffset;
        if(height<=0)return;
        double before=stride;
        scale=VisualTreeHelper.GetDpi(this).DpiScaleY;
        stride=height<minimum?minimum:Math.Floor(height*scale+.001)/(scale*Math.Floor(height/minimum));
        // 高度跨过整行阈值时行距会变化。以原行及行内位置为准，不能沿用整页的像素偏移。
        if(offset>0 && before!=stride){
            if(Viewer is WheelScroll wheel)wheel.Stop();
            offset=atBottom?Math.Max(0,Edge(Count)-height):offset/before*stride;
            Viewer.ScrollToVerticalOffset(offset);
        }
        Render(offset);
    }
    protected override void UpdateViewport()=>Render(Viewer.VerticalOffset);

    // 保留完整滚动距离。只创建视口及上下两行，复用移出视口的控件，同行在刷新后保留焦点。
    void Render(double offset)
    {
        double height=Viewer.ViewportHeight;
        offset=Math.Clamp(offset,0,Math.Max(0,Edge(Count)-height));
        atBottom=offset>0 && Math.Abs(Edge(Count)-height-offset)<1;
        int first=Math.Max(0,(int)(offset/stride)-2);
        int end=Math.Min(Count,(int)Math.Ceiling((offset+height)/stride)+2);
        rows.Margin=new(0,Edge(first),0,Edge(Count)-Edge(end));
        for(int i=rows.Children.Count-1;i>=0;i--){
            var tile=(Tile)rows.Children[i];
            bool keep=false;
            for(int j=first;j<end;j++)if(matches[j].Info.Id==tile.Id){keep=true;break;}
            if(keep)continue;
            if(tile.IsFocused)Focus();
            rows.Children.RemoveAt(i);
            if(spare.Count<32)spare.Push(tile);
        }
        for(int i=first;i<end;i++){
            int j=i-first;
            var item=matches[i];
            Tile? tile=j<rows.Children.Count?(Tile)rows.Children[j]:null;
            if(tile?.Id!=item.Info.Id){
                tile=null;
                for(int k=j+1;k<rows.Children.Count;k++){
                    if(((Tile)rows.Children[k]).Id!=item.Info.Id)continue;
                    tile=(Tile)rows.Children[k];
                    rows.Children.RemoveAt(k);
                    break;
                }
                if(tile==null && !spare.TryPop(out tile))tile=new Tile(false,this);
                rows.Children.Insert(j,tile);
            }
            tile.Index=i;
            double h=Edge(i+1)-Edge(i);
            if(tile.Height!=h)tile.Height=h;
            Set(tile,item);
        }
    }

    void FocusRow(int index)
    {
        if(Count==0)return;
        index=Math.Clamp(index,0,Count-1);
        if(Viewer is WheelScroll wheel)wheel.Stop();
        double offset=Viewer.VerticalOffset;
        if(Edge(index)<offset)offset=Edge(index);
        else if(Edge(index+1)>offset+Viewer.ViewportHeight)offset=Edge(index+1)-Viewer.ViewportHeight;
        Render(offset);
        Viewer.ScrollToVerticalOffset(offset);
        foreach(Tile tile in rows.Children)if(tile.Index==index){tile.Focus();return;}
    }

    sealed class Tile : Border
    {
        readonly TileContent content;
        public int Index;
        public string Id=>content.Id;
        public Tile(bool main,SessionList list)
        {
            Cursor=Cursors.Hand;Focusable=true;
            Child=content=new TileContent(main,list.fields);
            IsKeyboardFocusedChanged+=(_,_)=>content.Paint(true);
            MouseLeftButtonUp+=(_,a)=>{a.Handled=true;list.open(Id);};
            KeyDown+=(_,a)=>{
                if(a.Key is Key.Enter or Key.Space){a.Handled=true;list.open(Id);return;}
                if(main)return;
                int page=Math.Max(1,(int)Math.Floor(list.Viewer.ViewportHeight/list.stride));
                int next=a.Key switch{
                    Key.Down=>Index+1,Key.Up=>Index-1,
                    Key.PageDown=>Index+page,Key.PageUp=>Index-page,
                    Key.Home=>0,Key.End=>list.Count-1,
                    Key.Tab when Keyboard.Modifiers==ModifierKeys.Shift && Index>0=>Index-1,
                    Key.Tab when Keyboard.Modifiers==ModifierKeys.None && Index+1<list.Count=>Index+1,
                    _=>Index
                };
                if(next==Index)return;
                a.Handled=true;
                if(next<0 && a.Key==Key.Up && list.input!=null)list.input.Focus();
                else list.FocusRow(next);
            };
        }
        public void Update(Snapshot s,string? owner,int count,bool selected)=>content.Update(s,owner,count,selected);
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
                if(Id!="" && Id!=s.Info.Id){
                    pin.BeginAnimation(OpacityProperty,null);
                    symbol.BeginAnimation(OpacityProperty,null);
                }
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
