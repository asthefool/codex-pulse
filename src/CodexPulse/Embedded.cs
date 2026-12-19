using System.Windows.Interop;
using System.Windows.Threading;
using static CodexPulse.UI;
namespace CodexPulse;

sealed class Child:IDisposable {
 [DllImport("user32")]internal static extern nint GetWindow(nint h,int command);
 [DllImport("user32")]internal static extern bool ClientToScreen(nint h,ref NativePoint p);
 [DllImport("user32")]internal static extern bool IsWindow(nint h);
 [DllImport("user32")]internal static extern bool GetClientRect(nint h,out Host.Rect r);
 [DllImport("user32")]static extern nint GetWindowDpiAwarenessContext(nint h);
 [DllImport("user32")]static extern int GetAwarenessFromDpiAwarenessContext(nint context);
 [DllImport("user32")]static extern nint GetThreadDpiAwarenessContext();
 [DllImport("gdi32")]static extern nint CreateRoundRectRgn(int left,int top,int right,int bottom,int cx,int cy);
 [DllImport("gdi32")]static extern bool DeleteObject(nint obj);
 [DllImport("user32")]static extern int SetWindowRgn(nint h,nint r,bool redraw);
 [DllImport("user32")]static extern bool ShowWindow(nint h,int mode);
 [DllImport("user32")]internal static extern bool GetCursorPos(out NativePoint p);
 [DllImport("user32")]internal static extern nint WindowFromPoint(NativePoint p);
 [StructLayout(LayoutKind.Sequential)]internal struct NativePoint {public int X,Y;}
 // 仅详情展开期间注册鼠标按钮通知。保留原始点击的投递，不截获也不保存输入。
 [StructLayout(LayoutKind.Sequential)]struct Device {public ushort Page,Usage;public uint Flags;public nint Target;}
 [DllImport("user32")]static extern bool RegisterRawInputDevices(ref Device d,uint count,uint size);
 [DllImport("user32")]static extern uint GetRawInputData(nint h,uint command,nint data,ref uint size,uint header);
 [DllImport("user32")]static extern uint GetMessagePos();
 internal Action<NativePoint>? Press;
 internal bool Listen(bool on,bool background=true){
  Device d=new(){Page=1,Usage=2,Flags=on?(background?0x100u:0u):1u,Target=on?Handle:0};
  return RegisterRawInputDevices(ref d,1,(uint)Marshal.SizeOf<Device>());
 }
 nint buffer;
 internal void Raise(){
  if(Visible && IsWindow(Handle))Host.SetWindowPos(Handle,0,0,0,0,0,0x53|0x200);
 }
 readonly HwndSource source;
 public nint Handle=>source.IsDisposed?0:source.Handle;
 public Border Root=new();
 public bool Visible;
 public bool Inside=>Root.IsMouseOver;
 public int Left,Top,Width,Height;
 public static bool Compatible(nint parent)=>GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext())==GetAwarenessFromDpiAwarenessContext(GetWindowDpiAwarenessContext(parent));
 readonly nint host;
 readonly bool overlay;
 NativePoint lastPosition;
 // GetParent 对子窗口和有所有者的弹窗都会返回宿主，需分别验证两种关系。
 internal bool Attached=>overlay ? GetWindow(Handle,4)==host && Host.GetAncestor(Handle,2)==Handle
                                 : Host.GetAncestor(Handle,1)==host;
 public Child(nint parent,string name,bool useOverlay){
  host=parent;overlay=useOverlay;
  if(!Compatible(parent))throw new InvalidOperationException("宿主 DPI 模式不匹配，已跳过挂载");
  // 兼容模式使用宿主拥有的工具窗口。不激活、不全局置顶，也不修改宿主。
  const int child=0x40000000,popup=unchecked((int)0x80000000),clip=0x06000000;
  const int noActivate=0x08000000,toolWindow=0x80;
  var param=new HwndSourceParameters("Codex Pulse · "+name,20,20){
   ParentWindow=parent,WindowStyle=clip|(overlay?popup:child),ExtendedWindowStyle=noActivate|(overlay?toolWindow:0),
   // Codex 的合成层会遮住普通子窗口，必须使用分层表面，避免控件不可见却仍能命中鼠标。
   UsesPerPixelTransparency=true,TreatAsInputRoot=true,AcquireHwndFocusInMenuMode=false
  };
  source=new HwndSource(param);source.SizeToContent=SizeToContent.Manual;
  source.AddHook(Hook);
  System.Windows.Documents.TextElement.SetFontFamily(Root,Program.Font);
  Root.UseLayoutRounding=true;Root.SnapsToDevicePixels=true;
  source.RootVisual=Root;
  if(!Attached){
   source.Dispose();
   throw new InvalidOperationException("状态栏或面板的宿主关系验证失败");
  }
  buffer=Marshal.AllocHGlobal(128);
 }
 nint Hook(nint h,int msg,nint w,nint l,ref bool handled){
  if(msg==0xff && Press!=null){
   uint size=128,header=(uint)(8+2*IntPtr.Size);
   uint len=GetRawInputData(l,0x10000003,buffer,ref size,header);
   if(len<=128 && len>=header+6 && Marshal.ReadInt32(buffer)==0 && (Marshal.ReadInt16(buffer,(int)header+4)&0x15)!=0){
    uint pos=GetMessagePos();
    Press(new NativePoint{X=(short)pos,Y=(short)(pos>>16)});
   }
  }
  if(msg==0x21){handled=true;return 3;}return 0;
 }
 public void Move(int left,int top,int width,int height,int radius){
  if(width<=0 || height<=0 || source.IsDisposed)return;
  // 布局和拖动始终使用客户区像素。只在提交给浮层窗口时转换到虚拟桌面坐标。
  NativePoint pos=new(){X=left,Y=top};
  if(overlay && !ClientToScreen(host,ref pos)){Hide();return;}
  if(Visible && Left==left && Top==top && Width==width && Height==height &&
     pos.X==lastPosition.X && pos.Y==lastPosition.Y)return;
  bool resize=Width!=width || Height!=height;
  const int noActivate=0x10,show=0x40,noOwnerZOrder=0x200,noZOrder=4;
  if(!Host.SetWindowPos(Handle,0,pos.X,pos.Y,width,height,
     noActivate|show|noOwnerZOrder|(overlay && Visible?noZOrder:0))){Hide();return;}
  lastPosition=pos;
  Left=left;Top=top;Width=width;Height=height;
  if(resize){
   nint region=CreateRoundRectRgn(0,0,width+1,height+1,radius*2,radius*2);
   if(region!=0 && SetWindowRgn(Handle,region,true)==0)DeleteObject(region);
  }
  Visible=true;
 }
 public void Hide(){if(Visible && !source.IsDisposed)ShowWindow(Handle,0);Visible=false;}
 public void Dispose(){
  if(!source.IsDisposed)source.Dispose();
  if(buffer!=0){Marshal.FreeHGlobal(buffer);buffer=0;}
 }
}

class Embedded(MonitorSignals signals, bool open,string? test,Action? waitForHost=null) {
 // 应用启动事件早于窗口创建。第一次最多等一分钟，窗口重建只留两秒。
 public static void Follow(MonitorSignals signals){
  var retry=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(400)};
  long deadline=Environment.TickCount64+60000;
  void Wait()=>retry.Start();
  void WindowLost(){
   deadline=Environment.TickCount64+2000;
   Wait();
  }
  void Attach(){
   if(signals.Setup.WaitOne(0)){retry.Stop();signals.ShowSetup();return;}
   if(signals.Stop.WaitOne(0) || Environment.TickCount64>=deadline){
    retry.Stop();Application.Current.Shutdown();return;
   }
   var found=Host.Find();
   if(found.handle==0 || !Child.IsWindow(found.handle)){Wait();return;}
   retry.Stop();
   var next=new Embedded(signals,false,null,WindowLost);
   try{next.Start(found);}
   catch(Exception e){
    next.Detach();
    System.Diagnostics.Debug.WriteLine(e);
    Wait();
   }
  }
  retry.Tick+=(_,_)=>Attach();
  Attach();
 }
 readonly Engine engine=new();
 readonly Live live=new();
 readonly Composer composer=new();
 int available=-1;
 long dismiss;
 readonly Preferences prefs=test==null?Preferences.Load():new();
 bool useOverlay;
 readonly CancellationTokenSource cancel=new();
 readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(65)};
 Panels ui=null!;
 Child strip=null!,card=null!;
 int pid,tick,previousTab=-1;
 nint host;
 bool dragging,moved,menu,expanded,wasForeground,listening;
 void Outside(Child.NativePoint p){
  if(!expanded || menu || dragging)return;
  nint hit=Child.WindowFromPoint(p);
  if(hit==strip.Handle)return;
  if(hit==card.Handle && Host.GetWindowRect(card.Handle,out var r)){
   double d=Scale;
   if(p.X>=r.Left+14*d && p.X<r.Right-14*d && p.Y>=r.Top+10*d && p.Y<r.Bottom-18*d)return;
  }
  Collapse();
 }
 void Unlisten(){
  if(listening){card.Listen(false);listening=false;}
  card.Press=null;
 }
 int x0,y0,right,mode;
 long entered,left,painted,streamTick;
 string? metric;
 void FocusMetric(string? key){
  metric=key;
  (strip.Root.Child as StatusStrip)?.Highlight(key);
 }
 TipStage? ready;
 void PrepareTips(){
  if(mode!=0 || !prefs.Preview || menu || dragging || card.Root.Child is Viewbox {Child:TipStage})return;
  var stage=ready??=new TipStage();
  var s=engine.View.Current;
  foreach(string key in new[]{"速度","首字","上下文"}){
   stage.Refresh(key,s,ui.Active(s),false);
   stage.Align(280);
  }
  if(card.Root.Child==null){
   card.Root.Child=new Viewbox{Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,VerticalAlignment=VerticalAlignment.Top,Child=stage};
   ready=null;
  }
 }
 void ShowTip(string key){
  transition++;
  if(dismiss!=0 || card.Root.Opacity<1)Motion.Fade(card.Root,1,95);
  FocusMetric(key);
  dismiss=0;
  if(mode==1 && card.Root.Child is Viewbox {Child:TipStage stage} && MetricTip.Supports(key)){
   var s=engine.View.Current;
   stage.Refresh(key,s,ui.Active(s),true);
   Position();return;
  }
  mode=1;Layout(true);
 }
 Frame? shown;
 double panelWidth,panelHeight;
 bool firstPaint=true;
 volatile string sampling="";
 double revealStart, revealEnd;
 bool inputReady,externalClosed,layerCovered,layerRestored,reopened;
 [DllImport("user32")]static extern nint GetTopWindow(nint h);
 bool Above(Child upper,Child lower){
  if(!useOverlay)return GetTopWindow(host)==upper.Handle;
  // 弹窗属于桌面层，不能在宿主的子窗口列表中查找。只比较这两个窗口的顺序。
  for(nint h=lower.Handle,i=0;h!=0 && i<512;i++){
   h=Child.GetWindow(h,3); // GW_HWNDPREV
   if(h==upper.Handle)return true;
  }
  return false;
 }
 void RestoreLayer(){strip.Raise();card.Raise();}
 double overviewScroll=-1;
 bool reachedEnd,keptOffset;
 bool testPanel,testTabs,testTransition,testCollapsed;
 int initialTab;
 bool rangesOk=true, curveMoving, digitsMoving;
 Frame? rangeFixture;
 // 嵌入测试切换周期时使用确定的跨日样本，避免依赖历史索引完成的时机。
 static Frame RangeFixture(Snapshot sample){
  var calls=new[]{17,9,5,4,3,2,1,0}.Select((day,n)=>{
   long input=(n+2)*17000, output=900+n*60;
   return new Call(DateTime.Today.AddDays(-day),"test","test",$"sample-{n}",
       new Usage(input,input-3400,output,450,input+output));
  }).ToArray();
  return new Frame(sample.Info.Id,[sample with {Calls=calls,Turns=[]}],1,"");
 }
 static IEnumerable<DependencyObject> Descendants(DependencyObject root){
  for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
   var child=VisualTreeHelper.GetChild(root,i);
   yield return child;
   foreach(var item in Descendants(child))yield return item;
  }
 }
 void TestRange(string name,int days){
  var button=Descendants(card.Root).OfType<Border>()
    .FirstOrDefault(b=>System.Windows.Automation.AutomationProperties.GetName(b)==name);
  button?.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){
   RoutedEvent=UIElement.MouseLeftButtonUpEvent
  });
  rangesOk&=button!=null && ui.Days==days;
 }
 double midHeight,finalHeight;
 bool settled;
 string TestFile=>Path.Combine(AppContext.BaseDirectory,"mount-test.json");
 public void Start((int pid,nint handle)? found=null,bool? overlay=null){
  (pid,host)=test!=null?(0,(nint)long.Parse(test)):found??Host.Find();
  if(test!=null)engine.View=Demo.Create();
  if(host==0 || !Child.IsWindow(host))throw new InvalidOperationException("请先打开 Codex");
  Dark=IsDark(prefs.Theme);ui=new(prefs,()=>Layout(true),Quit){Collapse=Collapse};
  useOverlay=overlay??prefs.Overlay;
  strip=new Child(host,"状态",useOverlay);card=new Child(host,"内容",useOverlay);
  strip.Root.Cursor=Cursors.Hand;
  if(test==null)_=Task.Run(()=>composer.Watch(host,cancel.Token));
  var popup=new ContextMenu();
  void Add(string title,Action action){var it=new MenuItem{Header=title};it.Click+=(_,_)=>action();popup.Items.Add(it);}
  Add("查看用量",()=>Open(0));Add("设置",()=>Open(4));Add("退出 Codex Pulse",Quit);
  popup.Opened+=(_,_)=>{menu=true;Close();};popup.Closed+=(_,_)=>menu=false;
  strip.Root.ContextMenu=popup;
  strip.Root.MouseEnter+=(_,_)=>{
   entered=Environment.TickCount64;
   strip.Root.Dispatcher.InvokeAsync(PrepareTips,DispatcherPriority.ContextIdle);
  };
  strip.Root.MouseLeave+=(_,_)=>{entered=0;left=Environment.TickCount64;};
  card.Root.MouseLeave+=(_,_)=>left=Environment.TickCount64;
  card.Root.MouseLeftButtonUp+=(_,e)=>{if(!expanded && !e.Handled)Open();};
  strip.Root.MouseLeftButtonDown+=(_,e)=>{
   if(!Child.GetCursorPos(out var cursor))return;
   moved=false;dragging=true;x0=cursor.X;y0=cursor.Y;right=prefs.ComposerOffset;
   strip.Root.CaptureMouse();e.Handled=true;
  };
  strip.Root.MouseMove+=(_,e)=>{
   if(!dragging && !menu && test==null && mode==1 && strip.Root.Child is StatusStrip bar){
    var key=bar.MetricAt(e.GetPosition(bar).X);
    if(key!=null && key!=metric)ShowTip(key);
    return;
   }
   if(!dragging || !Child.GetCursorPos(out var p))return;
   if(!moved && Math.Abs(p.X-x0)+Math.Abs(p.Y-y0)<6)return;
   moved=true;Close();double scale=Scale;
   prefs.ComposerOffset=Math.Max(0,right-(int)((p.X-x0)/scale));Position();
  };
  strip.Root.MouseLeftButtonUp+=(_,e)=>{
   if(!dragging)return;
   dragging=false;strip.Root.ReleaseMouseCapture();
   if(moved)ui.SavePreferences();else if(expanded)Collapse();else Open();
   e.Handled=true;
  };
  strip.Root.LostMouseCapture+=(_,_)=>dragging=false;
  if(test==null)_=Task.Run(()=>engine.Watch(()=>pid,cancel.Token));
  if(test==null)_=Task.Run(()=>live.Watch(()=>(host,sampling),cancel.Token));
  timer.Tick+=(_,_)=>Tick();timer.Start();Layout(true);
  if(test==null && (!prefs.Saved || prefs.Overlay!=useOverlay)){
   prefs.Overlay=useOverlay;
   ui.SavePreferences();
  }
  if(open)pendingOpen=Environment.TickCount64+15000;
  else if(test==null)strip.Root.Dispatcher.InvokeAsync(PrepareTips,DispatcherPriority.ApplicationIdle);
 }
 double Scale=>Math.Max(1,Host.GetDpiForWindow(host)/96d);
 long holdDashboard,pendingOpen;
 int transition;
 void Collapse(){
  if(!expanded || !Motion.On || card.Root.Child is not Viewbox {Child:FrameworkElement page}){Close();return;}
  int id=++transition;
  Unlisten();FocusMetric(null);dismiss=0;expanded=false;mode=0;entered=0;
  ui.Pin=null;engine.Pinned=null;engine.History=engine.IncludeAgents=false;previousTab=-1;
  page.IsHitTestVisible=false;
  Motion.Dashboard(page,false,()=>{if(id==transition && mode==0)card.Hide();});
 }
 void Close(){
  transition++;
  if(card.Root.Child is Viewbox {Child:TipStage stage})stage.Stop();
  Unlisten();FocusMetric(null);dismiss=0;expanded=false;mode=0;card.Hide();entered=0;ui.Pin=null;engine.Pinned=null;engine.History=engine.IncludeAgents=false;previousTab=-1;}
 void Open(int? tab=null){
  pendingOpen=0;
  transition++;FocusMetric(null);dismiss=0;Motion.Fade(card.Root,1,110);
  mode=2;expanded=true;ui.Pin=null;ui.Navigate(tab??prefs.LastTab);
  if(expanded && !listening){card.Press=Outside;listening=card.Listen(true,test==null);}
 }
 internal void Detach(){
  if(card!=null)Unlisten();
  timer.Stop();cancel.Cancel();card?.Dispose();strip?.Dispose();ui?.FlushPreferences();
 }
 void Quit(){Detach();Application.Current.Shutdown();}
 // 同一 Codex 进程可能重建主窗口。旧子控件销毁后，只在原进程中短暂寻找新窗口。
 void Reconnect(){
  Detach();
  if(waitForHost!=null){waitForHost();return;}
  var retry=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(350)};
  int attempts=0;
  retry.Tick+=(_,_)=>{
   if(signals.Setup.WaitOne(0)){retry.Stop();signals.ShowSetup();return;}
   if(signals.Stop.WaitOne(0) || ++attempts>20){
    retry.Stop();Application.Current.Shutdown();return;
   }
   var next=Host.Find();
   if(next.pid!=pid || next.handle==0 || !Child.IsWindow(next.handle))return;
   retry.Stop();
   new Embedded(signals,false,null).Start(next);
  };
  retry.Start();
 }
 Slot? lastAnchor;
 double lastScale;
 bool Foreground(){
  nint fg=Host.GetForegroundWindow();
  return fg==host || useOverlay && fg!=0 && (fg==strip.Handle || fg==card.Handle);
 }
 void Conceal(){
  sampling="";
  if(mode!=0 || card.Visible)Close();
  strip.Hide();
 }
 // 宿主先改变尺寸，输入框的位置稍后才更新。这段时间只移动已经展开的面板，
 // 保持距右下角的距离，状态条等到拿到新坐标再显示，避免挡住原生按钮。
 internal static Slot? ResizeAnchor(Slot? previous,int width,int height,long now){
  if(previous==null || now-previous.At>900 || previous.HostWidth==width && previous.HostHeight==height)return null;
  int dx=width-previous.HostWidth,dy=height-previous.HostHeight;
  return new Slot(previous.Left+dx,previous.Right+dx,previous.Center+dy,width,height,previous.At,previous.Scale);
 }
 void Position(){
  if(!Child.GetClientRect(host,out var r) || r.Right<190 || r.Bottom<60 ||
     test==null && (Host.IsIconic(host) || useOverlay && !Foreground())){
   if(useOverlay)Conceal();
   return;
  }
  double d=Scale;
  if(d!=lastScale){
   available=-1;lastAnchor=null;lastScale=d;
   if(test==null)composer.Refresh();
  }
  int px(double dip)=>(int)Math.Round(dip*d);
  long now=Environment.TickCount64;
  var anchor=test==null?composer.Current:new Slot(px(85),r.Right-px(190),r.Bottom-px(37),r.Right,r.Bottom,now,d);
  bool locating=false;
  if(anchor==null || !anchor.Fits(r.Right,r.Bottom,d,now)){
   locating=true;
   strip.Hide();
   anchor=expanded && card.Visible?ResizeAnchor(lastAnchor,r.Right,r.Bottom,now):null;
   if(anchor==null){if(mode!=0)Close();return;}
  }else lastAnchor=anchor;
  int space=anchor.Right-anchor.Left;
  if(space<px(18)){strip.Hide();if(mode!=0)Close();return;}
  if(available!=space || strip.Root.Child==null){
    available=space;strip.Root.Child=ui.Capsule(engine.View.Current,space/d-3,strip.Root.Child as StatusStrip);
  }
  var content=(FrameworkElement)strip.Root.Child;
  content.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
  int width=Math.Min(space,px(content.DesiredSize.Width+1)),height=px(25);
  int shift=Math.Clamp(px(prefs.ComposerOffset),0,space-width);
  int x=anchor.Right-width-shift,y=anchor.Center-(height+1)/2;
  if(dragging && moved)prefs.ComposerOffset=(int)Math.Round(shift/d);
  if(!locating)strip.Move(x,y,width,height,0);
  if(mode==0)return;
  int w=Math.Min(r.Right-px(14),px(panelWidth)),h=Math.Min(y-px(14),px(panelHeight));
  if(w<px(190)||h<px(75)){Close();return;}
  if(expanded && card.Root.Child is Viewbox {Child:Border frame}){
   var layout=Panels.DashboardSize(w/d,h/d);
   frame.Width=layout.Width-frame.Margin.Left-frame.Margin.Right;
   frame.Height=layout.Height-frame.Margin.Top-frame.Margin.Bottom;
   double fit=Math.Min(1,Math.Min(w/(layout.Width*d),h/(layout.Height*d)));
   w=Math.Min(w,px(layout.Width*fit));h=Math.Min(h,px(layout.Height*fit));
  }
  int cx=Math.Clamp(x+width-w,px(7),Math.Max(px(7),r.Right-w-px(7)));
  int cy=y-h+(expanded?-px(6):px(5));
  if(mode==1 && card.Root.Child is Viewbox {Child:TipStage stage} && content is StatusStrip bar){
   cx=Math.Clamp(x+width+px(186)-w,px(7),Math.Max(px(7),r.Right-w-px(7)));
   double scale=Math.Min(d,Math.Min(w/352d,h/320d));
   stage.Width=Math.Max(352,w/scale);stage.Height=h/scale;
   stage.Strip=bar;
   stage.Align((x+bar.Center(metric!)*d-cx-w/2d)/scale+stage.Width/2);
  }
  card.Move(cx,cy,w,h,expanded?px(15):0);
 }
 void Layout(bool force){
  if(dragging || menu)return;
  var f=rangeFixture??engine.View;var now=Environment.TickCount64;
  engine.History=expanded && ui.Tab is 2 or 3;
  engine.IncludeAgents=expanded && ui.Tab==1;
  engine.Pinned=expanded?ui.Pin:null;
  var reading=live.Current;
  bool active=prefs.LiveText && reading!=null && reading.Fresh && reading.Thread==f.Active &&
     (f.Current?.Messages.LastOrDefault()?.End??0)<DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()-(now-reading.Tick)-150;
  var newTick=active?reading!.Tick:0;
  if(!force && shown==f && newTick==streamTick && now-painted<(f.Current?.Busy==true?2500:15000))return;
  if(!force && card.Inside && Mouse.LeftButton==MouseButtonState.Pressed)return;
  if(!force && card.Inside && expanded && ui.Tab==1 && shown==f)return;
  // 切页过程中保留正在运动的导航和内容，下一次刷新再追上最新快照。
  if(!force && expanded && now<holdDashboard)return;
  // 用量统计刷新会替换整个滚动视口，等本次滚动结束再取最新数据。
  if(!force && expanded && ui.Tab==2 && card.Root.Tag is DockPanel chartDock &&
     Panels.Viewer(chartDock) is WheelScroll {Moving:true})return;
  bool streamChanged=streamTick!=newTick;
  streamTick=newTick;painted=now;
  if(streamChanged && !force && expanded && ui.Tab==0 && shown==f && ui.Summary is {Matching:true} summary && ui.Selected(f) is Snapshot snap){
    ui.Stream=active?reading:null;
    summary.Refresh(snap,ui.Active(snap));
    strip.Root.Child=ui.Capsule(f.Current,available<0?600:available/Scale-3,strip.Root.Child as StatusStrip);
    return;
  }
  bool switching=expanded && card.Visible && previousTab>=0 && previousTab!=ui.Tab;
  bool renderBody=force || ui.Tab==0 || shown!=f;
  Dark=IsDark(prefs.Theme);
  // 数据未变的页签切换不需要重新测量状态栏，也不改变子窗口的位置。
  bool reuseStrip=switching && shown==f && !streamChanged && strip.Root.Child is StatusStrip { MatchesTheme:true };
  shown=f;ui.Stream=active?reading:null;
  bool animate=force && (firstPaint || previousTab!=ui.Tab || !card.Visible || mode==1);
  // 最低非零 alpha 仅为分层窗口字间空白保留鼠标命中，避免出现分隔或色块。
  strip.Root.Background=B(Dark?"#01000000":"#01FFFFFF");card.Root.Background=Brushes.Transparent;
  if(!force)Motion.Entering=false;
  if(!reuseStrip){
   strip.Root.Child=ui.Capsule(f.Current,available<0?600:available/Scale-3,strip.Root.Child as StatusStrip);
  }
  if(expanded && ui.Tab==4 && !renderBody && streamChanged)ui.Options?.Preview(f.Current,ui.Active(f.Current));
  if(mode!=0 && (!expanded || renderBody)){
   Motion.Entering=animate;
   FrameworkElement page;
   var current=previousTab>=0?card.Root.Tag as DockPanel:null;
   if(expanded){
    double offset=previousTab==ui.Tab && !(force && ui.Tab==1) && card.Root.Tag is FrameworkElement old?Panels.Viewer(old).VerticalOffset:0;
    var body=ui.Dashboard(f,switching,current);
    // 动画期间固定数据快照，过渡结束后读取最新帧。快速切换只刷新最终停留页。
    if(switching && Panels.Pages(body).NeedsRefresh(f,ui.Selected(f)))shown=null;
    if(force && Motion.On)holdDashboard=Environment.TickCount64+(switching?240:ui.Tab==2?340:270);
    card.Root.Tag=body;
    if(offset>0 && Panels.Viewer(body) is not WheelScroll {Moving:true})Panels.Viewer(body).ScrollToVerticalOffset(offset);
    // 刚开始收起就重新打开时，让同一个面板从当前缩放和透明度折返。
    if(card.Root.Child is Viewbox {Child:Border frame} &&
       (previousTab>=0 || card.Visible && !frame.IsHitTestVisible)){
     frame.IsHitTestVisible=true;
     if(frame.Child!=body)frame.Child=body;
     frame.Background=B(Motion.Paper);frame.BorderBrush=B(Line);page=frame;
    }else page=Motion.Frame(body);
    if(animate && ui.Tab==0)ui.Summary?.RevealPlot();
    previousTab=ui.Tab;
    panelWidth=Panels.Width;
    panelHeight=Panels.Height;
   }else{
    card.Root.Tag=null;
    var existing=(card.Root.Child as Viewbox)?.Child;
    if(MetricTip.Supports(metric)){
     var cached=existing as TipStage??ready;
     var stage=cached!=null && cached.Night==Dark?cached:new TipStage();
     ready=null;
     stage.Refresh(metric!,f.Current,ui.Active(f.Current),card.Visible && existing==stage);
     card.Root.Background=null;page=stage;
     ((StatusStrip)strip.Root.Child).Highlight(metric);
    }else page=ui.Preview(f.Current,existing as HoverSheet);
    if(existing==page && (page is HoverSheet or TipStage) && card.Visible && !force){Motion.Entering=false;Position();return;}
    page.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
    panelWidth=page is TipStage?560:page.DesiredSize.Width;panelHeight=page is TipStage?320:page.DesiredSize.Height;
   }
   // 重复悬停时复用容器，避免同一个面板被挂到两个父元素。
   if(card.Root.Child is Viewbox view){
    if(view.Child!=page)view.Child=page;
   }else card.Root.Child=new Viewbox{Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Top,Child=page};
   if(animate && page is TipStage){if(!card.Visible)Motion.OpenSheet(page);}
   else if(animate && page is HoverSheet hover)hover.Reveal();
   else if(animate && expanded){if(!switching)Motion.Dashboard(page,true);}
   else if(animate)Motion.Reveal(page);
   firstPaint=false;
  }
  if(!reuseStrip)Position();
 }
 // 空闲时分次准备字体和控件模板，避免第一次点击承担所有页面的初始化开销。
 int warmTab;
 bool preparing;
 void WarmPage(){
  if(warmTab>=Panels.Tabs.Length || mode!=0 || dragging || menu || cancel.IsCancellationRequested || engine.View.Current is not {} snapshot)return;
  var preview=new Panels(prefs,()=>{},()=>{}){Tab=warmTab};
  var single=new Frame(snapshot.Info.Id,[snapshot],1,"");
  var page=Motion.Frame(preview.Dashboard(single));
  var size=new Size(Panels.Width,Panels.Height);
  page.Measure(size);
  page.Arrange(new Rect(size));
  warmTab++;
 }
 void Tick(){
  tick++;
  if(signals.Stop.WaitOne(0)){Quit();return;}
  if(signals.Setup.WaitOne(0)){Detach();signals.ShowSetup();return;}
  if(!Child.IsWindow(host) || !Child.IsWindow(strip.Handle) || !Child.IsWindow(card.Handle)){
   if(test==null)Reconnect();else Quit();return;
  }
  long now=Environment.TickCount64;
  if(signals.Open.WaitOne(0))pendingOpen=now+15000;
  bool foreground=Foreground();
  if(test==null && useOverlay && (Host.IsIconic(host) || !foreground && !menu)){
   wasForeground=false;
   if(dragging){dragging=false;strip.Root.ReleaseMouseCapture();}
   Conceal();return;
  }
  if(test==null && foreground!=wasForeground){
    wasForeground=foreground;
    if(foreground){composer.Refresh();RestoreLayer();}
    else if(dragging){dragging=false;strip.Root.ReleaseMouseCapture();}
  }
  if(test==null && foreground && tick%8==0 && strip.Visible && Host.GetWindowRect(strip.Handle,out var box)){
    var hit=Child.WindowFromPoint(new(){X=(box.Left+box.Right)/2,Y=(box.Top+box.Bottom)/2});
    if(hit!=strip.Handle && hit!=card.Handle && Host.GetAncestor(hit,2)==host)RestoreLayer();
  }
  if(test==null && (!foreground || Host.IsIconic(host)) && !menu && !dragging){
   sampling="";if(mode!=0)Close();if(Host.IsIconic(host))return;
  }
  sampling=prefs.LiveText && foreground && engine.View.Current?.Busy==true?engine.View.Active:"";
  if(test==null && foreground && !dragging && !menu && !expanded && prefs.Preview && strip.Inside && strip.Root.Child is StatusStrip bar){
   var key=bar.MetricAt(Mouse.GetPosition(bar).X);
   if(key!=null){
    if(mode==1 && key!=metric)ShowTip(key);
    else if(mode==0){
     bar.Highlight(key);
     if(entered!=0 && now-entered>=160)ShowTip(key);
    }
   }
  }else if(mode==0 && strip.Root.Child is StatusStrip idle)idle.Highlight(null);
  if(test==null && mode==1){
    if(card.Inside || strip.Inside){
      if(dismiss>0){dismiss=0;Motion.Fade(card.Root,1,110);}
    }else if(now-left>150){
      if(dismiss==0){dismiss=now;Motion.Fade(card.Root,0,135);}
      else if(now-dismiss>=145)Close();
    }
  }
  if(test==null && expanded && !listening && Mouse.LeftButton==MouseButtonState.Pressed && Child.GetCursorPos(out var pointer))Outside(pointer);
  Layout(false);Position();
  // 启动时定位输入框是异步的。等状态栏可用后再展开，避免首帧立即关闭面板。
  if(pendingOpen!=0 && foreground && strip.Visible && !menu && !dragging && now<=pendingOpen)Open();
  if(warmTab<Panels.Tabs.Length && mode==0 && !dragging && !menu && engine.View.Current!=null)
   strip.Root.Dispatcher.InvokeAsync(WarmPage,DispatcherPriority.ApplicationIdle);
  if(expanded && now>=holdDashboard && card.Root.Tag is DockPanel dock &&
     Panels.Pages(dock).Children.Count<Panels.Tabs.Length && !preparing){
   preparing=true;
   strip.Root.Dispatcher.InvokeAsync(()=>{
    preparing=false;
    if(expanded && card.Root.Tag==dock && Environment.TickCount64>=holdDashboard && !cancel.IsCancellationRequested){
     Motion.Entering=false;
     ui.PrepareNext(dock,rangeFixture??engine.View);
    }
   },DispatcherPriority.ApplicationIdle);
  }
  if(test!=null)TestTick();
 }
 TipStage? original;
 Rect initialBounds;
 Rect Bounds()=>new(card.Left,card.Top,card.Width,card.Height);
 void TestTick(){
  if(tick==5){
   using var cover=new Child(host,"遮挡测试",useOverlay);
   cover.Root.Background=B(Ink);
   cover.Move(strip.Left,strip.Top,strip.Width,strip.Height,0);
   layerCovered=Above(cover,strip);
   RestoreLayer();layerRestored=Above(strip,cover);
  }
  if(tick==6)PrepareTips();
  if(tick==8){
   ShowTip("速度");original=(TipStage)((Viewbox)card.Root.Child).Child;
   revealStart=original.Opacity;initialBounds=Bounds();testTransition=true;
  }
  if(tick>=9 && tick<=20 && original is {} stage){
   testTransition&=card.Visible && Bounds()==initialBounds && ((Viewbox)card.Root.Child).Child==stage && stage.Coverage is >=.33 and <=1.01;
   if(tick==10){testTransition&=stage.Key=="速度";ShowTip("首字");}
   if(tick==11)testTransition&=stage.Key=="首字";
   if(tick==12)ShowTip("上下文");
   if(tick==13)midHeight=stage.PresentedHeight;
   if(tick==14){
    double before=stage.PresentedHeight,visible=stage.Coverage;
    ShowTip("首字");
    testTransition&=stage.PresentedHeight==before && stage.Coverage==visible;
    // 收回的首帧也必须保留内容，尤其是列表已完全展开时。
    testTransition&=stage.Coverage is >=.33 and <=1.01;
   }
   if(tick==15)ShowTip("速度");
   if(tick==16)ShowTip("上下文");
   if(tick==20){
    finalHeight=stage.PresentedHeight;settled=stage.Settled;revealEnd=stage.Opacity;
    testPanel=card.Visible && stage.PresentedHeight>55 && stage.Key=="上下文";
    Open();
    initialTab=ui.Tab;
    if(initialTab!=0)ui.Navigate(0);
   }
  }
  if(tick==21 && card.Root.Tag is FrameworkElement page){
   var viewer=Panels.Viewer(page);
   overviewScroll=viewer.ScrollableHeight;
   viewer.ScrollToBottom();
  }
  if(tick==22 && card.Root.Tag is FrameworkElement bottom){
   var viewer=Panels.Viewer(bottom);
   reachedEnd=overviewScroll>0 && Math.Abs(viewer.VerticalOffset-viewer.ScrollableHeight)<1;
   Layout(true);
  }
  if(tick==23 && card.Root.Tag is FrameworkElement refreshed){
   keptOffset=Math.Abs(Panels.Viewer(refreshed).VerticalOffset-overviewScroll)<1;
  }
  if(tick==27 && engine.View.Current is {} sample)rangeFixture=RangeFixture(sample);
  if(tick==43)rangeFixture=null;
  if(tick is 24 or 27 or 43 or 48)ui.Navigate(ui.Tab+1);
  if(tick==32)TestRange("近 30 天",30);
  if(tick==34)TestRange("今天",1);
  if(tick==36)TestRange("近 7 天",7);
  if(tick is 33 or 35 or 37){
   curveMoving|=ui.HistoryChart is {Blend:<1};
   digitsMoving|=Descendants(card.Root).OfType<RollingValue>().Any(value=>value.Moving);
  }
  if(tick==42)rangesOk&=ui.HistoryChart is {Blend:>=.999} && ui.Days==7 &&
    !Descendants(card.Root).OfType<RollingValue>().Any(value=>value.Moving);
  if(tick==54){
   testTabs=ui.Tab==4 && card.Visible && card.Root.ActualWidth>300 &&
      card.Root.Tag is FrameworkElement current && Panels.Pages(current).Current.Opacity>.99 &&
      Panels.Pages(current).Children.Cast<Border>().Count(p=>p.Opacity>.001 || p.IsHitTestVisible)==1;
   inputReady=listening && expanded;card.Press?.Invoke(new(){X=-30000,Y=-30000});externalClosed=inputReady && !expanded && !listening;}
  if(tick==55)Open();
  if(tick==59){
   reopened=ui.Tab==Panels.Tabs.Length-1 && expanded && card.Visible && listening &&
      card.Root.Child is Viewbox {Child:Border {IsHitTestVisible:true,Opacity:>.99}};
   Collapse();
  }
  if(tick==64){
   testCollapsed=!card.Visible;
   bool parent=strip.Attached && card.Attached;
   File.WriteAllText(TestFile,JsonSerializer.Serialize(new {parent,midHeight,finalHeight,settled,layerCovered,layerRestored,initialTab,rangesOk,curveMoving,digitsMoving,reopened,inputReady,externalClosed,overviewScroll,reachedEnd,keptOffset,revealStart,revealEnd,testPanel,testTransition,testTabs,testCollapsed,strip.Width,strip.Height,cardWidth=card.Width,cardHeight=card.Height}));
   Quit();
  }
 }
}
