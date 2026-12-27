using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Media.Effects;
using static CodexPulse.UI;
namespace CodexPulse;
static class Motion {
 public static bool On=>SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
 public static DoubleAnimation Ease(double from,double to,int ms)=>new(from,to,TimeSpan.FromMilliseconds(ms)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};
 // 与悬停卡片使用相同的临界阻尼曲线，末端归一化以消除回跳。
 sealed class Damped:EasingFunctionBase {
  protected override Freezable CreateInstanceCore()=>new Damped();
  protected override double EaseInCore(double t)=>(1-(1+7*t)*Math.Exp(-7*t))/(1-8*Math.Exp(-7));
 }
 public static DoubleAnimation Glide(double from,double to,int ms)=>new(from,to,TimeSpan.FromMilliseconds(ms)){
  EasingFunction=new Damped{EasingMode=EasingMode.EaseIn},FillBehavior=FillBehavior.Stop
 };
 public static void Dashboard(FrameworkElement page,bool opening,Action? complete=null,bool reversing=false){
  if(!On){
   page.BeginAnimation(UIElement.OpacityProperty,null);
   page.RenderTransform=Transform.Identity;
   complete?.Invoke();return;
  }
  page.RenderTransformOrigin=new(.88,1);
  // 只有收起途中折返才沿用旧变换。失焦直接隐藏时，上一帧通常已经完全展开。
  double start=opening?.976:1,y=opening?9:0;
  double previousOpacity=opening?0:page.Opacity;
  if((!opening || reversing) && page.RenderTransform is TransformGroup previous && previous.Children.Count==2){
   previousOpacity=page.Opacity;
   start=((ScaleTransform)previous.Children[0]).ScaleX;
   y=((TranslateTransform)previous.Children[1]).Y;
  }
  var scale=new ScaleTransform();var move=new TranslateTransform();
  page.RenderTransform=new TransformGroup{Children={scale,move}};
  int ms=opening?235:155;
  var zoom=Glide(start,opening?1:.98,ms);
  var rise=Glide(y,opening?0:7,ms);
  var fade=new DoubleAnimation(previousOpacity,opening?1:0,TimeSpan.FromMilliseconds(opening?150:ms)){
   EasingFunction=new SineEase{EasingMode=opening?EasingMode.EaseOut:EasingMode.EaseInOut},FillBehavior=FillBehavior.Stop
  };
  if(!opening){
   zoom.FillBehavior=rise.FillBehavior=fade.FillBehavior=FillBehavior.HoldEnd;
   fade.Completed+=(_,_)=>complete?.Invoke();
  }
  scale.BeginAnimation(ScaleTransform.ScaleXProperty,zoom);
  scale.BeginAnimation(ScaleTransform.ScaleYProperty,zoom);
  move.BeginAnimation(TranslateTransform.YProperty,rise);
  page.BeginAnimation(UIElement.OpacityProperty,fade);
 }
 // 按下先沿点击方向轻移，保留当前标签和正文。松开或取消都从屏幕上的位置接续。
 public static void MoveTab(TranslateTransform move,ScaleTransform stretch,double target,double width,bool preview=false){
  double from=move.X,scale=stretch.ScaleX;
  if(preview){
   if(!On || width<=0)return;
   target=from+Math.Clamp((target-from)*.14,-width*.2,width*.2);
  }
  move.X=target;
  if(!On || width<=0){
   move.BeginAnimation(TranslateTransform.XProperty,null);
   stretch.BeginAnimation(ScaleTransform.ScaleXProperty,null);
   stretch.ScaleX=1;
   return;
  }
  double distance=Math.Abs(target-from)/width;
  var glide=preview?Ease(from,target,135):Glide(from,target,distance<.35?165:235);
  move.BeginAnimation(TranslateTransform.XProperty,glide);
  if(preview || distance<.35){
   double end=preview?1.034:1;
   stretch.ScaleX=end;
   stretch.BeginAnimation(ScaleTransform.ScaleXProperty,Ease(scale,end,preview?100:150));
   return;
  }
  stretch.ScaleX=1;
  double peak=1+.062*Math.Min(1,distance);
  var pulse=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
  pulse.KeyFrames.Add(new LinearDoubleKeyFrame(scale,TimeSpan.Zero));
  pulse.KeyFrames.Add(new EasingDoubleKeyFrame(peak,TimeSpan.FromMilliseconds(44),new SineEase{EasingMode=EasingMode.EaseOut}));
  pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1,TimeSpan.FromMilliseconds(215),new SineEase{EasingMode=EasingMode.EaseInOut}));
  stretch.BeginAnimation(ScaleTransform.ScaleXProperty,pulse);
 }
 public static void Tint(SolidColorBrush brush,string color){
  var from=brush.Color;
  var to=B(color).Color;
  brush.Color=to;
  brush.BeginAnimation(SolidColorBrush.ColorProperty,On?
    new ColorAnimation(from,to,TimeSpan.FromMilliseconds(150)){FillBehavior=FillBehavior.Stop}:null);
 }
 // 新页从上方覆盖。折返时保留叠放顺序，连切第三页也要等它盖住下层，不能提前清空。
 public static void Turn(Border incoming,IEnumerable<Border> pages,int direction){
  var layers=pages.OrderBy(p=>p==incoming && p.Opacity==0?int.MaxValue:Panel.GetZIndex(p)).ToArray();
  int target=Array.IndexOf(layers,incoming);
  const int ms=155;
  var span=TimeSpan.FromMilliseconds(ms);
  for(int i=0;i<layers.Length;i++){
   var page=layers[i];
   Panel.SetZIndex(page,i);
   double alpha=page.Opacity;
   page.Opacity=i==target?1:0;
   if(i!=target && alpha==0){
    page.BeginAnimation(UIElement.OpacityProperty,null);
    continue;
   }
   double x=alpha==0?direction*4:(page.RenderTransform as TranslateTransform)?.X??0;
   double end=i<target?x:i==target?0:-direction*4;
   var move=new TranslateTransform(end,0);
   page.RenderTransform=move;
   if(x!=end)move.BeginAnimation(TranslateTransform.XProperty,Glide(x,end,ms));
   double to=i<target?alpha:i==target?1:0;
   page.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(alpha,to,span){
    EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut},FillBehavior=FillBehavior.Stop
   });
  }
 }
 public static void OpenSheet(FrameworkElement sheet){
  if(!On)return;
  sheet.RenderTransformOrigin=new(.81,1);
  var move=new TranslateTransform();
  var scale=new ScaleTransform();
  sheet.RenderTransform=new TransformGroup{Children={scale,move}};
  sheet.BeginAnimation(UIElement.OpacityProperty,Ease(0,1,155));
  move.BeginAnimation(TranslateTransform.YProperty,Ease(7,0,220));
  scale.BeginAnimation(ScaleTransform.ScaleXProperty,Ease(.985,1,220));
  scale.BeginAnimation(ScaleTransform.ScaleYProperty,Ease(.985,1,220));
 }
 public static void Reveal(FrameworkElement item,bool horizontal=false,int direction=1,bool replace=false){
  if(!On)return;
  // 内容切换时保留可读的底色。连点筛选、切页时接着尚未结束的位移走。
  double alpha=replace?.68:0,shift=horizontal?direction*5:6;
  if(item.Opacity<1 && item.RenderTransform is TranslateTransform active){
   alpha=item.Opacity;
   shift=horizontal?active.X:active.Y;
  }
  var move=new TranslateTransform();item.RenderTransform=move;
  item.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(alpha,1,TimeSpan.FromMilliseconds(replace?110:145)){
   EasingFunction=new SineEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop
  });
  move.BeginAnimation(horizontal?TranslateTransform.XProperty:TranslateTransform.YProperty,Glide(shift,0,replace?140:175));
 }
 public static void FadeIn(UIElement item,int delay,int duration){
    if(!On)return;
    var fade=Ease(0,1,duration);
    fade.BeginTime=TimeSpan.FromMilliseconds(delay);
    item.Opacity=0;
    fade.Completed+=(_,_)=>item.Opacity=1;
    item.BeginAnimation(UIElement.OpacityProperty,fade);
 }
 public static void Fade(UIElement item,double value,int ms){
    double old=item.Opacity;
    item.Opacity=value;
    item.BeginAnimation(UIElement.OpacityProperty,On && old!=value?Ease(old,value,ms):null);
 }
 public static void Soft(Border b,string color){
  var target=B(color).Color;
  if(b.Background is not SolidColorBrush old || !On){b.Background=B(color);return;}
  // 全透明端沿用另一端的色相，防止白色悬停层在淡出时先变成灰色。
  var from=old.Color;
  if(from.A==0)from=Color.FromArgb(0,target.R,target.G,target.B);
  if(target.A==0)target=Color.FromArgb(0,from.R,from.G,from.B);
  var next=new SolidColorBrush(target);b.Background=next;
  next.BeginAnimation(SolidColorBrush.ColorProperty,new ColorAnimation(from,target,TimeSpan.FromMilliseconds(125)){FillBehavior=FillBehavior.Stop});
 }
 public static void Grow(FrameworkElement e){
  e.Loaded+=(_,_)=>{
   if(!On || !e.IsVisible || !Entering)return;
   var scale=new ScaleTransform();e.RenderTransformOrigin=new Point(0,.5);e.RenderTransform=scale;
   scale.BeginAnimation(ScaleTransform.ScaleXProperty,Ease(.02,1,450));
  };
 }
 public static bool Entering;
 public static string Paper=>Bg;
 // 按压从当前位置接续，松开或移出时恢复。
 public static void PressFeedback(Border target){
  var scale=new ScaleTransform();
  target.RenderTransformOrigin=new(.5,.5);
  target.RenderTransform=scale;
  void Set(double next){
   // 松开后紧接着会收到 LostMouseCapture，同一目标只启动一次回弹。
   if(!On || next==(double)scale.GetAnimationBaseValue(ScaleTransform.ScaleXProperty))return;
   var change=Glide(scale.ScaleX,next,next<1?95:190);
   scale.ScaleX=scale.ScaleY=next;
   scale.BeginAnimation(ScaleTransform.ScaleXProperty,change);
   scale.BeginAnimation(ScaleTransform.ScaleYProperty,change);
  }
  target.PreviewMouseLeftButtonDown+=(_,_)=>Set(.96);
  target.PreviewMouseLeftButtonUp+=(_,_)=>Set(1);
  target.MouseLeave+=(_,_)=>Set(1);
  target.LostMouseCapture+=(_,_)=>Set(1);
 }
 // 阴影只画在背景下方，不把整页文字一起送入效果缓冲区。
 sealed class SheetBorder:Border {
  protected override void OnRender(DrawingContext dc){
   if(ActualWidth>0 && ActualHeight>0){
    var tint=B(Dark?"#10000000":"#04000000");
    for(int i=12;i>=1;i-=2)
     dc.DrawRoundedRectangle(tint,null,new Rect(-i,2-i,ActualWidth+2*i,ActualHeight+2*i),15+i,15+i);
   }
   base.OnRender(dc);
  }
 }
 public static Border Frame(FrameworkElement page){
  var b=new SheetBorder{Child=page,Background=B(page is DockPanel d && d.Background==B(Paper)?Paper:Surface),
   CornerRadius=new(15),BorderBrush=B(UI.Line),BorderThickness=new(1)};
  TextOptions.SetTextHintingMode(b,TextHintingMode.Fixed);
  b.Margin=new(14,10,14,18);return b;
 }
 public static FrameworkElement Signal(bool active){
  var r=Row();r.VerticalAlignment=VerticalAlignment.Center;
  double[] sizes=[5,11,16,9,5];
  for(int i=0;i<sizes.Length;i++){
   var bit=new Border{Width=2.4,Height=sizes[i],CornerRadius=new(2),Background=B(Teal),Margin=new(.9,0,.9,0)};
   if(active && On){
    var scale=new ScaleTransform();bit.RenderTransform=scale;bit.RenderTransformOrigin=new(.5,.5);
    var wave=Ease(.4,1.12,360+i*45);wave.BeginTime=TimeSpan.FromMilliseconds(58*i);wave.AutoReverse=true;wave.RepeatBehavior=RepeatBehavior.Forever;
    bit.Loaded+=(_,_)=>scale.BeginAnimation(ScaleTransform.ScaleYProperty,wave);
    bit.Unloaded+=(_,_)=>scale.BeginAnimation(ScaleTransform.ScaleYProperty,null);
   }
   r.Children.Add(bit);
  }
  return r;
 }
 public static FrameworkElement Chart(double[] numbers,double height,string col,bool grid=true){
  var canvas=new Canvas{Height=height,ClipToBounds=true};
  var values=numbers.Where(v=>v>=0).TakeLast(32).ToArray();
  canvas.SizeChanged+=(_,_)=>{
   canvas.Children.Clear();double w=canvas.ActualWidth;
   if(w<8)return;
   if(grid)for(int n=1;n<=3;n++)canvas.Children.Add(new Line{X1=0,Y1=n*height/4,X2=w,Y2=n*height/4,Stroke=B(col),StrokeThickness=.75,Opacity=.16,StrokeDashArray=new([3,5])});
   if(values.Length==0)return;
   double min=values.Min()*.94,span=Math.Max(2,values.Max()-min);
   Point At(int i)=>new(3+(w-10)*i/Math.Max(1,values.Length-1),height-6-(height-14)*(values[i]-min)/span);
   var line=new PathFigure{StartPoint=At(0)};
   for(int i=1;i<values.Length;i++){
    var a=At(i-1);var b=At(i);double mid=(a.X+b.X)/2;
    line.Segments.Add(new BezierSegment(new(mid,a.Y),new(mid,b.Y),b,true));
   }
   Point last=At(values.Length-1);
   var fill=line.Clone();fill.Segments.Add(new LineSegment(new(last.X,height),false));fill.Segments.Add(new LineSegment(new(3,height),false));fill.IsClosed=true;
   var color=B(col).Color;
   canvas.Children.Add(new System.Windows.Shapes.Path{Data=new PathGeometry([fill]),Fill=new LinearGradientBrush(Color.FromArgb(55,color.R,color.G,color.B),Color.FromArgb(0,color.R,color.G,color.B),90)});
   canvas.Children.Add(new System.Windows.Shapes.Path{Data=new PathGeometry([line]),Stroke=B(col),StrokeThickness=2,StrokeLineJoin=PenLineJoin.Round});
   foreach(var size in new[]{13,5.5}){
    var dot=new Ellipse{Width=size,Height=size,Fill=B(col),Opacity=size>6?.17:1};Canvas.SetLeft(dot,last.X-size/2);Canvas.SetTop(dot,last.Y-size/2);canvas.Children.Add(dot);
   }
   if(Entering && On && canvas.IsVisible){
    var clip=new RectangleGeometry(new Rect(0,0,w,height));canvas.Clip=clip;
    clip.BeginAnimation(RectangleGeometry.RectProperty,new RectAnimation(new Rect(0,0,0,height),new Rect(0,0,w,height),TimeSpan.FromMilliseconds(430)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});
   }
  };
  return canvas;
 }
}
