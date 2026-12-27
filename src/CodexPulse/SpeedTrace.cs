using static CodexPulse.UI;
namespace CodexPulse;

// 保留曲线控件，按采样顺序平移旧点，让新点从右端接上。
sealed class SpeedTrace : FrameworkElement
{
    static readonly DependencyProperty ProgressProperty=DependencyProperty.Register("Progress",typeof(double),typeof(SpeedTrace),
        new FrameworkPropertyMetadata(1d,FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly LinearGradientBrush Fade=new(Color.FromArgb(64,0,0,0),Colors.Transparent,90);
    static readonly LinearGradientBrush MiniFade=new(Color.FromArgb(38,0,0,0),Colors.Transparent,90);
    double[] before=[], values=[];
    bool live;
    int shift;
    SolidColorBrush ink=B(Blue);
    public bool ZeroBased {get;init;}
    public bool Mini { get; init; }
    // 用量页的刻度、采样点和悬停读数共用同一个坐标系。
    public int[]? UsageTicks {get;init;}
    // 概览两端为光点留足空间。曲线、追踪线、文字和指针命中共用坐标。
    bool Overview=>ZeroBased && UsageTicks==null;
    double Inset=>Overview?8:UsageTicks==null?1:5;
    double Span=>Math.Max(1,ActualWidth-Inset-(ZeroBased?Inset:3.5));
    double SampleX(int index,int count)=>Inset+Span*(count<=1?1:index/(count-1d));
    internal double SampleX(int index)=>SampleX(index,values.Length);
    public Action<int,int,double>? Inspect;
    // 用量趋势的指针单独绘制。鼠标经过时保持曲线、渐变和网格不变。
    internal Action<int,Point>? Hover;
    internal Action? CurveChanged;
    internal Point MarkerAt(double x)
    {
        double u=values.Length<=1?1:Math.Clamp((x-Inset)/Span,0,1);
        double height=DisplayHeight(u,Math.Max(1,values.Max()),Blend);
        return new Point(Inset+u*Span,ActualHeight-5-(ActualHeight-10)*height);
    }
    double probe=-1;
    static readonly DependencyProperty MarkerProperty=DependencyProperty.Register("Marker",typeof(double),typeof(SpeedTrace),
        new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly DependencyProperty BlendProperty=DependencyProperty.Register("Blend",typeof(double),typeof(SpeedTrace),
        new FrameworkPropertyMetadata(1d,FrameworkPropertyMetadataOptions.AffectsRender,
            (d,_)=>((SpeedTrace)d).CurveChanged?.Invoke()));
    double[]? origin;
    int highlighted=-1;

    // 只插值图上的高度。读数始终来自选中时段的真实采样。
    static double HeightAt(double[] series,double u)
    {
        double pos=Math.Clamp(u,0,1)*(series.Length-1);
        int i=(int)pos;
        if(i==series.Length-1)return series[i];
        double Slope(int k){
            if(k<=0 || k>=series.Length-1)return 0;
            double a=series[k]-series[k-1], b=series[k+1]-series[k];
            return a*b<=0 ? 0 : 2*a*b/(a+b);
        }
        double t=pos-i, r=1-t;
        return series[i]*r*r*(1+2*t)+series[i+1]*t*t*(1+2*r)
            +Slope(i)*t*r*r-Slope(i+1)*r*t*t;
    }
    double DisplayHeight(double u,double maximum,double blend)
    {
        double target=HeightAt(values,u)/maximum;
        if(origin==null || blend>=1)return target;
        return target*blend+HeightAt(origin,u)*(1-blend);
    }
    internal double Blend=>(double)GetValue(BlendProperty);
    public void MorphFrom(SpeedTrace? previous)
    {
        if(previous==null || !Motion.On || !previous.IsLoaded || previous.values.Length<2 ||
            values.Length<2 || previous.values.SequenceEqual(values))return;
        // 统一横轴后再过渡，连点时采样上一次尚未完成的曲线。
        double max=Math.Max(1,previous.values.Max()), blend=previous.Blend;
        origin=new double[121];
        for(int i=0;i<origin.Length;i++)
            origin[i]=previous.DisplayHeight(i/(origin.Length-1d),max,blend);
        Loaded+=(_,_)=>BeginAnimation(BlendProperty,Motion.Glide(0,1,320));
    }
    int ProbeIndex(double x)=>Math.Clamp((int)Math.Round((x-Inset)*(values.Length-1)/Span),0,values.Length-1);
    // 跨过多个相邻采样点时缩短起步段，读数标签和光点使用同一条过渡曲线。
    internal static System.Windows.Media.Animation.DoubleAnimation FollowSample(double from,double to){
        var glide=Motion.Glide(from,to,65);
        glide.BeginTime=TimeSpan.FromMilliseconds(-8);
        return glide;
    }
    void Report(){
        if(Inspect==null || probe<0)return;
        int i=values.Length==0?-1:ProbeIndex(probe);
        double target=values.Length<2?1:i/(values.Length-1d);
        if(i<0)highlighted=-1;
        else if(ZeroBased && (highlighted!=i || target!=(double)GetAnimationBaseValue(MarkerProperty))){
            double from=(double)GetValue(MarkerProperty);
            SetValue(MarkerProperty,target);
            BeginAnimation(MarkerProperty,highlighted<0 || !Motion.On || !IsLoaded ? null : FollowSample(from,target));
            highlighted=i;
        }
        Inspect(i,values.Length,i<0?0:values[i]);
    }
    public SpeedTrace(){
        Height=63;ClipToBounds=true;
        MouseEnter+=(_,e)=>{if(ZeroBased)InspectPoint(e.GetPosition(this));};
        MouseMove+=(_,e)=>InspectPoint(e.GetPosition(this));
        MouseLeave+=(_,_)=>InspectAt(-1);
    }
    internal void InspectAt(double x)=>InspectPoint(new Point(x,0));
    internal void InspectPoint(Point point){
        double x=point.X;
        if(Hover!=null){
            Hover(x<0 || values.Length==0?-1:ProbeIndex(x),point);
            return;
        }
        if(Inspect==null)return;
        probe=x;
        if(x<0){highlighted=-1;Inspect(-1,0,0);}
        else{
            if(ZeroBased && values.Length>0 && ProbeIndex(x)==highlighted)return;
            Report();
        }
        InvalidateVisual();
    }
    public void Update(double[] data,SolidColorBrush color,bool streaming){
        if(ink!=color){ink=color;InvalidateVisual();}
        if(live==streaming && values.SequenceEqual(data))return;
        before=values;values=data;Report();
        shift=0;
        bool appended=false;
        bool slide=live==streaming && IsLoaded && IsVisible && Motion.On && before.Length>1 && values.Length>1;
        if(slide){
            for(int n=0;n<=Math.Min(4,before.Length-2);n++){
                int overlap=before.Length-n;
                if(overlap>=values.Length || !before.AsSpan(n).SequenceEqual(values.AsSpan(0,overlap)))continue;
                shift=n;appended=true;break;
            }
        }
        live=streaming;
        BeginAnimation(ProgressProperty,appended ? Motion.Ease(0,1,190):null);
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc){
        double w=ActualWidth,h=ActualHeight;
        if(Inspect!=null || Hover!=null)dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,w,h));
        if(w<20 || values.Length==0)return;
        if(Overview){
            var faint=new Pen(B(Dark?"#3A3E45":"#E9ECF0"),.8){DashStyle=DashStyles.Dash};
            for(int y=1;y<=2;y++)dc.DrawLine(faint,new(Inset,h*y/3),new(w-Inset,h*y/3));
        }else if(ZeroBased){
            var grid=new Pen(B(Line),.85){DashStyle=UsageTicks==null?DashStyles.Dash:new DashStyle([2,3],0)};
            for(int y=1;y<=3;y++)dc.DrawLine(grid,new(0,h*y/4),new(w,h*y/4));
            int ticks=UsageTicks?.Length??(values.Length==7?4:Math.Min(5,values.Length));
            for(int n=1;n<ticks-1;n++){
                int index=UsageTicks?[n]??(int)Math.Round(n*(values.Length-1d)/(ticks-1));
                double x=SampleX(index);
                dc.DrawLine(grid,new(x,0),new(x,h-5));
            }
        }
        double t=(double)GetValue(ProgressProperty);
        double top=Math.Max(Mini?0:1,values.Max()),oldTop=t<1?Math.Max(Mini?0:1,before.Max()):top;
        // 小图保留真实高低点，近似恒定的读数不放大成剧烈波动。
        double floor=Mini && !ZeroBased?values.Min():0;
        double oldFloor=Mini && !ZeroBased && t<1?before.Min():0;
        double blend=Blend;
        bool morph=origin!=null && blend<1;
        int pointCount=morph?origin!.Length:values.Length;
        double pad=Overview?8:5;
        double YAt(double fraction)=>h-pad-(h-2*pad)*fraction;
        Point OnCurve(double u)=>new(Inset+Span*u,YAt(DisplayHeight(u,Math.Max(1,top),blend)));
        Point At(int i){
            if(morph)return OnCurve(i/(pointCount-1d));
            double X(int idx,int count)=>Mini?SampleX(idx,count):(count==1?w-7:2+(w-9)*idx/(count-1));
            double Y(double v,double max,double min){
                if(!Mini)return h-5-(h-11)*v/Math.Max(.01,max);
                if(ZeroBased)return YAt(v/Math.Max(1,max));
                double span=Math.Max(Math.Max(.25,max*.12),max-min);
                return h/2-(h-9)*(v-(max+min)/2)/span;
            }
            double x=X(i,values.Length),y=Y(values[Math.Max(0,i)],top,floor);
            if(t>=1)return new(x,y);
            int j=Math.Min(before.Length-1,i+shift);
            return new(x*t+X(j,before.Length)*(1-t),y*t+Y(before[j],oldTop,oldFloor)*(1-t));
        }
        int start=t<1?-shift:0;
        var line=new StreamGeometry();
        var area=new StreamGeometry();
        using(var l=line.Open())
        using(var a=area.Open()){
            var p=At(start);
            l.BeginFigure(p,false,false);a.BeginFigure(p,true,true);
            for(int i=start+1;i<pointCount;i++){
                var q=At(i);if(Mini && !ZeroBased){l.LineTo(q,true,false);a.LineTo(q,false,false);p=q;continue;}
                // 按相邻斜率限制切线，避免用量曲线在两个样本之间虚构峰值。
                double Tangent(int at){
                    if(!ZeroBased || at<=start || at>=pointCount-1)return 0;
                    double a=At(at).Y-At(at-1).Y,b=At(at+1).Y-At(at).Y;
                    return a*b<=0?0:2*a*b/(a+b);
                }
                double dx=(q.X-p.X)*(ZeroBased?1d/3:.42);
                Point c1=new(p.X+dx,p.Y+Tangent(i-1)/3),c2=new(q.X-dx,q.Y-Tangent(i)/3);
                l.BezierTo(c1,c2,q,true,true);a.BezierTo(c1,c2,q,false,true);
                p=q;
            }
            a.LineTo(new(p.X,h),false,false);a.LineTo(new(At(start).X,h),false,false);
        }
        dc.PushOpacityMask(Mini && !ZeroBased?MiniFade:Fade);
        dc.DrawGeometry(ink,null,area);
        dc.Pop();
        dc.DrawGeometry(null,new Pen(ink,ZeroBased?1.85:Mini?1.55:1.65){LineJoin=PenLineJoin.Round,StartLineCap=Mini?PenLineCap.Round:PenLineCap.Flat,EndLineCap=Mini?PenLineCap.Round:PenLineCap.Flat},line);
        var end=At(pointCount-1);
        if(!Mini || Overview && probe<0){
            dc.PushOpacity(.14);dc.DrawEllipse(ink,null,end,6.5,6.5);dc.Pop();
        }
        if(Overview && probe<0)dc.DrawEllipse(ink,new Pen(B(Surface),1.25),end,3.6,3.6);
        else if(UsageTicks==null || values.Length==1)dc.DrawEllipse(ink,null,end,2.8,2.8);
        if(Inspect!=null && probe>=0){
            int i=ProbeIndex(probe);
            var p=ZeroBased && t>=1?OnCurve((double)GetValue(MarkerProperty)):At(i);
            dc.PushOpacity(.45);
            dc.DrawLine(new Pen(ink,1){DashStyle=DashStyles.Dot},new(p.X,0),new(p.X,h));
            dc.Pop();
            dc.PushOpacity(.13);
            dc.DrawEllipse(ink,null,p,8,8);
            dc.Pop();
            dc.DrawEllipse(ink,new Pen(B(Surface),1.6),p,4,4);

        }
    }
}
