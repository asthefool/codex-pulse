using System.Windows.Threading;
using static CodexPulse.UI;
namespace CodexPulse;

// 独立窗口与演示重用面板，但不挂载到其他进程，也不写入监控器的偏好。
static class DashboardWindow
{
    internal static Window Create(bool demo)
    {
        var source = demo ? null : new Engine();
        var data = source?.View ?? Demo.Create();
        var prefs = new Preferences();
        Dark = IsDark(prefs.Theme);
        var workArea = SystemParameters.WorkArea;
        var window = new Window {
            Title = demo ? "Codex Pulse   ·   演示模式，使用模拟数据" : "Codex Pulse   ·   本地记录",
            Width = Math.Min(workArea.Width, Panels.Width + 16),
            Height = Math.Min(workArea.Height, Panels.Height + 42),
            MinWidth = Math.Min(workArea.Width, 620), MinHeight = Math.Min(workArea.Height, 488),
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            UseLayoutRounding = true, FontFamily = Program.Font
        };
        var scale = new Viewbox { StretchDirection = StretchDirection.DownOnly };
        // DownOnly 的 Viewbox 返回的是子元素的测量值。用外层客户区来决定新尺寸，避免卡在最小规格。
        var viewport = new Grid { Children = { scale } };
        window.Content = viewport;
        Panels? ui = null;
        DockPanel? dock = null;
        Border? frame = null;
        int last = -1;
        void Resize()
        {
            if (frame == null) return;
            // 独立窗口拉大后允许多看几行，表格保持原字号。宽屏限制行长以免相邻列过于分散。
            var size = Panels.DashboardSize(viewport.ActualWidth, viewport.ActualHeight);
            frame.Width = Math.Clamp(viewport.ActualWidth, size.Width, 960) - 28;
            frame.Height = Math.Max(viewport.ActualHeight, size.Height) - 28;
        }
        void Refresh()
        {
            if (source != null)
            {
                source.Select(ui!.Pin,ui.Tab);
                data = source.View;
            }
            Dark = IsDark(prefs.Theme);
            window.Background = B(Bg);
            dock = (DockPanel)ui!.Dashboard(data, last != -1 && last != ui.Tab, dock);
            if (frame == null) scale.Child = frame = Motion.Frame(dock);
            frame.Background = B(Motion.Paper);
            frame.BorderBrush = B(Line);
            last = ui.Tab;
            Resize();
        }
        ui = new(prefs, Refresh, window.Close) {
            Collapse = window.Close, Days = 7, Tab = demo ? 0 : 3,
            Standalone = true, LocalOnly = !demo, Interactive = true
        };
        if (source != null)
        {
            var cancel = new CancellationTokenSource();
            var pulse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            window.Loaded += (_, _) => {
                _ = Task.Run(() => source.Watch(() => 0, cancel.Token));
                pulse.Start();
            };
            pulse.Tick += (_, _) => {
                if (window.WindowState == WindowState.Minimized || Mouse.LeftButton == MouseButtonState.Pressed ||
                    Panels.Viewer(dock!) is WheelScroll { Moving: true }) return;
                // 切回用量统计时，过渡动画先显示上次的图表。数据即使已停止变化，也要补上这一帧。
                var latest = source.View;
                if (!ui.ReportExpired && ReferenceEquals(data, latest) && !Panels.Pages(dock!).NeedsRefresh(latest, ui.Selected(latest)))
                    return;
                if (ui.Pin != null && latest.Issue == "" && ui.Selected(latest) == null)
                {
                    ui.Pin = null;
                    ui.Tab = 3;
                }
                double position = Panels.Viewer(dock!).VerticalOffset;
                Refresh();
                if (position > 0 && ui.Tab == 2) Panels.Viewer(dock!).ScrollToVerticalOffset(position);
            };
            window.Closed += (_, _) => { pulse.Stop(); cancel.Cancel(); };
        }
        viewport.SizeChanged += (_, _) => Resize();
        window.CommandBindings.Add(new CommandBinding(ApplicationCommands.Find,(_,e)=>{
            e.Handled=true;
            if(ui.Tab!=3)ui.Navigate(3);
            if(Panels.Pages(dock!).Body(3) is SessionList sessions)sessions.FocusSearch();
        }));
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape && !e.Handled) window.Close(); };
        Refresh();
        return window;
    }
}
