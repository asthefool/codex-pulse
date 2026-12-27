using System.Windows.Controls.Primitives;
using static CodexPulse.UI;
namespace CodexPulse;

// 分段和图例共用一组数据。悬停时才展示精确值与窗口占比，缩写不参与计算。
sealed class ContextMeter : Grid
{
    readonly SegmentTrack track=new(){Height=16,Background=Brushes.Transparent,ClipToBounds=true};
    readonly UniformGrid legend=new(){Columns=2,Margin=new(-13,0,-13,0)};
    readonly TextBlock empty=T("",12,Muted);
    readonly List<Part> items=[];
    readonly TextBlock remaining;
    string freeLabel="",freeDetail="";
    sealed record Part(string Name,Border Band,Border? Cell,TextBlock? Value,TextBlock? Ratio)
    {
        public long Count;
    }
    int selected=-1;
    internal string? Selected=>selected<0?null:items[selected].Name;
    readonly bool showLegend;

    public ContextMeter(TextBlock remaining,bool showLegend=true)
    {
        this.remaining=remaining;
        this.showLegend=showLegend;
        WheelScroll.PauseHover(this,()=>Select(-1));
        WheelScroll.PauseHover(remaining);
        remaining.MouseEnter+=(_,_)=>Select(items.Count-1);
        remaining.MouseLeave+=(_,_)=>Select(-1);
        empty.FontFamily=remaining.FontFamily;
        empty.HorizontalAlignment=HorizontalAlignment.Center;
        Children.Add(showLegend?Stack(track,Gap(3),legend):track);
        Children.Add(empty);
        MouseLeave+=(_,_)=>Select(-1);
        track.MouseLeave+=(_,_)=>Select(-1);
        track.MouseEnter+=(_,e)=>InspectAt(e.GetPosition(track).X);
        track.MouseMove+=(_,e)=>InspectAt(e.GetPosition(track).X);
    }

    internal void InspectAt(double x)
    {
        int found=-1;
        if(x>=0 && x<track.ActualWidth){
            for(int i=0;i<items.Count;i++){
                var band=items[i].Band;
                if(band.ActualWidth>0 && x<band.TranslatePoint(new Point(band.ActualWidth,0),track).X){
                    found=i;break;
                }
            }
        }
        Select(found);
    }

    void Select(int index)
    {
        if(index==selected)return;
        int previous=selected;
        selected=index;
        UpdateReadout();
        bool animate=IsLoaded && Motion.On;
        void Fade(UIElement target,double to,int duration){
            if((double)target.GetAnimationBaseValue(OpacityProperty)==to)return;
            if(animate)Motion.Fade(target,to,duration);
            else target.Opacity=to;
        }
        for(int i=0;i<items.Count;i++){
            var part=items[i];
            bool on=index==i;
            if(i==previous || on){
                if(part.Cell!=null){
                    var color=((SolidColorBrush)part.Band.Background).Color;
                    string tint=on?$"#{(Dark?"28":"15")}{color.R:X2}{color.G:X2}{color.B:X2}":"#00000000";
                    if(animate)Motion.Soft(part.Cell,tint);
                    else part.Cell.Background=B(tint);
                    // 同一格只绘制一个数字，占比在类别旁独立显隐，快速划过时不会叠字。
                    part.Value!.Text=on?$"{part.Count:N0}":K(part.Count);
                    Fade(part.Ratio!,on?1:0,on?120:75);
                }
                var scale=(ScaleTransform)((TransformGroup)part.Band.RenderTransform).Children[0];
                double start=scale.ScaleY,target=on?1.45:1;
                scale.ScaleY=target;
                scale.BeginAnimation(ScaleTransform.ScaleYProperty,animate?Motion.Glide(start,target,150):null);
            }
            Fade(part.Band,index<0 || on?1:.42,125);
        }
    }

    void UpdateReadout()
    {
        remaining.Text=selected<0?freeLabel:selected==items.Count-1?freeDetail:
            showLegend?freeLabel:$"{ShortName(items[selected].Name)}  {items[selected].Count:N0}";
    }
    static string ShortName(string name)=>name switch{
        "系统提示词（可见）"=>"系统提示词","其他 / 无法归类"=>"其他",_=>name
    };

    Part Add(string name,string color)
    {
        int i=items.Count;
        bool free=name=="剩余可用";
        track.ColumnDefinitions.Add(new());
        var band=new Border{Background=B(free?Line:color),CornerRadius=new(2),Height=6,
            VerticalAlignment=VerticalAlignment.Center,RenderTransformOrigin=new(0,.5),
            RenderTransform=new TransformGroup{Children={new ScaleTransform(),new TranslateTransform()}},
            IsHitTestVisible=false};
        Grid.SetColumn(band,i);
        track.Children.Add(band);
        if(free || !showLegend)return new(name,band,null,null,null);
        var mark=new Border{Background=band.Background,CornerRadius=new(1.6),Width=7,Height=7};
        var label=T(ShortName(name),12,Muted);
        var value=T("",13,Ink,true);
        var ratio=T("",12,Muted);ratio.Opacity=0;
        value.TextAlignment=ratio.TextAlignment=TextAlignment.Right;
        var row=Cells((0,mark),(6,Gap(1)),(0,label),(5,Gap(1)),(-1,ratio),(12,Gap(1)),(0,value));
        var cell=Box(row,"#00000000",0,6);
        cell.Padding=new(6,0,6,0);
        cell.Margin=new(7,0,7,0);
        cell.MouseEnter+=(_,_)=>Select(i);
        cell.MouseLeave+=(_,_)=>{if(selected==i)Select(-1);};
        legend.Children.Add(cell);
        return new(name,band,cell,value,ratio);
    }

    // 必须在新布局的第一帧提交前接上过渡，否则会闪现一次终点。连续更新从当前可见边界接续。
    sealed class SegmentTrack : Grid
    {
        (Border Band,double Left,double Right)[]? edges;

        public void Remember()
        {
            edges??=Children.Cast<Border>().Select(b=>(b,b.TranslatePoint(new Point(),this).X,
                b.TranslatePoint(new Point(b.ActualWidth,0),this).X)).ToArray();
        }

        protected override Size ArrangeOverride(Size size)
        {
            var arranged=base.ArrangeOverride(size);
            if(edges==null)return arranged;
            foreach(var (band,left,right) in edges){
                if(band.Parent!=this || band.ActualWidth<=0)continue;
                var transforms=((TransformGroup)band.RenderTransform).Children;
                double x=VisualTreeHelper.GetOffset(band).X;
                transforms[0].BeginAnimation(ScaleTransform.ScaleXProperty,Motion.Glide((right-left)/band.ActualWidth,1,220));
                transforms[1].BeginAnimation(TranslateTransform.XProperty,Motion.Glide(left-x,0,220));
            }
            edges=null;
            return arranged;
        }
    }

    void Clear()
    {
        selected=-1;
        items.Clear();
        track.ColumnDefinitions.Clear();
        track.Children.Clear();
        legend.Children.Clear();
    }

    public void Update(Usage? u,long window,Composition? breakdown)
    {
        if(u==null || u.MissingTotals>0 || window<=0){
            Clear();
            remaining.Text=freeLabel=freeDetail="";
            empty.Visibility=Visibility.Visible;
            empty.Text=u==null?"首次调用完成后，这里会显示上下文用量。":
                u.MissingTotals>0?"本次调用未记录完整用量。":"本次调用未记录上下文窗口大小。";
            legend.Height=34;
            track.ToolTip=null;
            return;
        }
        empty.Visibility=Visibility.Collapsed;
        var parts=(breakdown?.Parts(u.Total,window)??MetricTip.Segments(u,window))
            .Where(p=>p.count>0 || p.name=="剩余可用").ToArray();
        bool same=items.Select(p=>p.Name).SequenceEqual(parts.Select(p=>p.name));
        if(same && IsLoaded && IsVisible && Motion.On && parts.Where((p,i)=>p.count!=items[i].Count).Any())
            track.Remember();
        if(!same){
            Clear();
            foreach(var part in parts)items.Add(Add(part.name,part.tint));
            legend.Height=Math.Min(103,((legend.Children.Count+1)/2)*28);
        }
        for(int i=0;i<items.Count;i++){
            var p=items[i];
            long count=p.Count=parts[i].count;
            track.ColumnDefinitions[i].Width=new GridLength(count,GridUnitType.Star);
            p.Band.Margin=new(i==0 || count<window/230d?0:1,0,0,0);
            double pct=count*100d/window;
            if(i==items.Count-1){
                freeLabel="剩余 "+K(count);
                freeDetail=$"剩余 {count:N0}  {P(pct)}";
                continue;
            }
            if(p.Cell==null)continue;
            p.Value!.Text=selected==i?$"{count:N0}":K(count);
            p.Ratio!.Text=pct is >0 and <.1?"<0.1%":P(pct);
            string help=p.Name switch{"系统提示词（可见）"=>"可见的系统与开发者指令","其他 / 无法归类"=>"图片、加密内容及未归类差额",_=>p.Name};
            var description=help+"  "+(breakdown!=null?"约 ":"")+$"{count:N0} tokens，占窗口 {pct:0.##}%";
            System.Windows.Automation.AutomationProperties.SetHelpText(p.Cell,description);
            if(help!=p.Name)p.Cell.ToolTip=help;
        }
        UpdateReadout();
        var cache=u.CacheKnown?$"已缓存 {u.Cached:N0}   未缓存 {u.Input-u.Cached:N0}":"缓存未记录";
        track.ToolTip=$"输入 {Exact(u.KnownInput)}   {cache}\n缓存命中 {P(u.Hit)}   输出 {Exact(u.KnownOutput)}   其中推理 {Exact(u.Reasoning)}";
    }
}
