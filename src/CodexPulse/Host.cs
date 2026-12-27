using System.Diagnostics;
namespace CodexPulse;
static class Host
{
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] public static extern bool GetWindowRect(nint h, out Rect r);
    [DllImport("user32")] public static extern nint GetForegroundWindow();
    [DllImport("user32")] public static extern uint GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32")] public static extern uint GetDpiForWindow(nint h);
    [DllImport("user32")] public static extern bool IsIconic(nint h);
    [DllImport("user32")] public static extern bool IsZoomed(nint h);
    [DllImport("user32")] public static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] public static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int height, int flags);
    [DllImport("user32")] public static extern nint GetAncestor(nint h, int flag);
    public static (int pid, nint handle) Find()
    {
        foreach (var name in new[] { "ChatGPT", "Codex" })
        {
            var processes = Process.GetProcessesByName(name);
            try
            {
                foreach (var p in processes) try
                    {
                        if (p.MainWindowHandle == 0 || !IsDesktopWindow(p.MainWindowHandle)) continue;
                        string path = p.MainModule?.FileName ?? "";
                        if (name=="Codex" || path.Split(Path.DirectorySeparatorChar).Any(part =>
                            part.StartsWith("OpenAI.Codex_",StringComparison.OrdinalIgnoreCase) ||
                            part.Equals("Codex",StringComparison.OrdinalIgnoreCase)))
                            return (p.Id, p.MainWindowHandle);
                    }
                    catch (Exception) { }
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }
        return (0, 0);
    }
    [DllImport("user32", CharSet=CharSet.Unicode)]
    static extern int GetClassName(nint window, System.Text.StringBuilder value, int length);
    static bool IsDesktopWindow(nint window)
    {
        var name = new System.Text.StringBuilder(128);
        return GetClassName(window,name,name.Capacity)>0 && name.ToString().StartsWith("Chrome_WidgetWin_",StringComparison.Ordinal);
    }
}
class Preferences
{
    public string Theme { get; set; } = "自动";
    internal static readonly string[] DefaultSlots = ["速度", "首字", "上下文"];
    public List<string> Slots { get; set; } = [..DefaultSlots];
    public PanelLayout Layout { get; set; } = new();
    public LayoutPreset[] Presets { get; set; } = [];
    internal const int MaxPresets = 8;
    public bool Preview { get; set; } = true;
    public bool Overlay { get; set; }
    public int ComposerOffset { get; set; }
    public bool LiveText { get; set; } = true;
    public int LastTab { get; set; }

    // 演示与自动测试只使用内存偏好，只有实际监控器会绑定文件。
    static readonly string FileName = Path.Combine(AppContext.BaseDirectory, "preferences.json");
    string? destination;
    internal bool Saved { get; private set; }
    internal static Preferences Parse(string json)
    {
        var p = JsonSerializer.Deserialize<Preferences>(json) ?? new();
        if (p.Theme is not ("浅色" or "深色" or "自动")) p.Theme = "自动";
        static string[] CleanSlots(IEnumerable<string>? slots) {
            var valid=(slots??[]).Where(Panels.Metrics.Contains).Distinct().Take(6).ToArray();
            return valid.Length==0?DefaultSlots:valid;
        }
        p.Slots = [..CleanSlots(p.Slots)];
        p.Layout = PanelLayout.Normalize(p.Layout);
        p.Presets = (p.Presets??[]).Where(x=>x?.Layout!=null).Take(MaxPresets)
            .Select(x=>new LayoutPreset(PanelLayout.Normalize(x.Layout),CleanSlots(x.Slots))).ToArray();
        if (p.LastTab < 0 || p.LastTab >= Panels.Tabs.Length) p.LastTab = 0;
        p.ComposerOffset = Math.Clamp(p.ComposerOffset, 0, 16384);
        return p;
    }
    public static Preferences Load()
    {
        try
        {
            var p = Parse(File.ReadAllText(FileName));
            p.destination = FileName;
            p.Saved = true;
            return p;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new() { destination = FileName };
        }
    }
    // 只在界面线程拍快照；串行写入，避免快速切页时较早的选择覆盖最新选择。
    Task<bool> pendingWrite = Task.FromResult(true);
    public Task<bool> SaveAsync()
    {
        if (destination == null) return Task.FromResult(true);
        var snapshot = (Preferences)MemberwiseClone();
        snapshot.Slots = [.. Slots];
        pendingWrite = pendingWrite.ContinueWith(_ => Write(snapshot, destination), TaskScheduler.Default);
        return pendingWrite;
    }

    public void Flush() => pendingWrite.GetAwaiter().GetResult();

    static bool Write(Preferences snapshot, string destination)
    {
        string pending = $"{destination}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(pending, JsonSerializer.Serialize(snapshot));
            File.Move(pending, destination, overwrite: true);
            return true;
        }
        catch (Exception)
        {
            try { File.Delete(pending); } catch (Exception) { }
            return false;
        }
    }
}
