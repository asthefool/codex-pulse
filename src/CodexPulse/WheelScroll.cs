using System.Diagnostics;
namespace CodexPulse;

// 每格滚轮贡献一段独立的位移，连续滚动时叠加速度，反向时从屏幕上已经显示的位置重新起步。
sealed class WheelScroll : ScrollViewer
{
    internal sealed class Travel
    {
        readonly List<(double Start,double Distance,double Duration)> steps=[];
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
            steps.Add((now,end-target,fine?75:165));
            target=end;
        }
        public double At(double now,double limit)
        {
            double value=target;
            for(int i=steps.Count-1;i>=0;i--){
                var (start,distance,duration)=steps[i];
                double t=Math.Clamp((now-start)/duration,0,1);
                if(t>=1){steps.RemoveAt(i);continue;}
                // 初段快速响应，末端速度归零。
                double rest=1-t;
                value-=distance*rest*rest*(1+.55*t);
            }
            if(target>limit && value>=limit)Stop();
            return Math.Clamp(value,0,limit);
        }
    }

    readonly Travel travel=new();
    bool listening;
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
            travel.Push(Now,VerticalOffset,ScrollableHeight,distance,Math.Abs(e.Delta)<120);
            if(listening || !travel.Moving)return;
            listening=true;
            CompositionTarget.Rendering+=RenderStep;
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
    }
    void RenderStep(object? sender,EventArgs args)
    {
        if(!travel.Moving || !IsVisible || !IsHitTestVisible){Stop();return;}
        double offset=travel.At(Now,ScrollableHeight);
        if(Math.Abs(offset-VerticalOffset)>.001)ScrollToVerticalOffset(offset);
        if(!travel.Moving)Stop();
    }
}
