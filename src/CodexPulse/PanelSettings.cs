using static CodexPulse.UI;
using System.Windows.Automation;
namespace CodexPulse;

// 使用和输入框相同的状态栏控件预览排列，不改变宿主的位置或可用宽度。
sealed class PanelSettings : StackPanel
{
    readonly Preferences prefs;
    readonly Action<double> change;
    readonly StatusStrip preview=new();
    readonly LayoutEditor editor;
    readonly Border theme=new();
    readonly TextBlock themeHint=T("跟随 Windows",11,Secondary);
    readonly TextBlock count=T("",12,Accent,true), hint=T("按点选顺序显示，再点一次移除",11,Secondary);
    readonly TextBlock warning=T("偏好未保存，仅本次有效",12,Amber);
    readonly List<(string key,Border choice)> choices=[];
    readonly Switch hover,live,overlay;
    readonly Border reset;
    string? lastTheme;
    string[] selected=[];
    static readonly string[] Themes=["自动","浅色","深色"];

    internal static Border Card(UIElement content,double vertical=11)
    {
        var box=Sheet(content,0);
        box.Padding=new(Inset,vertical,Inset,vertical);
        return box;
    }
    static Border RuleLine()=>new(){Height=1,Background=B(Line)};

    public PanelSettings(Preferences preferences,Action<double> save,Action exit,bool standalone=false,bool localOnly=false)
    {
        prefs=preferences;change=save;
        var style=SectionHeading("M8 1 A7 7 0 1 1 8 15 A7 7 0 1 1 8 1 M8 1 V15 M10.5 4.5 V11.5 M13 6.5 V9.5","界面主题");
        var general=Stack(Card(Pair(Row(style,Gap(12),themeHint),theme),7),Gap(CardGap));

        var title=SectionHeading("M1 8 H4 L6 2 L9 14 L11 8 H15","状态栏指标");
        var options=new System.Windows.Controls.Primitives.UniformGrid{Columns=4,Margin=new(-3,-3,-3,-3)};
        foreach(string key in Panels.Metrics){
            var choice=Btn(key,()=>Toggle(key),false,null,"#00000000","#00000000");
            choice.Height=28;choice.Padding=new(0);choice.Margin=new(3);
            choice.MouseEnter+=(_,_)=>preview.Highlight(key);
            choice.MouseLeave+=(_,_)=>preview.Highlight(null);
            choices.Add((key,choice));options.Children.Add(choice);
        }
        var fit=new Viewbox{Child=preview,StretchDirection=StretchDirection.DownOnly,Height=25,
            HorizontalAlignment=HorizontalAlignment.Right};
        reset=Btn("重置位置",()=>{prefs.ComposerOffset=0;change(double.NaN);},true);
        reset.VerticalAlignment=VerticalAlignment.Center;
        reset.ToolTip="按住状态栏约 0.2 秒，再左右拖动。松开后保存位置。";
        ToolTipService.SetShowOnDisabled(reset,true);
        var example=Cells((0,T("排列预览",12,Muted)),(10,Gap(1)),(-1,fit),(14,Gap(1)),(0,reset));
        fit.ToolTip="使用当前聊天的数值。输入框空间不足时，状态栏会隐藏放不下的指标。";
        var metrics=Stack(Pair(Row(title,Gap(8),count),hint),Gap(7),options,Gap(5),example);
        if(!localOnly){
            general.Children.Add(Card(metrics,8));
            general.Children.Add(Gap(CardGap));
        }

        hover=new Switch("悬停预览",()=>{prefs.Preview=!prefs.Preview;change(double.NaN);});
        live=new Switch("实时估算输出速度",()=>{prefs.LiveText=!prefs.LiveText;change(double.NaN);});
        overlay=new Switch("兼容显示",()=>{prefs.Overlay=!prefs.Overlay;change(double.NaN);});
        static Grid Setting(string title,string help,FrameworkElement control){
            var text=Stack(T(title,12.5,Ink,true),Gap(2),T(help,11,Secondary));
            text.VerticalAlignment=VerticalAlignment.Center;
            var line=Pair(text,control);
            line.Height=42;
            return line;
        }
        var actions=Stack(SectionHeading("M2 2 H14 Q15 2 15 3 V10 Q15 11 14 11 H2 Q1 11 1 10 V3 Q1 2 2 2 M8 11 V14 M5 14 H11","监控与显示"),
            Gap(4),Setting("悬停预览","将指针停在状态栏上，查看速度、首字延迟或上下文",hover.Control),
            Setting("实时估算输出速度","根据可见正文在本地估算，输出结束后用 Codex 记录校正",live.Control));
        if(!localOnly){
            actions.Children.Add(Setting("兼容显示",standalone?"演示中仅预览开关，实际连接请在启动页选择":"状态栏不可见时改用浮层，重新连接后生效",overlay.Control));
        }
        if(localOnly){
            var guide=Stack(SectionHeading("M2 2 H14 V14 H2 Z M2 6 H14 M6 6 V14","本地记录"),Gap(12),
                H("会话来自哪里？"),Gap(4),
                T("读取本机 Codex 会话及归档。未下载的记录不会计入统计。",12,Muted),
                Gap(13),RuleLine(),Gap(13),H("为什么有的步骤没有速度？"),Gap(4),
                T("逐步计时需要匹配本地 codex-lb 请求记录。按轮查看可用 Codex 自带的计时。",12,Muted),
                Gap(13),RuleLine(),Gap(13),H("费用如何计算？"),Gap(4),
                T("按内置 API 价格估算输入、缓存和输出，未知价格不计入合计。",12,Muted));
            general.Children.Add(Card(guide,15));
            general.Children.Add(Gap(CardGap));
            general.Children.Add(Card(Stack(H("状态栏与实时预览"),Gap(6),
                T("从启动页连接 Codex 后，点击输入框旁的状态栏即可设置这些选项。",12,Muted)),14));
        }else general.Children.Add(Card(actions,7));

        var caption=$"Codex Pulse   {Welcome.Version}"+(standalone?"   ·   设置仅本次有效":"");
        var about=T(caption,11,Secondary);
        var quit=Btn(standalone?"关闭窗口":"退出监控器",exit,false,null,Motion.Paper,Hover);
        var footer=Pair(about,quit);
        footer.Margin=new(13,0,5,0);
        var picker=new Border();
        var body=new Border();
        editor=new LayoutEditor(prefs,()=>change(double.NaN),localOnly);
        void Select(int index,double from){
            picker.Child=Segments(["常规","结构","布局预设"],index,Select,from,0,12.5,26);
            body.Child=index==0?general:editor.Show(index==2);
        }
        Children.Add(picker);
        warning.Margin=new(Inset,6,0,0);
        Children.Add(warning);
        Children.Add(Gap(7));
        Children.Add(body);
        Children.Add(Gap(4));
        Children.Add(footer);
        Select(0,double.NaN);
    }

    internal void Toggle(string key)
    {
        if(!Panels.Metrics.Contains(key))return;
        if(prefs.Slots.Contains(key)){
            if(prefs.Slots.Count<=1)return;
            prefs.Slots.Remove(key);
        }else{
            if(prefs.Slots.Count>=6)return;
            prefs.Slots.Add(key);
        }
        editor.SlotsEdited();
        change(double.NaN);
    }
    public void Preview(Snapshot? current,Readout? stream)=>preview.Update(prefs.Slots,current,stream,double.PositiveInfinity);
    public void Update(Snapshot? current,Readout? stream,bool failed,double from)
    {
        if(lastTheme!=prefs.Theme){
            lastTheme=prefs.Theme;
            int index=Math.Max(0,Array.IndexOf(Themes,prefs.Theme));
            themeHint.Text=index==0?"跟随 Windows":"仅应用于监控器";
            theme.Child=Segments(Themes,index,(i,x)=>{prefs.Theme=Themes[i];change(x);},from);
        }
        if(!selected.SequenceEqual(prefs.Slots)){
            selected=[..prefs.Slots];
            count.Text=$"{selected.Length} / 6";
            hint.Text=selected.Length switch{
                1=>"至少保留 1 项，按点选顺序显示",
                6=>"已选满 6 项，移除一项后可替换",
                _=>"按点选顺序显示，再点一次移除"
            };
            foreach(var (key,choice) in choices){
                int i=Array.IndexOf(selected,key);
                bool active=i>=0;
                bool enabled=active?selected.Length>1:selected.Length<6;
                choice.IsEnabled=enabled;
                choice.Opacity=enabled || active?1:.55;
                AutomationProperties.SetName(choice,active?$"{key}，已选第 {i+1} 项":key);
                var label=T(key,12,active?Accent:Muted,active);
                UIElement content=label;
                if(active){
                    var index=T((i+1).ToString(),11,Accent,true);
                    index.HorizontalAlignment=HorizontalAlignment.Center;
                    var badge=Box(index,Dark?"#354F70":"#D4E7FF",0,8);
                    badge.Width=badge.Height=16;
                    content=Row(badge,Gap(6),label);
                }
                ((FrameworkElement)content).HorizontalAlignment=HorizontalAlignment.Center;
                var plate=Box(content,active?SelectedFill:Hover,0,8);
                plate.MouseEnter+=(_,_)=>Motion.Soft(plate,active?SelectedHover:Line);
                plate.MouseLeave+=(_,_)=>Motion.Soft(plate,active?SelectedFill:Hover);
                choice.Child=plate;
            }
        }
        reset.IsEnabled=prefs.ComposerOffset!=0;
        reset.Opacity=reset.IsEnabled?1:.65;
        hover.Set(prefs.Preview);live.Set(prefs.LiveText);overlay.Set(prefs.Overlay);
        warning.Visibility=failed?Visibility.Visible:Visibility.Collapsed;
        Preview(current,stream);
    }

    internal sealed class Switch
    {
        readonly TranslateTransform slide=new();
        readonly Border track;
        readonly string label;
        bool? active;
        public Border Control {get;}
        public Switch(string name,Action act)
        {
            label=name;
            Control=Btn(name,act,false,null,"#00000000","#00000000");
            Control.Height=30;Control.Width=39;Control.Padding=new(0);
            var dot=new Border{Width=18,Height=18,Background=Brushes.White,CornerRadius=new(9),
                HorizontalAlignment=HorizontalAlignment.Left,RenderTransform=slide};
            track=Box(dot,SwitchBlue,2,11);
            track.Height=22;track.Width=37;
            track.VerticalAlignment=VerticalAlignment.Center;
            Control.Child=track;
        }
        public void Set(bool on)
        {
            if(active==on)return;
            double x=slide.X;
            slide.X=on?15:0;
            string color=on?SwitchBlue:Dark?"#535965":"#B9BFC9";
            if(active.HasValue && Motion.On && Control.IsLoaded){
                slide.BeginAnimation(TranslateTransform.XProperty,Motion.Glide(x,slide.X,205));
                Motion.Soft(track,color);
            }else{
                slide.BeginAnimation(TranslateTransform.XProperty,null);
                track.Background=B(color);
            }
            Control.ToolTip=on?"已开启":"已关闭";
            AutomationProperties.SetName(Control,$"{label}，{Control.ToolTip}");
            active=on;
        }
    }
}
