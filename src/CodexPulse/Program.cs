using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using static CodexPulse.UI;
namespace CodexPulse;
// --welcome 必须能独立唤回启动页，即使状态栏本身完全不可见。
sealed record MonitorSignals(EventWaitHandle Open, EventWaitHandle Stop, EventWaitHandle Setup)
{
    public void ShowSetup() => Welcome.Show(Application.Current, this);
    public bool Attach((int pid, nint handle) host, bool? overlay, bool details=false)
    {
        var monitor = new Embedded(this, details, null);
        try { monitor.Start(host, overlay); return true; }
        catch (Exception error)
        {
            monitor.Detach();
            System.Diagnostics.Debug.WriteLine(error);
            return false;
        }
    }
}
static class Program
{
    public static readonly FontFamily Font = new("Segoe UI, Microsoft YaHei UI");
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args is ["--demo"] or ["--window"])
            {
                var app = new Application();
                return app.Run(DashboardWindow.Create(args[0]=="--demo"));
            }
            if (args is ["--self-test"])
            {
                _ = new Application();
                Check.Regression();
                return 0;
            }
            if (args is ["--demo-shots", var output])
            {
                _ = new Application();
                var directory = Directory.CreateDirectory(output);
                var sample = Demo.Create();
                Render(sample, directory.FullName);
                Demo.RenderScreenshots(sample, directory.FullName);
                return 0;
            }
            if (args is ["--exit"])
            {
                if (EventWaitHandle.TryOpenExisting(@"Local\CodexPulse.Stop.022", out var running))
                    using (running) running.Set();
                return 0;
            }
            if(args.Length==2 && args[0]=="--composer")return Composer.Inspect(args[1]);
            if(args.Length==2 && args[0]=="--host-test"){
               var parentApp=new Application();
               var parent=new Window{Left=-12000,Top=-12000,Width=1050,Height=760,ShowInTaskbar=false,ShowActivated=false,WindowStyle=WindowStyle.None};
               parent.Show();
               File.WriteAllText(args[1],new WindowInteropHelper(parent).Handle.ToString());
               var limit=new DispatcherTimer{Interval=TimeSpan.FromSeconds(18)};
               limit.Tick+=(_,_)=>parent.Close();limit.Start();parentApp.Run();return 0;
            }
            if(args.Length==2 && args[0]=="--sample")return Live.Probe(args[1]);
            if (args.Length == 2 && args[0] == "--check")
            {
                _ = new Application();
                var directory = Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
                var frame = Check.Run(args[1]);
                Render(frame, directory.FullName);
                return 0;
            }
            string? embedTarget = args is ["--embed-test" or "--overlay-test", var target] ? target : null;
            if (embedTarget == null && args is not ([] or ["--details"] or ["--follow"] or ["--welcome"]))
                return 2;
            string instance = embedTarget == null ? "022" : $"EmbedTest.{Environment.ProcessId}";
            using var mutex = new Mutex(true, $@"Local\CodexPulse.Desktop.{instance}", out bool first);
            using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\CodexPulse.Open.{instance}");
            string setupName = $@"Local\CodexPulse.Setup.{instance}";
            if (!first)
            {
                if (args is ["--welcome"])
                {
                    if (!EventWaitHandle.TryOpenExisting(setupName, out var active))
                    {
                        MessageBox.Show("请先退出旧版 Codex Pulse，再打开启动页。可运行 CodexPulse.exe --exit。", "Codex Pulse");
                        return 2;
                    }
                    using (active) active.Set();
                }
                else if (!args.Contains("--follow")) signal.Set();
                return 0;
            }
            var a = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using var stop=new EventWaitHandle(false,EventResetMode.AutoReset,$@"Local\CodexPulse.Stop.{instance}");
            using var setup=new EventWaitHandle(false,EventResetMode.AutoReset,setupName);
            var signals = new MonitorSignals(signal, stop, setup);
            if(args.Contains("--follow")){
                Embedded.Follow(signals);
                a.Run();return 0;
            }
            if (embedTarget != null)
            {
                var test = new Embedded(signals, false, embedTarget);
                test.Start(overlay:args[0]=="--overlay-test");
                return a.Run();
            }
            var found = Host.Find();
            if (args is ["--welcome"] || found.handle == 0 ||
                (args.Length == 0 && (!Preferences.Load().Saved || Host.IsIconic(found.handle))) ||
                !signals.Attach(found, null, args.Contains("--details")))
                signals.ShowSetup();
            return a.Run();
        }
        catch (Exception e)
        {
            try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "pulse-error.log"), e.ToString()); } catch { }
            return 1;
        }
    }
    static void Render(Frame f, string dir)
    {
        var v = new Panels(new(), () => { }, () => { });
        void Draw(FrameworkElement content, string name, double w, double h)
        {
            var root = new Border { Child = content, Background = B(Bg), Width = w, Height = h };
            TextElementFont(root);
            root.Measure(new Size(w, h)); root.Arrange(new Rect(0, 0, w, h)); root.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)w, (int)h, 96, 96, PixelFormats.Pbgra32); bmp.Render(root);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
            using var file = File.Create(Path.Combine(dir, name + ".png")); enc.Save(file);
        }
        if(f.Current is Snapshot current){
            // 单独生成目标缩放倍率下的状态栏校样；数值仅用于排版回归。
            var snap=current with {Messages=[new Decode(5000,5000,211)],Turns=[new Turn("sample",DateTime.Now,20000,14200,0,120,1)],Window=100, LatestIndex=null,Calls=[new Call(DateTime.Now,"sample","turn","response",new Usage(80,45,2,0,82))]};
            var stages=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            foreach(var (tokens,ms,pct) in new[]{(304,5600,60),(211,14200,82),(134,18000,88),(76,30000,95)}){
                var sample=snap with {Messages=[new Decode(5000,5000,tokens)],Turns=[snap.Turns[0] with {Ttft=ms}],
                    Calls=[snap.Calls[0] with {U=new Usage(pct,0,0,0,pct)}]};
                var line=new StatusStrip{Height=32,HorizontalAlignment=HorizontalAlignment.Center};
                line.Update(["速度","首字","上下文"],sample,null,240);
                stages.Children.Add(line);
            }
            stages.LayoutTransform=new ScaleTransform(1.5,1.5);
            Draw(stages,"color-stages",342,222);
            var row=new StatusStrip();
            row.Update(["速度","首字","上下文"],snap,null,240);
            row.HorizontalAlignment=HorizontalAlignment.Center;
            var paper=new Border{Child=row,Background=B("#FAFAFA"),Width=209.6,Height=40,UseLayoutRounding=true,SnapsToDevicePixels=true};
            VisualTreeHelper.SetRootDpi(paper,new DpiScale(1.25,1.25));
            paper.Measure(new Size(209.6,40));paper.Arrange(new Rect(0,0,209.6,40));paper.UpdateLayout();
            var preview=new RenderTargetBitmap(262,50,120,120,PixelFormats.Pbgra32);preview.Render(paper);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(preview));
            using var output=File.Create(Path.Combine(dir,"strip-proof.png"));png.Save(output);
        }
        foreach (bool d in new[] { false, true })
        {
            Dark = d;
            var welcome = new Welcome(() => { }, () => { }, () => { });
            welcome.SetState(d ? 0 : 2);
            welcome.Measure(new Size(Welcome.PanelWidth, double.PositiveInfinity));
            Draw(welcome, d ? "welcome-dark" : "welcome-light", Welcome.PanelWidth, Math.Ceiling(welcome.DesiredSize.Height));
            // 用带历史记录的会话验证紧凑布局，独立于当前窗口是否刚开启新聊天。
            var example=f.Current?.Breakdown!=null?f.Current:f.All.Where(s=>s.Messages.Length>0 && s.Turns.Length>0).OrderByDescending(s=>s.Last).FirstOrDefault();
            if(example!=null){
                var session=example with{Info=example.Info with{Name="当前会话"},Started=DateTime.Now.AddMinutes(-2),Last=DateTime.Now};
                var sample=new Frame(session.Info.Id,[session],1,"");
                v.Tab=0;
                foreach(double scale in new[]{1d,1.25,1.5,2}){
                    var dashboard=v.Dashboard(sample);
                    var visual=new Border{Child=Motion.Frame(dashboard),Background=B(Bg),UseLayoutRounding=true,SnapsToDevicePixels=true};
                    TextElementFont(visual);
                    VisualTreeHelper.SetRootDpi(visual,new DpiScale(scale,scale));
                    var bounds=new Size(Panels.Width,Panels.Height);
                    visual.Measure(bounds);visual.Arrange(new Rect(bounds));visual.UpdateLayout();
                    var scroll=Panels.Viewer(dashboard);
                    File.AppendAllText(Path.Combine(dir,"layout.txt"),$"{d} {scale} {scroll.ExtentHeight} {scroll.ViewportHeight} {scroll.ScrollableHeight}{Environment.NewLine}");
                    if(v.Summary?.ContextCard is not {} context || v.Summary.QuotaCard is not {} quota ||
                       scroll.ScrollableHeight<=0 ||
                       quota.TranslatePoint(new Point(0,quota.ActualHeight),scroll).Y>scroll.ViewportHeight+1)
                        throw new InvalidOperationException("概览首屏或滚动范围异常 "+scale);
                    // 检查卡片和导航对齐，滚动条只占外边距，并且中间可以拖动。
                    var bar=(System.Windows.Controls.Primitives.ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar",scroll);
                    var track=(System.Windows.Controls.Primitives.Track)bar.Template.FindName("PART_Track",bar);
                    var thumb=track.Thumb;
                    var point=thumb.TranslatePoint(new Point(thumb.ActualWidth/2,thumb.ActualHeight/2),visual);
                    var edge=context.TranslatePoint(new Point(context.ActualWidth,0),dashboard).X;
                    var left=bar.TranslatePoint(new Point(),dashboard).X;
                    var target=VisualTreeHelper.HitTest(visual,point)?.VisualHit;
                    if(Math.Abs(edge-dashboard.ActualWidth)>1 || left<edge-.5)
                        throw new InvalidOperationException($"滚动条占位异常 {scale}，卡片 {edge}，面板 {dashboard.ActualWidth}，滚动条 {left}");
                    if(target==null || !thumb.IsAncestorOf(target))
                        throw new InvalidOperationException($"滚动条命中异常 {scale}，位置 {point}，目标 {target}");
                    if(scale==1.25){
                        var bitmap=new RenderTargetBitmap((int)(Panels.Width*scale),(int)(Panels.Height*scale),120,120,PixelFormats.Pbgra32);
                        bitmap.Render(visual);
                        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var image=File.Create(Path.Combine(dir,d?"compact-dark.png":"compact-light.png"));encoder.Save(image);
                    }
                }
                foreach(string variant in new[]{"速度","首字","上下文","速度样例","首字样例"}){
                    string key=variant.Replace("样例","");
                    var tipView=new MetricTip(key);
                    // 固定样例只用于 --check 观察相同字形、基线和折线转角。
                    var proof=session;
                    if(variant!=key){
                        int[] rates=[410,410,580,580,740,420,680,720,720,480,740,580,720,630,660,410,608];
                        int[] waits=[5600,7000,6100,8200,17000,15700,10600,9200,6700,11500,8300,12000,7000,12600,6200,5600,9200,5600];
                        proof=session with{Messages=rates.Select(n=>new Decode(10000,10000,n)).ToArray(),
                            Turns=waits.Select(n=>new Turn("sample",DateTime.Now,20000,n,0,120,1)).ToArray()};
                    }
                    tipView.Refresh(proof,null);
                    var root=new Border{Child=tipView,Background=B(Bg),UseLayoutRounding=true};
                    VisualTreeHelper.SetRootDpi(root,new DpiScale(1.25,1.25));
                    root.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                    var area=root.DesiredSize;root.Arrange(new Rect(area));root.UpdateLayout();
                    var shotTip=new RenderTargetBitmap((int)Math.Ceiling(area.Width*1.25),(int)Math.Ceiling(area.Height*1.25),120,120,PixelFormats.Pbgra32);
                    shotTip.Render(root);
                    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(shotTip));
                    string id=key=="速度"?"speed":key=="首字"?"ttft":"context";
                    if(variant!=key)id+="-sample";
                    using var image=File.Create(Path.Combine(dir,(d?"dark":"light")+"-tip-"+id+".png"));encoder.Save(image);
                }
                v.Tab=1;Draw(Motion.Frame(v.Dashboard(sample)),"sample-calls",Panels.Width,Panels.Height);
            }
            for (int i = 0; i < 5; i++) { v.Tab = i; Draw(Motion.Frame(v.Dashboard(f)), (d ? "dark" : "light") + i, Panels.Width,Panels.Height); }
            v.Tab = 1; v.Anomalies = true; v.Page = 1; Draw(Motion.Frame(v.Dashboard(f)), "filter", Panels.Width,Panels.Height); v.Anomalies = false; v.Page = 0;
            int previousDays = v.Days;
            v.Tab = 2; v.Days = 30; Draw(Motion.Frame(v.Dashboard(f)), "month", 740, 1190); v.Days = previousDays;
            v.Tab = 0; Draw(v.Dashboard(new Frame("", [], 0, "")), "idle", 680, 520);
            var pill = v.Capsule(f.Current); pill.HorizontalAlignment = HorizontalAlignment.Right;
            var tip=v.Preview(f.Current);tip.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            Draw(tip,(d?"dark":"light")+"-hover",440,Math.Ceiling(tip.DesiredSize.Height));
            var checkTip=v.Preview(f.Current);
            var outer=new Border{Child=checkTip,Background=B(Bg),UseLayoutRounding=true,SnapsToDevicePixels=true};
            VisualTreeHelper.SetRootDpi(outer,new DpiScale(1.25,1.25));outer.Measure(new Size(440,double.PositiveInfinity));
            var size=new Size(440,Math.Ceiling(outer.DesiredSize.Height));outer.Arrange(new Rect(size));outer.UpdateLayout();
            var shot=new RenderTargetBitmap(550,(int)Math.Ceiling(size.Height*1.25),120,120,PixelFormats.Pbgra32);shot.Render(outer);
            var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(shot));
            using var output=File.Create(Path.Combine(dir,(d?"dark":"light")+"-125.png"));enc.Save(output);
        }
    }
    static void TextElementFont(FrameworkElement e) => System.Windows.Documents.TextElement.SetFontFamily(e, Font);
}
