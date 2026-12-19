using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Threading;
using static CodexPulse.UI;
using Shape = System.Windows.Shapes.Path;

namespace CodexPulse;

sealed class Welcome : StackPanel
{
    readonly TextBlock state = T("", 13, Ink, true);
    readonly TextBlock hint = T("", 12, Muted);
    readonly Border light = new() { Width = 7, Height = 7, CornerRadius = new(4) };
    readonly Button connect;
    internal const double PanelWidth = 474;
    internal static string Version => typeof(Welcome).Assembly.GetName().Version!.ToString(3);

    internal bool Overlay { get; private set; }
    readonly PanelSettings.Switch compatibility;
    internal Welcome(Action start, Action demo, Action local, bool overlay=false)
    {
        Background = B(Surface);
        Width = PanelWidth;
        var body = Stack();
        body.Margin = new(26, 22, 26, 23);
        Children.Add(body);
        var name = T("Codex Pulse", 23, Ink);
        name.FontWeight = FontWeights.SemiBold;
        body.Children.Add(Pair(Row(Mark(), Gap(11), name), T("v" + Version, 13, Muted)));
        body.Children.Add(Gap(16));
        body.Children.Add(T("在输入框旁查看输出速度、首字延迟和上下文占用。", 14));
        body.Children.Add(Gap(14));
        body.Children.Add(Example());
        body.Children.Add(Gap(16));
        body.Children.Add(Row(light, Gap(8), state));
        body.Children.Add(Gap(5));
        hint.Margin = new(15, 0, 0, 0);
        body.Children.Add(hint);
        body.Children.Add(Gap(18));
        body.Children.Add(new Border { Background = B(Line), Height = 1 });
        body.Children.Add(Gap(14));
        Overlay = overlay;
        compatibility = new PanelSettings.Switch("兼容显示", ToggleOverlay);
        compatibility.Set(Overlay);
        compatibility.Control.VerticalAlignment = VerticalAlignment.Center;
        body.Children.Add(Pair(Stack(H("兼容显示"), Gap(4),
            T("如果状态栏不可见，开启后将用浮层显示。", 12, Muted)), compatibility.Control));
        body.Children.Add(Gap(14));
        body.Children.Add(new Border { Background = B(Line), Height = 1 });
        body.Children.Add(Gap(12));
        var info = T("只读本机 Codex 会话、日志和可选的 codex-lb 计时。\n实时估速会在本地读取可见回复，可在设置中关闭。", 12, Muted);
        info.TextWrapping = TextWrapping.Wrap;
        info.LineHeight = 20;
        body.Children.Add(info);
        body.Children.Add(Gap(18));
        connect = ActionButton("连接 Codex", start, true);
        connect.IsDefault = true;
        var preview = ActionButton("体验演示", demo, false);
        preview.ToolTip = "使用模拟数据，不读取会话，也不保存设置。";
        var history = ActionButton("本地记录", local, false);
        history.ToolTip = "独立窗口查看这台电脑上的会话，无需启动 Codex。";
        body.Children.Add(Cells((-1, preview), (8, Gap(1)), (-1, history), (8, Gap(1)), (-1.3, connect)));
        SetState(0);
    }

    void ToggleOverlay()
    {
        Overlay = !Overlay;
        compatibility.Set(Overlay);
    }

    static Border Mark()
    {
        var line = new Shape {
            Data = Geometry.Parse("M1 12 H6 L9 4 L14 20 L17 10 H23"),
            Width = 24, Height = 24, Stroke = Brushes.White, StrokeThickness = 2.3,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var mark = Box(line, "#216BC8", 0, 9);
        mark.Width = mark.Height = 36;
        return mark;
    }

    static Border Example()
    {
        var preview = new StatusStrip();
        preview.Update(["速度", "首字", "上下文"], Demo.Create().Current, null, 246);
        var reads = Box(preview, SelectedFill, 0, 9);
        reads.Padding = new(9, 1, 9, 1);
        var arrow = new Shape {
            Width = 16, Height = 16, Stroke = B(Surface), StrokeThickness = 1.6,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Data = Geometry.Parse("M8 14 V2 M3 7 L8 2 L13 7")
        };
        var send = Box(arrow, Ink, 6, 15);
        var controls = Pair(Row(T("+", 21, Muted), Gap(15), T("自动", 12, Muted)),
            Row(reads, Gap(12), send));
        var panel = Stack(Pair(T("向 Codex 发送消息", 13, Muted), T("示意", 11, Muted)), Gap(16), controls);
        var bubble = Box(panel, Bg, 14, 16, true);
        AutomationProperties.SetName(bubble, "状态栏示意，位于输入框右下角的发送按钮左侧");
        return bubble;
    }

    static Button ActionButton(string label, Action click, bool primary)
    {
        var fill = primary ? Accent : Hover;
        var foreground = primary ? (Dark ? "#10233D" : "#FFFFFF") : Ink;
        var button = new Button {
            Content = label, Height = 38, Cursor = Cursors.Hand, Foreground = B(foreground),
            Background = B(fill), FontFamily = Program.Font, FontSize = 14,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
            Template = (ControlTemplate)Application.LoadComponent(
                new Uri("/CodexPulse;component/ActionButton.xaml", UriKind.Relative))
        };
        button.Click += (_, _) => click();
        return button;
    }

    internal void SetState(int status)
    {
        (state.Text, hint.Text) = status switch {
            1 => ("Codex 已最小化", "请还原窗口，并打开一个本地聊天。"),
            2 => ("已找到 Codex 桌面端", "连接后在本地聊天里点击状态栏，右键可退出。"),
            3 => ("暂时无法连接", "请确认 Codex 与监控器都以普通用户身份运行后重试。"),
            4 => ("正在定位输入框", "请保持本地聊天窗口打开。"),
            5 => ("未找到可用的输入框", "请打开本地聊天并加宽窗口，或选择「本地记录」。"),
            _ => ("正在等待 Codex 桌面端", "打开本地聊天后即可连接，也可以直接查看本地记录。")
        };
        light.Background = B(status == 2 ? Teal : Amber);
        connect.IsEnabled = status is 2 or 3 or 5;
        connect.Content = status is 3 or 5 ? "重新连接" : "连接 Codex";
    }

    public static void Show(Application app, MonitorSignals signals)
    {
        var prefs = Preferences.Load();
        Dark = IsDark(prefs.Theme);
        var window = new Window {
            Title = "Codex Pulse", WindowStartupLocation = WindowStartupLocation.CenterScreen,
            SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.CanMinimize,
            UseLayoutRounding = true, FontFamily = Program.Font, Background = B(Surface)
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(950) };
        int status = -1;
        bool connected = false, locating = false;
        Window? preview = null;
        nint lastHost = 0;
        Welcome? panel = null;
        static void Reveal(Window target)
        {
            if (target.WindowState == WindowState.Minimized) target.WindowState = WindowState.Normal;
            // 信号由另一进程发来，Windows 可能拒绝切换前台。只提升普通窗口层级，不设全局置顶。
            if (!target.Activate())
                Host.SetWindowPos(new WindowInteropHelper(target).Handle, 0, 0, 0, 0, 0, 0x13);
        }
        async void Refresh(bool launch)
        {
            if (!window.IsVisible) return;
            if (signals.Stop.WaitOne(0)) { window.Close(); return; }
            if (signals.Setup.WaitOne(0) || signals.Open.WaitOne(0))
            {
                Reveal(preview ?? window);
            }
            if (preview != null || locating) return;
            var host = Host.Find();
            int current = host.handle == 0 ? 0 : Host.IsIconic(host.handle) ? 1 : 2;
            if (current == 2 && !launch && status is 3 or 5 && lastHost == host.handle) return;
            lastHost = host.handle;
            if (launch && current == 2)
            {
                locating = true;
                panel!.SetState(status = 4);
                bool ready = await Composer.Ready(host.handle);
                locating = false;
                if (!window.IsVisible || preview != null) return;
                if (Host.Find() != host || Host.IsIconic(host.handle)) { Refresh(false); return; }
                if (ready && signals.Attach(host, panel.Overlay)) { connected = true; window.Close(); return; }
                current = ready ? 3 : 5;
            }
            if (status != current) panel!.SetState(status = current);
        }
        void Preview(bool sample)
        {
            bool original = Dark;
            preview = DashboardWindow.Create(sample);
            preview.Owner = window;
            preview.ShowDialog();
            preview = null;
            Dark = original;
            Refresh(false);
        }
        panel = new(() => Refresh(true), () => Preview(true), () => Preview(false), prefs.Overlay);
        window.Content = panel;
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
        window.Closed += (_, _) => { timer.Stop(); if (!connected) app.Shutdown(); };
        timer.Tick += (_, _) => Refresh(false);
        window.Show();
        Reveal(window);
        Refresh(false);
        if (window.IsVisible) timer.Start();
    }
}
