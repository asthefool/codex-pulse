using System.Windows.Automation;
using A=System.Windows.Automation.AutomationElement;
namespace CodexPulse;

// 所有位置都按宿主客户区的物理像素记录。只请求几何属性，不读输入框内容。
record Slot(int Left,int Right,int Center,int HostWidth,int HostHeight,long At,double Scale){
 // 宿主边缘可能抖动一个物理像素，远小于工具栏预留的边距。
 public bool Fits(int width,int height,double scale,long now)=>
    Math.Abs(HostWidth-width)<=1 && Math.Abs(HostHeight-height)<=1 && Scale==scale && now-At<=2400;
}
class Composer {
 static readonly TreeWalker walk=TreeWalker.RawViewWalker;
 static readonly PropertyCondition editor=new(A.ControlTypeProperty,ControlType.Edit);
 static readonly OrCondition tools=new(new PropertyCondition(A.ControlTypeProperty,ControlType.Button),
   new PropertyCondition(A.ControlTypeProperty,ControlType.Image),new PropertyCondition(A.ControlTypeProperty,ControlType.ComboBox),
   new PropertyCondition(A.ControlTypeProperty,ControlType.CheckBox));
 public volatile Slot? Current;
 A? body;
 static A? FindBody(nint h){
  var edits=A.FromHandle(h)?.FindAll(TreeScope.Descendants,editor);
  if(edits==null)return null;
  for(int i=edits.Count-1;i>=0;i--){
   var e=edits[i];
   if(!e.Current.ClassName.StartsWith("ProseMirror") || e.Current.IsOffscreen)continue;
   for(int j=0;j<5;j++){
    e=walk.GetParent(e);if(e==null)break;
    if(e.Current.ClassName.Contains("ComposerLayoutBody"))return e;
   }
  }
  return null;
 }
 public static Slot? Locate(Rect bounds,Rect[] controls,double scale,int width,int height){
  if(bounds.IsEmpty || bounds.Width<160*scale || bounds.Bottom>height+4 || bounds.Left<0 || bounds.Right>width+5)return null;
  var buttons=controls.Where(r=>!r.IsEmpty && r.Width>=15*scale && r.Height>=18*scale && r.Height<45*scale
     && r.Bottom<=bounds.Bottom+3 && r.Bottom>bounds.Bottom-22*scale && r.Left>=bounds.Left-1 && r.Right<=bounds.Right+1).OrderBy(r=>r.Left).ToArray();
  if(buttons.Length<2)return null;
  var last=buttons[^1];double cy=last.Y+last.Height/2;
  var row=controls.Where(r=>!r.IsEmpty && r.Width>5*scale && r.Height>5*scale && Math.Abs(r.Y+r.Height/2-cy)<6*scale
    && r.Left>=bounds.Left-1 && r.Right<=bounds.Right+1).OrderBy(r=>r.Left).ToArray();
  double end=bounds.Left+10*scale,best=0,left=0,right=0;
  foreach(var r in row){
    if(r.Left-end>best && r.Left>bounds.Left+bounds.Width*.4){best=r.Left-end;left=end;right=r.Left;}
    end=Math.Max(end,r.Right);
  }
  if(best<50*scale)return null;
  return new((int)Math.Ceiling(left+9*scale),(int)Math.Floor(right-6*scale),(int)Math.Round(cy),width,height,Environment.TickCount64,scale);
 }
 Slot? Read(nint h){
  uint dpi=Host.GetDpiForWindow(h);
  if(!Child.GetClientRect(h,out var area))return null;
  Child.NativePoint origin=new();
  if(!Child.ClientToScreen(h,ref origin))return null;
  // 已定位时只读取工具栏。节点失效、移出视口或宿主切换时再遍历整棵 UIA 树。
  body??=FindBody(h);
  if(body==null || body.Current.IsOffscreen){body=null;return null;}
  var bounds=body.Current.BoundingRectangle;
  if(bounds.IsEmpty){body=null;return null;}
  bounds.Offset(-origin.X,-origin.Y);
  var rects=new List<Rect>();
  var cache=new CacheRequest{AutomationElementMode=AutomationElementMode.None};
  cache.Add(A.BoundingRectangleProperty);
  using(cache.Activate()){
   foreach(A item in body.FindAll(TreeScope.Descendants,tools)){
    var r=item.Cached.BoundingRectangle;
    if(!r.IsEmpty){r.Offset(-origin.X,-origin.Y);rects.Add(r);}
   }
  }
  // UIA 读取期间可能已跨屏，不能用新 DPI 解释上一块屏幕的坐标。
  if(dpi==0 || dpi!=Host.GetDpiForWindow(h))return null;
  return Locate(bounds,rects.ToArray(),dpi/96d,area.Right,area.Bottom);
 }
 readonly SemaphoreSlim wake=new(0,1);
 // 只在用户从启动页主动连接时预检。UIA 查询可能等待桌面端响应，不能阻塞启动页。
 internal static async Task<bool> Ready(nint handle){
  var probe=Task.Run(async ()=>{
   var composer=new Composer();
   for(int attempt=0;attempt<5;attempt++){
    try{if(composer.Read(handle)!=null)return true;}
    catch(Exception){return false;}
    await Task.Delay(240);
   }
   return false;
  });
  try{return await probe.WaitAsync(TimeSpan.FromSeconds(3));}
  catch(TimeoutException){return false;}
 }
 public void Refresh(){if(wake.CurrentCount==0)wake.Release();}
 public async Task Watch(nint h,CancellationToken cancel){
  while(!cancel.IsCancellationRequested){
   bool hadSlot=Current!=null;
   try{
    if(wake.Wait(0))body=null;
    if(Host.IsIconic(h)){Current=null;body=null;}
    else {Current=Read(h);if(Current==null)body=null;}
   }catch(Exception){body=null;Current=null;}
   // 后台也只在首次空读时快速复查一次，避免下一次轮询超过保留时限。
   int delay=Host.GetForegroundWindow()==h || hadSlot && Current==null ? (Current==null?180:210) : 1100;
   if(await wake.WaitAsync(delay,cancel))body=null;
  }
 }
 public static int Inspect(string dest){
  var c=new Composer();var h=Host.Find().handle;
  using var log=new StreamWriter(dest);
  for(int i=0;i<6;i++){
   long t=Environment.TickCount64;
   var slot=c.Read(h);log.WriteLine($"{slot} {Environment.TickCount64-t}ms");Thread.Sleep(160);
  }
  return 0;
 }
}
