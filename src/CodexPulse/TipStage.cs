using static CodexPulse.UI;
namespace CodexPulse;

// 三个指标共用同一块分层窗口。只移动内部卡片，避免 Windows 在新位置显示上一帧的位图。
sealed class TipStage : Canvas {
    readonly Canvas shell=new(){Cursor=Cursors.Hand,Width=328,Height=320};
    readonly Canvas pages=new(){Width=328,Height=320};
    readonly RectangleGeometry mask=new(){RadiusX=10,RadiusY=10};
    readonly TranslateTransform offset=new();
    // 后台等当前显示器的垂直刷新信号，失败时回退到桌面合成器。
    [DllImport("dwmapi.dll")]static extern int DwmFlush();
    [StructLayout(LayoutKind.Sequential)]struct Adapter { public nint Dc;public uint Handle,Low,High,Source; }
    [StructLayout(LayoutKind.Sequential)]struct VerticalBlank { public uint Adapter,Device,Source; }
    [DllImport("user32")]static extern nint GetDC(nint hwnd);
    [DllImport("user32")]static extern int ReleaseDC(nint hwnd,nint dc);
    [DllImport("gdi32")]static extern int D3DKMTOpenAdapterFromHdc(ref Adapter a);
    [DllImport("gdi32")]static extern int D3DKMTWaitForVerticalBlankEvent(ref VerticalBlank v);
    [DllImport("gdi32")]static extern int D3DKMTCloseAdapter(ref uint adapter);
    static VerticalBlank OpenDisplay(nint hwnd){
        if(hwnd==0)return default;
        var a=new Adapter{Dc=GetDC(hwnd)};
        if(a.Dc==0)return default;
        try{
            if(D3DKMTOpenAdapterFromHdc(ref a)!=0)return default;
            return new(){Adapter=a.Handle,Source=a.Source};
        }finally{ReleaseDC(hwnd,a.Dc);}
    }
    volatile bool running;
    int generation;
    void Start(){
        if(running)return;
        running=true;
        int id=Interlocked.Increment(ref generation);
        var dispatcher=Dispatcher;
        var hwnd=(PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource)?.Handle??0;
        _=Task.Run(()=>{
            int pending=0;
            long stamp=0;
            void Draw(){
                Interlocked.Exchange(ref pending,0);
                if(running && generation==id)Step(false,Interlocked.Read(ref stamp));
            }
            long last=0;
            int early=0;
            var display=OpenDisplay(hwnd);
            bool sync=display.Adapter!=0;
            try{
                while(running && id==Volatile.Read(ref generation)){
                    if(sync && D3DKMTWaitForVerticalBlankEvent(ref display)!=0)sync=false;
                    int result=sync?0:DwmFlush();
                    if(!running || id!=Volatile.Read(ref generation))break;
                    long now=System.Diagnostics.Stopwatch.GetTimestamp();
                    // 桌面合成不可用或连续立即返回时降频，避免后台空转。
                    early=System.Diagnostics.Stopwatch.GetElapsedTime(last,now).TotalMilliseconds<1?early+1:0;
                    if(result<0 || early>=3)Thread.Sleep(8);
                    last=now;
                    Interlocked.Exchange(ref stamp,now);
                    if(Interlocked.Exchange(ref pending,1)==0)
                        dispatcher.InvokeAsync(Draw,System.Windows.Threading.DispatcherPriority.Render);
                }
            }finally{if(display.Adapter!=0)D3DKMTCloseAdapter(ref display.Adapter);}
        });
    }
    public void Stop(){running=false;Strip?.Follow(null);}
    long started;
    // 临界阻尼的解析解。改变目标时沿用刚显示的位移和速度。
    readonly record struct Spring(double X,double V=0){
        public Spring Advance(double dt){
            const double rate=30;
            double b=V+rate*X, decay=Math.Exp(-rate*dt);
            return new((X+b*dt)*decay,(V-rate*b*dt)*decay);
        }
    }
    readonly Dictionary<MetricTip,Spring> weights=[];
    Rect current;
    Spring centerX,width,height;
    double lastTime,clockRate=1;
    const int duration=245;
    bool changed;
    readonly Dictionary<string,MetricTip> tips=[];
    readonly System.Windows.Shapes.Path surface=new(){Fill=B(Surface)};
    public bool Night {get;}=Dark;
    public string? Key {get;private set;}
    Rect target;
    public double PresentedHeight=>current.Height;
    public bool Settled=>!running && current==target;
    public double Coverage=>tips.Values.Sum(t=>t.Opacity);
    public StatusStrip? Strip {get;set;}
    public double Weight(string key)=>tips.TryGetValue(key,out var tip)?weights.GetValueOrDefault(tip).X:0;
    readonly PanelLayout layout;
    public bool Matches(PanelLayout value)=>Night==Dark && (layout==value || layout.SamePage(value,4));
    public TipStage(PanelLayout? config=null){
        layout=config??new();
        Width=560;Height=320;
        shell.RenderTransform=offset;
        surface.Data=mask;pages.Clip=mask;


        for(int i=8;i>=1;i-=2){
            var shade=new System.Windows.Shapes.Path{Data=mask,Stroke=B(Night?"#10000000":"#060C1625"),StrokeThickness=i*2,Fill=B(Night?"#10000000":"#060C1625"),IsHitTestVisible=false};
            SetTop(shade,2);shell.Children.Add(shade);
        }
        Unloaded+=(_,_)=>Stop();
        shell.Children.Add(surface);
        shell.Children.Add(pages);
        SetBottom(shell,15);
        Children.Add(shell);
    }
    public void Refresh(string key,Snapshot? s,Readout? live,bool warm){
        if(!tips.TryGetValue(key,out var page)){
            page=new(key,layout){Margin=new Thickness(0),Opacity=0,Background=null};
            page.Effect=null;
            page.CacheMode=new BitmapCache{SnapsToDevicePixels=false};
            page.RenderTransform=new MatrixTransform();
            tips.Add(key,page);
            SetLeft(page,(328-page.Width)/2);SetBottom(page,0);
            pages.Children.Add(page);
        }
        page.Refresh(s,live);
        if(!warm)target=Rect.Empty;
        if(Key==key && warm)return;
        foreach(var item in tips.Values)item.IsHitTestVisible=item==page;
        changed=true;
        Key=key;
    }
    // 动画只取当前时间对应的位置，输入优先，错过的帧不补画。
    void Step(bool finish=false,long stamp=0){
        double ms=finish?duration:System.Diagnostics.Stopwatch.GetElapsedTime(started,stamp).TotalMilliseconds;
        if(ms<=0)return;;
        bool done=ms>=duration;
        // 最后约 80ms 平滑缩短亚像素尾迹，避免结束时跳到整数位置。
        double tail=Math.Max(0,(ms-165)/80);
        double time=(ms+115*tail*tail*tail)/1000;
        double dt=time-lastTime;
        lastTime=time;
        clockRate=1+345d/80*tail*tail;
        centerX=done?default:centerX.Advance(dt);
        width=done?default:width.Advance(dt);
        height=done?default:height.Advance(dt);
        current=done?target:new Rect(target.X+centerX.X-width.X/2,0,target.Width+width.X,target.Height+height.X);
        double total=0;
        foreach(var tip in tips.Values){
            double end=tip.Key==Key?1:0;
            var state=weights[tip];
            var delta=done?default:new Spring(state.X-end,state.V).Advance(dt);
            weights[tip]=new(end+delta.X,delta.V);
            total+=Intensity(tip);
        }
        // 列表等空间展开后才显现。透明度由当前位置决定，折返不重播。
        double Intensity(MetricTip tip){
            double p=weights[tip].X;
            return tip.Key=="上下文"?p*p*p*p*p*p:p*p;
        }
        foreach(var tip in tips.Values){
            double opacity=Intensity(tip)/total;
            tip.Opacity=opacity<.04?0:opacity*opacity;
            if(tip.Opacity==0)continue;
            if(tip.CacheMode is BitmapCache cache && cache.SnapsToDevicePixels!=done)
                cache.SnapsToDevicePixels=done;
            double away=1-weights[tip].X;
            bool list=tip.Key=="上下文";
            double scale=list?Math.Min(1,current.Height/Math.Max(1,tip.DesiredSize.Height)):1-.06*away;
            double dy=list?0:-Math.Max(0,current.Height-tip.DesiredSize.Height)*.35;
            ((MatrixTransform)tip.RenderTransform).Matrix=new Matrix(scale,0,0,scale,
                tip.Width*(1-scale)/2,tip.DesiredSize.Height*(1-scale)+dy);
        }
        offset.X=current.X+(current.Width-328)/2;
        mask.Rect=new Rect((328-current.Width)/2,320-current.Height,current.Width,current.Height);
        Strip?.Follow(done?null:this);
        if(done)Stop();
    }
    public void Align(double center){
        var page=tips[Key!];
        double w=page.Width;
        if(!page.IsMeasureValid)page.Measure(new Size(w,double.PositiveInfinity));
        double h=page.DesiredSize.Height;
        var next=new Rect(Math.Clamp(center-w/2,12,Width-w-12),0,w,h);
        if(next==target && !changed)return;
        bool warm=target.Width>0 && Motion.On;
        changed=false;
        centerX=new(current.X+current.Width/2-next.X-next.Width/2,centerX.V*clockRate);
        width=new(current.Width-next.Width,width.V*clockRate);
        height=new(current.Height-next.Height,height.V*clockRate);
        target=next;
        foreach(var item in tips.Values){
            var state=weights.GetValueOrDefault(item);
            weights[item]=new(state.X,state.V*clockRate);
        }
        clockRate=1;
        lastTime=0;
        started=System.Diagnostics.Stopwatch.GetTimestamp();
        if(warm){Strip?.Follow(this);Start();}else Step(true);
    }
}
