using System.Windows.Automation;
using static CodexPulse.UI;
using static CodexPulse.PanelSettings;
namespace CodexPulse;

// 设置的二级页面。所有改动以完整布局交付，页面切换和实时采样不重置正在编辑的选项。
sealed class LayoutEditor(Preferences prefs,Action change,bool localOnly) : Border
{
    const string Layers="M1 5 L8 1.5 15 5 8 8.5 Z M1 8.5 L8 12 15 8.5 M1 12 L8 15.5 15 12";
    const string Sliders="M2 4 H5 M9 4 H14 M2 12 H8 M12 12 H14 M5 4 A2 2 0 1 0 9 4 A2 2 0 1 0 5 4 M8 12 A2 2 0 1 0 12 12 A2 2 0 1 0 8 12";
    static readonly string[] Pages=["概览","调用明细","用量统计","代理与会话","悬浮窗","状态栏"];
    static readonly string[] Tables=["steps","rounds","summary"];
    readonly MetricBoard.Selection selection=new();
    int page,table;
    bool presets;
    int confirm=-1;
    LayoutPreset? undo;
    bool canRedo;
    PanelLayout Layout=>prefs.Layout;
    LayoutPreset Snapshot()=>new(Layout,[..prefs.Slots]);

    public void SlotsEdited()
    {
        // 常规页也能编辑状态栏。不能用过时的预设覆盖在常规页做的新选择。
        if(undo==null)return;
        undo=undo with{Slots=[..prefs.Slots]};
        if(undo.Matches(prefs))undo=null;
    }

    public LayoutEditor Show(bool saved)
    {
        presets=saved;
        confirm=-1;
        Render();
        return this;
    }

    void Render()
    {
        Child=presets?Presets():Structure();
    }

    void Commit(PanelLayout next)
    {
        if(Layout==next || Layout.SamePage(next,page))return;
        Apply(new(next,[..prefs.Slots]));
    }

    void Apply(LayoutPreset next,bool reverse=false)
    {
        undo=Snapshot();
        canRedo=reverse && !canRedo;
        prefs.Layout=next.Layout;
        prefs.Slots=[..next.Slots];
        confirm=-1;
        Render();
        change();
    }

    Border Undo()=>Btn(canRedo?"重做":"撤销",()=>Apply(undo!,true),true);

    FrameworkElement Structure()
    {
        var picker=new System.Windows.Controls.Primitives.UniformGrid{Rows=1};
        for(int i=0;i<(localOnly?4:Pages.Length);i++){
            int index=i;
            var tab=Btn(Pages[i],()=>{if(page!=index){page=index;Render();}},page==i);
            tab.Height=28;tab.Padding=new(1);
            AutomationProperties.SetName(tab,"编辑"+Pages[i]);
            picker.Children.Add(tab);
        }
        var reset=Btn("还原本页",()=>{
            if(page==5)Apply(new(Layout,Preferences.DefaultSlots));
            else Commit(Layout.Reset(page));
        },false,null,Hover,Line);
        reset.IsEnabled=page==5?!prefs.Slots.SequenceEqual(Preferences.DefaultSlots):!Layout.SamePage(new(),page);
        reset.Opacity=reset.IsEnabled?1:.6;
        reset.ToolTip="仅恢复「"+Pages[page]+"」的默认结构";
        var tools=Row();
        if(undo!=null){
            tools.Children.Add(Undo());
            tools.Children.Add(Gap(6));
        }
        tools.Children.Add(reset);
        var title=Pair(SectionHeading(Layers,page switch{
            0=>"概览模块",1=>"明细列",2=>"统计模块",3=>"会话模块",4=>"综合悬浮窗",_=>"状态栏指标"
        }),tools);
        var rule=Rule();
        rule.Margin=new(0,7,0,7);
        var main=Stack(picker,rule,title,Gap(5));
        var result=Stack(Card(main,9));
        void Add(UIElement content){
            result.Children.Add(Gap(CardGap));
            result.Children.Add(Card(content));
        }
        if(page==1){
            var tabs=Segments(Tables.Select(id=>PanelLayout.Catalog[id].Title).ToArray(),table,
                (i,_)=>{table=i;Render();},itemWidth:70);
            tabs.HorizontalAlignment=HorizontalAlignment.Left;
            var fixedColumns=table switch{0=>"固定步骤和模型",1=>"固定轮次和模型",_=>"固定模型与档位"};
            main.Children.Add(Pair(tabs,T(fixedColumns,11,Secondary)));
            main.Children.Add(Gap(5));
            string group=Tables[table];
            var row=new System.Windows.Controls.Primitives.UniformGrid{Rows=1};
            foreach(var id in Layout.Visible(group)){
                var text=T(PanelLayout.Catalog[group].Label(id),12,Accent,true);
                text.HorizontalAlignment=HorizontalAlignment.Center;
                row.Children.Add(text);
            }
            main.Children.Add(Box(row,SelectedFill,6,ControlRadius));
            main.Children.Add(Gap(4));
            main.Children.Add(Order(group));
            main.Children.Add(Gap(4));
            main.Children.Add(T(table==0?"无计时记录时自动收起速度和首字，至少保留一列其他数据。":
                "拖动行或点击箭头调整列顺序。",11,Secondary));
            return result;
        }
        string key=page switch{0=>"overview",2=>"usage",3=>"sessions",4=>"hover",_=>"strip"};
        var order=Stack(T(page switch{
            4=>"悬停在额度、会话等指标上时显示。拖动行可排序。",
            5=>$"已选 {prefs.Slots.Count} / 6 项。输入框空间不足时优先显示靠前的指标。",
            _=>"拖动行或点击箭头排序，开关控制显示。"
        },11,Secondary),Gap(6),Order(key));
        if(page==0 && Layout.Shows(key,"metrics")){
            main.Children.Add(new MetricBoard(Layout,Commit,selection));
            Add(Stack(SectionHeading(Sliders,"模块顺序"),Gap(5),order));
        }else main.Children.Add(order);
        if(page==0){
            var groups=new[]{"context","quota"}.Where(id=>Layout.Shows(key,id)).ToArray();
            if(groups.Length>0)Add(Options("模块内容",groups));
        }else if(page==2 && Layout.Shows(key,"totals")){
            Add(Stack(SectionHeading(Sliders,"概况指标"),Gap(6),Order("headline"),Rule(),Options("用量构成","distribution")));
        }else if(page==3){
            Add(Options("会话信息","sessionFields"));
        }else if(page==4){
            Add(Options("速度、首字和上下文的独立预览","tips"));
        }
        return result;
    }

    StackPanel Options(string label,params string[] groups)
    {
        var panel=Stack(SectionHeading(Sliders,label),Gap(6));
        foreach(string group in groups){
            foreach(var (key,name) in PanelLayout.Catalog[group].Items){
                string title=group is "context" or "quota"?PanelLayout.Catalog[group].Title+" · "+name:name;
                var options=Layout.Visible(group);
                bool on=options.Contains(key);
                var toggle=new Switch(title,()=>Commit(Layout.With(group,
                    on?options.Where(x=>x!=key).ToArray():[..options,key])));
                toggle.Set(on);
                var line=Pair(T(title,12.5),toggle.Control);
                line.Height=35;
                panel.Children.Add(line);
            }
        }
        return panel;
    }

    StackPanel Order(string group)
    {
        bool strip=group=="strip";
        var catalog=strip?new LayoutGroup(5,"状态栏",Panels.Metrics.Select(x=>(x,x)).ToArray()):PanelLayout.Catalog[group];
        string[] ids=strip?[..prefs.Slots]:Layout.Visible(group);
        var stack=Stack();
        void Set(string[] next){
            if(strip){
                if(next.Length is >=1 and <=6)Apply(new(Layout,next));
            }else Commit(Layout.With(group,next));
        }
        void Move(int from,int to){
            if(from==to || to<0 || to>=ids.Length)return;
            var items=ids.ToList();
            items.RemoveAt(from);
            items.Insert(to,ids[from]);
            Set([..items]);
        }
        foreach(var key in ids.Concat(catalog.Items.Select(x=>x.Key).Except(ids))){
            int index=Array.IndexOf(ids,key);
            bool on=index>=0;
            string name=catalog.Label(key);
            var remaining=ids.Where(x=>x!=key).ToArray();
            var toggle=new Switch(name,()=>Set(on?remaining:[..ids,key]));
            toggle.Set(on);
            if(strip?(on?ids.Length==1:ids.Length==6):on && !PanelLayout.Valid(group,remaining)){
                toggle.Control.IsEnabled=false;
                toggle.Control.Opacity=.5;
                toggle.Control.ToolTip=!on?"最多显示六项":key=="list"?"保留会话列表":"至少保留一项可用内容";
                ToolTipService.SetShowOnDisabled(toggle.Control,true);
            }
            Border Arrow(bool up){
                int dest=index+(up?-1:1);
                var arrow=Btn((up?"上移":"下移")+name,()=>Move(index,dest),false,null,"#00000000",Line);
                arrow.Child=Icon(up?"M4 10 L8 6 12 10":"M4 6 L8 10 12 6",Muted);
                arrow.Padding=new(0);arrow.Width=arrow.Height=29;
                arrow.ToolTip=up?"上移":"下移";
                arrow.IsEnabled=dest>=0 && dest<ids.Length;
                arrow.Opacity=arrow.IsEnabled?1:.27;
                return arrow;
            }
            var controls=on?Row(Arrow(true),Arrow(false),Gap(12),toggle.Control):Row(toggle.Control);
            var grip=Icon("M5 4 H5.5 M10 4 H10.5 M5 8 H5.5 M10 8 H10.5 M5 12 H5.5 M10 12 H10.5",Slate);
            grip.StrokeThickness=2.1;
            if(!on || ids.Length<2)grip.Opacity=0;
            var label=T(name,12.5,on?Ink:Muted);
            var row=Row(grip,Gap(9),label);
            if(key=="metrics" && group=="overview" && on){
                row.Children.Add(Gap(7));
                row.Children.Add(T(Layout.Visible("metrics").Length+" 项",12,Muted));
            }
            if(!on)row.Opacity=.72;
            var handle=Box(row,"#00000000",0);
            var line=Box(Pair(handle,controls),Surface,0,ControlRadius);
            line.Height=group is "steps" or "rounds" or "summary" or "strip"?30:36;
            line.Padding=new(6,0,3,0);
            stack.Children.Add(line);
            if(!on || ids.Length<2)continue;
            handle.Cursor=Cursors.SizeNS;
            handle.ToolTip="拖动排序";
            handle.Focusable=true;
            AutomationProperties.SetName(handle,"排序"+name);
            handle.KeyDown+=(_,e)=>{
                if(e.Key==Key.Escape && handle.IsMouseCaptured){handle.ReleaseMouseCapture();e.Handled=true;}
                if(e.Key is Key.Up or Key.Down){
                    e.Handled=true;
                    Move(index,index+(e.Key==Key.Up?-1:1));
                }
            };
            line.MouseEnter+=(_,_)=>{if(Mouse.Captured==null)line.Background=B(Hover);};
            line.MouseLeave+=(_,_)=>{if(Mouse.Captured==null)line.Background=B(Surface);};
            int target=index;
            void Highlight(int dest){
                target=dest;
                for(int i=0;i<ids.Length;i++){
                    var item=(Border)stack.Children[i];
                    item.Background=B(i==dest?SelectedFill:i==index?Hover:Surface);
                }
            }
            handle.MouseLeftButtonDown+=(_,e)=>{
                e.Handled=true;
                handle.Focus();
                if(handle.CaptureMouse())Highlight(index);
            };
            int Destination(MouseEventArgs e)=>Math.Clamp((int)(e.GetPosition(stack).Y/line.ActualHeight),0,ids.Length-1);
            handle.MouseMove+=(_,e)=>{
                if(handle.IsMouseCaptured && Destination(e)!=target)Highlight(Destination(e));
            };
            handle.MouseLeftButtonUp+=(_,e)=>{
                if(!handle.IsMouseCaptured)return;
                e.Handled=true;
                int dest=Destination(e);
                handle.ReleaseMouseCapture();
                Move(index,dest);
            };
            handle.LostMouseCapture+=(_,_)=>{
                foreach(Border item in stack.Children)item.Background=B(Surface);
            };
        }
        return stack;
    }

    FrameworkElement Presets()
    {
        var stock=new LayoutPreset(new(),Preferences.DefaultSlots);
        var compact=new LayoutPreset(PanelLayout.Compact,Preferences.DefaultSlots);
        var actions=Row();
        if(undo!=null)actions.Children.Add(Undo());
        var builtIn=Stack(Pair(SectionHeading(Layers,"内置布局"),actions),Gap(5),
            T(localOnly?"应用后仅在本窗口生效。":"包含各页结构、悬浮窗和状态栏指标。主题和监控开关保持不变。",11,Secondary),Gap(6));
        void Add(StackPanel card,LayoutPreset preset,string title,string detail,int index=-1){
            bool current=preset.Matches(prefs);
            var label=Stack(T(title,12.5,Ink,true),Gap(3),T(detail,11,Secondary));
            label.VerticalAlignment=VerticalAlignment.Center;
            var controls=Row();
            if(index>=0){
                var remove=Btn(confirm==index?"确认移除":"移除",()=>{
                    if(confirm==index){
                        prefs.Presets=prefs.Presets.Where((_,i)=>i!=index).ToArray();
                        confirm=-1;change();
                    }else confirm=index;
                    Render();
                },false,null,Hover,Line);
                ((TextBlock)remove.Child).Foreground=B(confirm==index?Red:Muted);
                controls.Children.Add(remove);controls.Children.Add(Gap(6));
            }
            var apply=Btn(current?"使用中":"应用",()=>Apply(preset),!current,null,current?Hover:SelectedFill);
            apply.IsEnabled=!current;
            apply.Width=66;
            AutomationProperties.SetName(apply,"应用"+title);
            controls.Children.Add(apply);
            controls.VerticalAlignment=VerticalAlignment.Center;
            var item=Pair(label,controls);
            item.Height=52;
            card.Children.Add(item);
        }
        Add(builtIn,stock,"默认","完整概览、全部数据列与统计模块");
        builtIn.Children.Add(new Border{Height=1,Background=B(Line)});
        Add(builtIn,compact,"极简聚焦","保留核心读数、上下文、额度与常用列");

        var saved=prefs.Presets;
        var save=Btn("保存当前布局",()=>{
            if(prefs.Presets.Length>=Preferences.MaxPresets || prefs.Presets.Any(x=>x.Matches(prefs)))return;
            prefs.Presets=[..prefs.Presets,Snapshot()];
            confirm=-1;
            Render();change();
        },true);
        save.IsEnabled=saved.Length<Preferences.MaxPresets && !saved.Any(x=>x.Matches(prefs));
        save.Opacity=save.IsEnabled?1:.55;
        var custom=Stack(Pair(Row(SectionHeading(Sliders,"我的布局"),Gap(8),
            T($"{saved.Length} / {Preferences.MaxPresets}",12,Muted)),save),Gap(6));
        if(saved.Length==0)custom.Children.Add(T("在「结构」中调整页面后，可将当前排列存为预设。",11,Secondary));
        for(int i=0;i<saved.Length;i++){
            var preset=saved[i];
            var layout=preset.Layout;
            var detail=string.Join(" · ",layout.Visible("overview").Select(id=>PanelLayout.Catalog["overview"].Label(id)));
            Add(custom,preset,$"布局 {i+1}",detail,i);
            ((Grid)custom.Children[^1]).ToolTip=string.Join("\n",new[]{"metrics","steps","usage"}.Select(group=>
                PanelLayout.Catalog[group].Title+"　"+string.Join("、",layout.Visible(group).Select(PanelLayout.Catalog[group].Label))))+
                "\n状态栏　"+string.Join("、",preset.Slots);
        }
        return Stack(Card(builtIn),Gap(CardGap),Card(custom));
    }
}
