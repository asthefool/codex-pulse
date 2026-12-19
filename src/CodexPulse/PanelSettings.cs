using static CodexPulse.UI;
using System.Windows.Automation;
namespace CodexPulse;

// 使用和输入框相同的状态栏控件预览排列，不改变宿主的位置或可用宽度。
sealed class PanelSettings : StackPanel
{
    readonly Preferences prefs;
    readonly Action<double> change;
    readonly StatusStrip preview=new();
    readonly Border theme=new();
    readonly TextBlock themeHint=T("跟随 Windows",12,Muted);
    readonly TextBlock count=T("",12,Accent,true), hint=T("按点选顺序显示，再点一次移除",12,Muted);
    readonly TextBlock warning=T("偏好未保存，仅本次有效",12,Amber);
    readonly List<(string key,Border choice)> choices=[];
    readonly Switch hover,live,overlay;
    readonly Border reset;
    string? lastTheme;
    string[] selected=[];
    static readonly string[] Themes=["自动","浅色","深色"];

    static Border Card(UIElement content,double vertical)
    {
        var box=Sheet(content,0);
        box.Padding=new(14,vertical,14,vertical);
        return box;
    }
    static StackPanel Heading(string icon,string name)
    {
        var path=new System.Windows.Shapes.Path{
            Data=Geometry.Parse(icon),Width=16,Height=16,Stroke=B(Ink),StrokeThickness=1.4,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,
            VerticalAlignment=VerticalAlignment.Center};
        return Row(path,Gap(6),H(name));
    }
    static Border RuleLine()=>new(){Height=1,Background=B(Line)};

    public PanelSettings(Preferences preferences,Action<double> save,Action exit,bool standalone=false,bool localOnly=false)
    {
        prefs=preferences;change=save;
        var style=Heading("M8 1 A7 7 0 1 1 8 15 A7 7 0 1 1 8 1 M8 1 V15 M10.5 4.5 V11.5 M13 6.5 V9.5","界面主题");
        Children.Add(Card(Pair(Row(style,Gap(12),themeHint),theme),14));
        Children.Add(Gap(10));

        var title=Heading("M1 8 H4 L6 2 L9 14 L11 8 H15","状态栏指标");
        var options=new System.Windows.Controls.Primitives.UniformGrid{Columns=4,Margin=new(-3,-3,-3,-3)};
        foreach(string key in Panels.Metrics){
            var choice=Btn(key,()=>Toggle(key),false,null,"#00000000","#00000000");
            choice.Height=34;choice.Padding=new(0);choice.CornerRadius=new(8);choice.Margin=new(3);
            choice.MouseEnter+=(_,_)=>preview.Highlight(key);
            choice.MouseLeave+=(_,_)=>preview.Highlight(null);
            choices.Add((key,choice));options.Children.Add(choice);
        }
        var fit=new Viewbox{Child=preview,StretchDirection=StretchDirection.DownOnly,Height=25,
            HorizontalAlignment=HorizontalAlignment.Right};
        reset=Btn("重置位置",()=>{prefs.ComposerOffset=0;change(double.NaN);},true);
        reset.VerticalAlignment=VerticalAlignment.Center;
        reset.ToolTip="左右拖动状态栏调整位置，右键打开菜单。";
        var example=Cells((0,T("排列预览",12,Muted)),(10,Gap(1)),(-1,fit),(14,Gap(1)),(0,reset));
        fit.ToolTip="使用当前聊天的数值。输入框空间不足时，状态栏会隐藏放不下的指标。";
        var metrics=Stack(Pair(Row(title,Gap(8),count),hint),Gap(9),options,Gap(7),example);
        if(!localOnly){
            Children.Add(Card(metrics,14));
            Children.Add(Gap(10));
        }

        hover=new Switch("悬停预览",()=>{prefs.Preview=!prefs.Preview;change(double.NaN);});
        live=new Switch("实时估算输出速度",()=>{prefs.LiveText=!prefs.LiveText;change(double.NaN);});
        overlay=new Switch("兼容显示",()=>{prefs.Overlay=!prefs.Overlay;change(double.NaN);});
        static Grid Setting(string title,string help,FrameworkElement control){
            var text=Stack(H(title),Gap(3),T(help,12,Muted));
            text.VerticalAlignment=VerticalAlignment.Center;
            var line=Pair(text,control);
            line.Height=54;
            return line;
        }
        var actions=Stack(Setting("悬停预览","悬停在状态栏数值上，查看速度、首字延迟或上下文。",hover.Control),
            RuleLine(),Setting("实时估算输出速度","在本地对可见正文分词，输出结束后按 Codex 记录校正。",live.Control));
        if(!localOnly){
            actions.Children.Add(RuleLine());
            actions.Children.Add(Setting("兼容显示",standalone?"演示中仅预览开关，实际连接请在启动页选择。":"状态栏不可见时改用浮层，重新连接后生效。",overlay.Control));
        }
        if(localOnly){
            var guide=Stack(Heading("M2 2 H14 V14 H2 Z M2 6 H14 M6 6 V14","本地记录"),Gap(12),
                H("会话来自哪里？"),Gap(4),
                T("读取本机 Codex 会话及归档。未下载的记录不会计入统计。",12,Muted),
                Gap(13),RuleLine(),Gap(13),H("为什么有的步骤没有速度？"),Gap(4),
                T("逐步计时需要匹配本地 codex-lb 请求记录。按轮查看可用 Codex 自带的计时。",12,Muted),
                Gap(13),RuleLine(),Gap(13),H("费用如何计算？"),Gap(4),
                T("按内置 API 价格估算输入、缓存和输出，未知价格不计入合计。",12,Muted));
            Children.Add(Card(guide,15));
            Children.Add(Gap(10));
            Children.Add(Card(Stack(H("状态栏与实时预览"),Gap(6),
                T("从启动页连接 Codex 后，点击输入框旁的状态栏即可设置这些选项。",12,Muted)),14));
        }else Children.Add(Card(actions,9));
        Children.Add(Gap(12));

        var caption=$"Codex Pulse   {Welcome.Version}"+(standalone?"   ·   设置仅本次有效":"");
        var about=Row(T(caption,12,Muted),Gap(10),warning);
        var quit=Btn(standalone?"关闭窗口":"退出监控器",exit,false,null,Motion.Paper,Hover);
        var footer=Pair(about,quit);
        footer.Margin=new(13,0,5,0);
        Children.Add(footer);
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
