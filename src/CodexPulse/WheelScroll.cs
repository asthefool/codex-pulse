using System.Diagnostics;
namespace CodexPulse;

// 每格滚轮贡献一段独立的位移，连续滚动时叠加速度，反向时从屏幕上已经显示的位置重新起步。
sealed class WheelScroll : ScrollViewer
{
    internal sealed class Travel(bool report=false)
    {
        readonly List<(double Start,double Distance,double Duration,double Curve)> steps=[];
        double target;
        internal bool Moving=>steps.Count>0;
        public void Stop()=>steps.Clear();
        public void Push(double now,double current,double limit,double distance,bool fine)
        {
            if(distance==0)return;
            if(Moving && Math.Sign(distance)!=Math.Sign(steps[^1].Distance))Stop();
            if(!Moving)target=current;
            double end=Math.Clamp(target+distance,0,limit);
            if(end==target)return;
            // 起步和折返立即响应。连续输入逐渐接入下一格的速度，避免每格都突然加速。
            double curve=Moving?(report?2:1.75):1;
            double ms=report?(fine?38:178):(fine?75:165);
            steps.Add((now,end-target,ms,curve));
            target=end;
        }
        public double At(double now,double limit)
        {
            double value=target;
            for(int i=steps.Count-1;i>=0;i--){
                var (start,distance,duration,curve)=steps[i];
                double t=Math.Clamp((now-start)/duration,0,1);
                if(t>=1){steps.RemoveAt(i);continue;}
                double rest=1-t;
                value-=distance*rest*rest*(1+curve*t);
            }
            if(target>limit && value>=limit)Stop();
            return Math.Clamp(value,0,limit);
        }
    }

    Travel travel=new();
    bool report;
    event Action<bool>? MotionChanged;
    // 曲线和图例只有悬停交互。滚动时暂停命中，停稳后 WPF 会按当前指针重新命中。
    internal static void PauseHover(FrameworkElement target,Action? clear=null)
    {
        WheelScroll? owner=null;
        void Pause(bool moving){
            if(moving)clear?.Invoke();
            target.IsHitTestVisible=!moving;
        }
        target.Loaded+=(_,_)=>{
            for(DependencyObject? node=target;node!=null;node=VisualTreeHelper.GetParent(node)){
                if(node is not WheelScroll {report:true} viewer)continue;
                owner=viewer;
                owner.MotionChanged+=Pause;
                Pause(owner.Moving);
                break;
            }
        };
        target.Unloaded+=(_,_)=>{
            if(owner==null)return;
            owner.MotionChanged-=Pause;
            owner=null;
            Pause(false);
        };
    }
    // 外层只负责平移，保留小数位。实际文字仍按设备像素排版。缓存跟随内容，不重画整块视口。
    public void SetReport(FrameworkElement body)
    {
        report=true;
        travel=new Travel(true);
        body.UseLayoutRounding=true;
        var surface=new Border{Child=body,UseLayoutRounding=false,SnapsToDevicePixels=false};
        Content=surface;
        void Cache(bool moving){
            // 静止时让文字按当前屏幕 DPI 绘制。悬停层的变化不应使整个长页的位图失效。
            if(!moving){surface.CacheMode=null;return;}
            var dpi=VisualTreeHelper.GetDpi(surface);
            bool fits=surface.ActualHeight*dpi.DpiScaleY<=4096 && surface.ActualWidth*dpi.DpiScaleX<=4096;
            if(!fits || RenderCapability.Tier==0)surface.CacheMode=null;
            else surface.CacheMode??=new BitmapCache{SnapsToDevicePixels=false};
        }
        surface.SizeChanged+=(_,_)=>{if(Moving)Cache(true);};
        MotionChanged+=Cache;
    }
    bool listening;
    Action? pending;
    internal void WhenStill(Action update)
    {
        if(listening)pending=update;
        else update();
    }
    static double Now=>Stopwatch.GetTimestamp()*(1000d/Stopwatch.Frequency);
    internal bool Moving=>listening;
    public void Attach(Border page)
    {
        page.PreviewMouseWheel+=(_,e)=>{
            if(page.Child is CallTable {MenuOpen:true})return;
            e.Handled=true;
            int lines=SystemParameters.WheelScrollLines;
            if(lines==0 || e.Delta==0 || ScrollableHeight<=0)return;
            double step=lines<0?ViewportHeight:Math.Min(ViewportHeight,16d*lines);
            double distance=-e.Delta/120d*step;
            if(!Motion.On){
                Stop();
                ScrollToVerticalOffset(Math.Clamp(VerticalOffset+distance,0,ScrollableHeight));
                return;
            }
            double now=Now;
            travel.Push(now,VerticalOffset,ScrollableHeight,distance,Math.Abs(e.Delta)<120);
            if(listening || !travel.Moving)return;
            listening=true;
            MotionChanged?.Invoke(true);
            CompositionTarget.Rendering+=RenderStep;
            // 在输入回调内就提交首个位置，不等两轮布局才开始移动。
            if(report)Present(now);
        };
        page.PreviewMouseDown+=(_,_)=>Stop();
        page.PreviewKeyDown+=(_,_)=>Stop();
        page.IsHitTestVisibleChanged+=(_,_)=>{if(!page.IsHitTestVisible)Stop();};
        Unloaded+=(_,_)=>Stop();
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)Stop();};
    }
    public void Stop()
    {
        travel.Stop();
        if(!listening)return;
        CompositionTarget.Rendering-=RenderStep;
        listening=false;
        MotionChanged?.Invoke(false);
        if(pending is {} update){
            pending=null;
            Dispatcher.InvokeAsync(()=>WhenStill(update),System.Windows.Threading.DispatcherPriority.Background);
        }
    }
    void RenderStep(object? sender,EventArgs args)
    {
        if(!travel.Moving || !IsVisible || !IsHitTestVisible){Stop();return;}
        Present(Now);
    }
    void Present(double now)
    {
        double offset=travel.At(now+(report?6:0),ScrollableHeight);
        // 在本帧直接安排视口布局。公共 ScrollTo 命令还要经过下一次 LayoutUpdated 队列。
        if(ScrollInfo is {} viewport)viewport.SetVerticalOffset(offset);
        else ScrollToVerticalOffset(offset);
        if(!travel.Moving)Stop();
    }
}
