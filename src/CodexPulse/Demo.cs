using static CodexPulse.UI;
using System.Windows.Automation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CodexPulse;

// 与真实采集器完全分离。演示、嵌入测试和公开截图共用同一组人工样本。
static class Demo
{
    internal static Frame Create()
    {
        var now = DateTime.Now;
        var timings = new Dictionary<string, RequestSample>();
        string[] titles = ["优化搜索结果的键盘导航", "检查焦点顺序", "验证窄屏布局",
            "简化文档站的目录结构", "补齐搜索测试", "整理无障碍检查清单", "调整文章页的行距",
            "优化索引加载速度", "校对入门指南", "设计图标网格", "更新组件示例"];
        int[] counts = [53, 12, 8, 21, 37, 16, 28, 10, 19, 9, 14];
        int[] waits = [2160, 1284, 3471, 836, 1965, 2703, 9023, 1532, 2890, 1032, 1678];
        double[] rates = [72.0, 79.2, 64.7, 59.4, 68.2, 56.3, 62.5, 70.1, 54.2, 65.7, 61.3, 48.1, 57.6, 63.9];
        int[] curve = [37, 39, 51, 46, 61, 62, 55, 64, 68, 73, 50, 39, 42, 54, 68, 71,
            62, 65, 58, 39, 45, 48, 72, 82, 74, 68, 78, 81, 69, 64, 67, 72];

        Quota Limit(long minutes, int left, TimeSpan until) =>
            new(left, new DateTimeOffset(now.Add(until)).ToUnixTimeSeconds(), minutes, now, now.AddHours(-1), left + 6);

        Snapshot Session(int n)
        {
            string id = $"demo-{n}";
            bool child = n is 1 or 2;
            DateTime end = n < 3 ? now.AddSeconds(-n * 37) : now.AddDays(2 - n);
            var calls = new List<Call>();
            var turns = new List<Turn>();
            var messages = new List<Decode>();
            for (int i = 0; i < counts[n]; i++)
            {
                int j = counts[n] - 1 - i;
                int k = j + n * 5;
                string model = n == 2 || k % 15 is 4 or 5 or 9 ? "gpt-6.2-sol" : "gpt-6.3-astra";
                string effort = n == 1 ? "high" : model == "gpt-6.2-sol" ? "medium" :
                    k % 11 is 3 or 6 or 8 ? "xhigh" : "high";
                string response = $"{id}-step-{i}";
                string turn = $"turn-{i / 4}";
                long input = 20560 + i * 2617 + n * 117;
                long cached = (k % 13) switch {
                    2 => 0, 7 => input * 47 / 100, _ => input - 317 - (k * 233 % 4780)
                };
                int thought = (k * 137 + 126) % 530;
                int body = k == 0 ? 648 : (k * 213 + 48) % 715 + 20;
                long output = body + thought;
                int wait = waits[k % waits.Length];
                long elapsed = wait + (long)Math.Round(body * 1000d / rates[k % rates.Length]);
                var at = end.AddSeconds(-24 * j);
                var usage = new Usage(input, cached, output, thought, input + output);
                var call = new Call(at, model, turn, response, usage) { Effort = effort };
                calls.Add(call);
                timings[response] = new(id, id, model, input, output, elapsed, wait);
                int speed = curve[^(k % curve.Length + 1)];
                messages.Add(new(new DateTimeOffset(at).ToUnixTimeMilliseconds(), 3000, speed * 3));
                if (i % 4 != 3 && j != 0) continue;
                var group = calls.TakeLast(i % 4 + 1).ToArray();
                long tools = 2150 * (group.Length - 1);
                turns.Add(new(turn, at, group.Sum(c => timings[c.Response].Duration) + tools,
                    timings[group[0].Response].First!.Value, tools, group.Sum(c => c.U.Output), group.Length));
            }
            var total = new Usage(calls.Sum(c => c.U.Input), calls.Sum(c => c.U.Cached),
                calls.Sum(c => c.U.Output), calls.Sum(c => c.U.Thought), calls.Sum(c => c.U.Total));
            return new(new(id, "", titles[n], n < 5 ? "docs" : "reader", child ? "demo-0" : "", "completed"),
                [.. calls], [.. turns], [], total, 258400, Limit(300, 76, TimeSpan.FromMinutes(142)),
                Limit(10080, 58, TimeSpan.FromHours(75)), null, 0, end, 0, [.. messages]) {
                Breakdown = new(calls[^1].Response, [64600, 27800, 15600, 12500, 9200, 8240, 3700, 0])
            };
        }
        return new("demo-0", Enumerable.Range(0, titles.Length).Select(Session).ToArray(), titles.Length, "") {
            Timings = timings
        };
    }

    static IEnumerable<DependencyObject> Elements(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var item in Elements(child)) yield return item;
        }
    }

    static void Click(FrameworkElement dashboard, string label)
    {
        var button = Elements(dashboard).OfType<Border>().First(b =>
            AutomationProperties.GetName(b)==label && b.ActualWidth>0 && b.IsHitTestVisible);
        button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) {
            RoutedEvent=UIElement.MouseLeftButtonUpEvent
        });
    }

    // Measure/Arrange 不会触发 Loaded。用同一个离屏透明窗口检查真正挂载后的文字和页面缓存。
    internal static void LoadedPages(Frame sample, Action<string,Border,Border> inspect)
    {
        var window = new Window {
            Left=-16000, Top=-16000, Width=Panels.Width, Height=Panels.Height,
            WindowStyle=WindowStyle.None, AllowsTransparency=true, ShowInTaskbar=false, ShowActivated=false
        };
        var app = Application.Current;
        var shutdown = app.ShutdownMode;
        bool previous = Dark;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            Dark=false;
            window.Show();
            string[] names = ["overview","steps","usage","sessions","settings"];
            for (int tab=0; tab<names.Length; tab++)
            {
                var ui = new Panels(new(), () => { }, () => { }) { Tab=tab };
                var dashboard = ui.Dashboard(sample);
                var paper = new Border { Child=Motion.Frame(dashboard), Background=B(Bg), UseLayoutRounding=true, SnapsToDevicePixels=true };
                System.Windows.Documents.TextElement.SetFontFamily(paper, Program.Font);
                window.Content=paper;
                void Inspect(string name)
                {
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    var page=Panels.Pages(dashboard).Current;
                    if (!page.IsLoaded || !page.IsVisible || page.ActualWidth<=0 || page.ActualHeight<=0)
                        throw new InvalidOperationException($"离屏面板未加载 · {name}");
                    inspect(name,paper,page);
                }
                Inspect(names[tab]);
                if (tab!=1) continue;
                Click(dashboard,"按轮查看");
                if (Motion.On)
                {
                    // 让分段控件的滑块完成位移，保持调度器处理渲染事件。
                    var frame = new DispatcherFrame();
                    var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.ApplicationIdle,
                        (_,_) => frame.Continue=false, window.Dispatcher);
                    Dispatcher.PushFrame(frame);
                    timer.Stop();
                }
                Inspect("rounds");
            }
        }
        finally
        {
            window.Close();
            app.ShutdownMode=shutdown;
            Dark=previous;
        }
    }

    // 公开截图一律从离线演示生成，沿用真实交互控件和 DPI 布局。
    internal static void RenderScreenshots(Frame sample, string dir)
    {
        void Save(string name, Border paper)
        {
            var dpi=VisualTreeHelper.GetDpi(paper);
            var image = new RenderTargetBitmap((int)Math.Round(paper.ActualWidth*dpi.DpiScaleX),
                (int)Math.Round(paper.ActualHeight*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
            image.Render(paper);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var output = File.Create(Path.Combine(dir,name+".png"));
            encoder.Save(output);
        }
        LoadedPages(sample,(name,paper,_)=>Save("loaded-"+name,paper));
        void Draw(string name, bool dark, int tab, Frame data, params string[] clicks)
        {
            Dark = dark;
            var ui = new Panels(new(), () => { }, () => { }) { Tab = tab, Days = 7 };
            var dashboard = ui.Dashboard(data);
            var content = Motion.Frame(dashboard);
            var paper = new Border { Child=content, Background=B(Bg), UseLayoutRounding=true, SnapsToDevicePixels=true };
            System.Windows.Documents.TextElement.SetFontFamily(paper, Program.Font);
            const double scale=1.25;
            VisualTreeHelper.SetRootDpi(paper,new DpiScale(scale,scale));
            var size = new Size(Panels.Width, Panels.Height);
            void Layout()
            {
                paper.Measure(size);
                paper.Arrange(new Rect(size));
                paper.UpdateLayout();
            }
            Layout();
            foreach (string label in clicks)
            {
                Click(dashboard,label);
                Layout();
            }
            Save(name,paper);
        }
        Draw("overview",false,0,sample);
        Draw("calls",false,1,sample,"主 第 52 步");
        Draw("steps-dark",true,1,sample,"按轮查看","主 第 13 轮","主 第 51 步");
        Draw("summary",false,1,sample,"总汇总");
        Draw("usage-demo",true,2,sample);
        Draw("without-timing",false,1,sample with { Timings=null });
        Draw("settings",false,4,sample);
        Draw("structure",false,4,sample,"结构");
        Draw("structure-dark",true,4,sample,"结构","编辑调用明细");
        Draw("structure-usage",false,4,sample,"结构","编辑用量统计");
        Draw("structure-metrics",true,4,sample,"结构","添加会话用量","6 栏");
        Draw("structure-strip",false,4,sample,"结构","编辑状态栏");
        Draw("presets",false,4,sample,"布局预设");
        Draw("sessions",true,3,sample);
    }
}
