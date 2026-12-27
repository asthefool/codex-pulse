using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Text;
namespace CodexPulse;

static partial class Catalog
{
    internal static string DataHome(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        if (!Path.IsPathFullyQualified(configured) || Path.GetPathRoot(configured) is not {Length:3} ||
            configured[1]!=':' || configured.Contains('\0'))
            throw new CatalogIssue("请将 CODEX_HOME 指向本地绝对路径");
        return Path.GetFullPath(configured);
    }

    internal static string IndexPath(string home)
    {
        if (Directory.Exists(home))
        {
            var path = Directory.EnumerateFiles(home, "state_*.sqlite")
                .Select(file => (file, version: int.TryParse(Path.GetFileNameWithoutExtension(file).AsSpan(6),
                    System.Globalization.NumberStyles.None, null, out int n) ? n : -1))
                .Where(x => x.version > 0).OrderByDescending(x => x.version).FirstOrDefault();
            if (path.file != null) return path.file;
        }
        throw new CatalogIssue("尚未找到会话索引，请在 Codex 中打开本地聊天");
    }

    internal static string? SessionFile(string home, string file)
    {
        if (file.StartsWith(@"\\?\",StringComparison.Ordinal)) file = file[4..];
        if (!Path.IsPathFullyQualified(file) || !file.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase)
            || file.IndexOf(':',2) >= 0 || file.Contains('\0')) return null;
        try { file = Path.GetFullPath(file); }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { return null; }
        foreach (string folder in new[]{"sessions","archived_sessions"})
            if (file.StartsWith(Path.Combine(home,folder)+"\\",StringComparison.OrdinalIgnoreCase)) return file;
        return null;
    }
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] query, int size, out IntPtr stmt, IntPtr tail);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport("winsqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
    // 老版本不一定记录重命名、工作目录及子代理关系。仅拼接代码内列名。
    static string Query(IntPtr db)
    {
        HashSet<string> Columns(string table)
        {
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sql = Encoding.UTF8.GetBytes($"PRAGMA table_info({table})\0");
            if (sqlite3_prepare_v2(db,sql,-1,out var stmt,0)!=0)
                throw new CatalogIssue("无法读取会话索引，稍后会自动重试");
            try
            {
                int rc;
                while ((rc=sqlite3_step(stmt))==100)
                    columns.Add(Marshal.PtrToStringUTF8(sqlite3_column_text(stmt,1))??"");
                if (rc!=101) throw new CatalogIssue("索引读取中断，稍后会自动重试");
            }
            finally { sqlite3_finalize(stmt); }
            return columns;
        }
        var fields = Columns("threads");
        if (!fields.Contains("id") || !fields.Contains("rollout_path"))
            throw new CatalogIssue("当前 Codex 会话索引格式暂不支持");
        var edges = Columns("thread_spawn_edges");
        bool join = edges.Contains("parent_thread_id") && edges.Contains("child_thread_id");
        string title = fields.Contains("title") ? "nullif(t.title,'')" : "NULL";
        string name = fields.Contains("name") ? "nullif(t.name,'')" : "NULL";
        string project = fields.Contains("cwd") ? "t.cwd" : "NULL";
        string parent = join ? "e.parent_thread_id" : "NULL";
        string status = join && edges.Contains("status") ? "e.status" : "NULL";
        return $"SELECT t.id,t.rollout_path,substr(coalesce({name},{title},'未命名会话'),1,60),{project},{parent},{status} FROM threads t"+
            (join ? " LEFT JOIN thread_spawn_edges e ON t.id=e.child_thread_id" : "")+
            (fields.Contains("updated_at") ? " ORDER BY t.updated_at DESC" : "");
    }

    public static List<Meta> Read(string? directory=null)
    {
        string home = directory ?? DataHome(Environment.GetEnvironmentVariable("CODEX_HOME"));
        var list = new List<Meta>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var path = IndexPath(home);
        var rc = sqlite3_open_v2(Encoding.UTF8.GetBytes(path + "\0"), out var db, 1, 0);
        try
        {
            if (rc != 0) throw new CatalogIssue("会话索引无法打开，请检查本地目录的读取权限");
            if (sqlite3_prepare_v2(db, Encoding.UTF8.GetBytes(Query(db) + "\0"), -1, out var s, 0) != 0)
                throw new CatalogIssue("会话索引暂不可用，稍后会自动重试");
            try
            {
                string Get(int i) => Marshal.PtrToStringUTF8(sqlite3_column_text(s, i)) ?? "";
                while ((rc = sqlite3_step(s)) == 100)
                {
                    string? file = SessionFile(home,Get(1));
                    string id = Get(0);
                    if (file == null || id.Length == 0 || !seen.Add(id)) continue;
                    list.Add(new(id, file, Get(2).Replace('\n',' ').Replace('\r',' '), Path.GetFileName(Get(3)), Get(4), Get(5)));
                }
                if (rc != 101) throw new CatalogIssue("索引读取中断，稍后会自动重试");
            }
            finally { sqlite3_finalize(s); }
            return list;
        }
        finally { if (db != 0) sqlite3_close(db); }
    }
}
sealed class CatalogIssue(string message) : IOException(message);

class Route
{
    // 从计划任务启动时，Windows 不会把普通日志目录映射到应用包缓存。
    internal static string[] LogFiles(string local,int process)
    {
        var packaged=Path.Combine(local,"Packages","OpenAI.Codex_2p2nqsd0c76g0","LocalCache","Local");
        var files=new List<FileInfo>();
        foreach(var baseDir in new[]{packaged,local})
        {
            var dir=new DirectoryInfo(Path.Combine(baseDir,"Codex","Logs"));
            try
            {
                if(dir.Exists)files.AddRange(dir.EnumerateFiles($"codex-desktop-*-{process}-t0-*.log",SearchOption.AllDirectories));
            }
            catch(IOException){ }
            catch(UnauthorizedAccessException){ }
        }
        return files.OrderByDescending(f=>f.LastWriteTimeUtc)
            .DistinctBy(f=>f.Name,StringComparer.OrdinalIgnoreCase)
            .Take(6).Reverse().Select(f=>f.FullName).ToArray();
    }
    readonly Dictionary<string, long> offsets = [];
    readonly Dictionary<string, (string stamp, string id)> windows = [];
    string focus = "", focusStamp = "";
    int pid;
    DateTime scan;
    string[] paths = [];
    static readonly Regex Owner = new(@"ownerRoutePath=(\S+) windowId=(\d+)");
    static readonly Regex Focus = new(@"rendererWindowAppearance=primary rendererWindowFocused=true rendererWindowId=(\d+)");
    public void Take(string line)
    {
        if (line.Length < 24) return;
        string stamp = line[..24];
        if (line.Contains("IAB_LIFECYCLE received browser sidebar owner sync "))
        {
            var m = Owner.Match(line);
            if (m.Success)
            {
                string win = m.Groups[2].Value, path = m.Groups[1].Value;
                if (!windows.TryGetValue(win, out var old) || string.CompareOrdinal(stamp, old.stamp) >= 0)
                    windows[win] = (stamp, path.StartsWith("/local/") && Guid.TryParseExact(path[7..].Split('/', '?', '#')[0], "D", out var id) ? id.ToString() : "");
            }
        }
        if (line.Contains("rendererWindowFocused=true") && string.CompareOrdinal(stamp, focusStamp) >= 0)
        {
            var m = Focus.Match(line); if (m.Success) { focus = m.Groups[1].Value; focusStamp = stamp; }
        }
    }
    public string Current => windows.TryGetValue(focus, out var v) ? v.id : focus == "" && windows.Count == 1 ? windows.Values.First().id : "";
    public string Read(int process)
    {
        if (pid != process) { pid = process; focus = focusStamp = ""; windows.Clear(); offsets.Clear(); scan = default; }
        if (process == 0) return "";
        if (DateTime.Now >= scan)
        {
            scan = DateTime.Now.AddSeconds(6);
            paths=LogFiles(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),pid);
        }
        foreach (string file in paths)
        {
            if(!File.Exists(file)){scan=default;continue;}
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var off = offsets.GetValueOrDefault(file); if (stream.Length == off) continue;
            if (off < stream.Length) stream.Position = off;
            offsets[file] = Lines.Read(stream, Take, false);
        }
        return Current;
    }
}
record Frame(string Active, Snapshot[] All, int Indexed, string Issue)
{
    public Snapshot? Current => All.FirstOrDefault(s => s.Info.Id == Active);
    public IReadOnlyDictionary<string,RequestSample>? Timings {get;init;}
    public int MissingFiles {get;init;}
    public bool HistoryReady {get;init;}
    internal long NextStatusChange(long now)
    {
        long next=long.MaxValue;
        foreach(var s in All){
            long until=s.BusyUntilTicks;
            if(until>now && until<next)next=until;
        }
        return next;
    }
}
class Engine
{
    readonly Route route = new();
    readonly RequestTimings timings = new();
    ContextIndex? index;
    readonly Dictionary<string, Ledger> ledgers = [];
    readonly Dictionary<string, Snapshot> views = [];
    DateTime scan;
    List<Meta> catalog = [];
    string previous = "";
    long nextStatus=long.MaxValue;
    sealed record Scope(string? Pinned,bool Agents,bool History);
    volatile Scope scope=new(null,false,false);
    Scope? reading;
    HashSet<string>? family;
    (Meta Entry,FileInfo File)[] files=[];
    static readonly ParallelOptions workers=new(){MaxDegreeOfParallelism=Math.Clamp(Environment.ProcessorCount/2,1,4)};
    readonly SemaphoreSlim wake=new(0,1);
    // 界面线程一次提交选中项和读取范围。切页无需等到下一次定时轮询。
    public void Select(string? pinned,int tab)
    {
        bool agents=tab==1, history=tab is 2 or 3;
        var old=scope;
        if(old.Pinned==pinned && old.Agents==agents && old.History==history)return;
        scope=new(pinned,agents,history);
        if((agents || history || pinned!=old.Pinned) && wake.CurrentCount==0)wake.Release();
    }
    public volatile Frame View = new("", [], 0, "正在读取本机会话");
    // 只并行读取独立的新会话。文件内按行处理继承边界和晚到记录，完成顺序不能改变同时间会话的归属。
    internal static Ledger?[] ReadHistory(List<Ledger> files)
    {
        var ready=new Ledger?[files.Count];
        Parallel.For(0,files.Count,workers,i=>{
            var ledger=files[i];
            try{
                ready[i]=ledger.Poll();
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
                // 读取中途失败，丢弃未完成的实例，下次从头重试。
            }
        });
        return ready;
    }
    // 只在索引、当前聊天或页面范围改变时重建读取清单。明细包含去重所需的直系祖先。
    void Track(Scope selection,string id)
    {
        string selected=selection.Pinned??id;
        var (visible,ancestors)=selection.Agents?CallIndex.Family(catalog,selected):default;
        files=catalog.Where(m=>selection.History || m.Id==id || m.Id==selected ||
            visible?.Contains(m.Id)==true || ancestors?.Contains(m.Id)==true)
            .OrderByDescending(m=>m.Id==id).Select(m=>(m,new FileInfo(m.File))).ToArray();
        family=visible;
        reading=selection;
    }

    public void Step(int pid, bool full = false)
    {
        var id = route.Read(pid);
        bool changed = id != previous;
        bool rescan=scan<=DateTime.Now || changed || full;
        if (rescan)
        {
            var next = Catalog.Read();
            if(!catalog.SequenceEqual(next)){
                changed=true;
                catalog=next;
                var valid=catalog.Select(x=>x.Id).ToHashSet();
                foreach(var old in ledgers.Keys.Where(k=>!valid.Contains(k)).ToList())ledgers.Remove(old);
                foreach(var old in views.Keys.Where(k=>!valid.Contains(k)).ToList())views.Remove(old);
            }
            scan = DateTime.Now.AddSeconds(10);
        }
        var selection=full?new Scope(scope.Pinned,true,true):scope;
        if(changed || reading!=selection)Track(selection,id);
        previous=id;
        bool history=selection.History;
        var selected=selection.Pinned??id;
        // Windows 目录枚举可能拿到写入前的长度。逐文件刷新属性，长列表限量并行，仍按原顺序消费。
        bool batch=files.Length>=32;
        if(batch)Parallel.For(0,files.Length,workers,i=>files[i].File.Refresh());
        int failed = 0, missing = 0;
        List<Ledger>? initial=null;
        foreach (var (meta,file) in files)
        {
            try
            {
                if(!batch)file.Refresh();
                if (!file.Exists) {
                    missing++;
                    if(views.Remove(meta.Id))changed=true;
                    ledgers.Remove(meta.Id);
                    if(index?.Info.Id==meta.Id)index=null;
                    continue;
                }
                bool reload=false;
                if (!ledgers.TryGetValue(meta.Id,out var l) || l.Info.File!=meta.File)
                {
                    reload=true;
                    l = new(meta);
                    if(index?.Info.Id==meta.Id)index=null;
                    // 文件短暂被占用时继续显示上次成功的快照，路径改变则不能沿用。
                    if(views.TryGetValue(meta.Id,out var last) && last.Info.File!=meta.File)
                        changed |= views.Remove(meta.Id);
                    if(history){
                        ledgers.Remove(meta.Id);
                        (initial??=[]).Add(l);
                        continue;
                    }
                    ledgers[meta.Id]=l;
                }
                long before=l.Offset;
                // 同步工具可能保留原时间戳。索引复查时额外核对选中的文件，避免反复打开所有历史。
                var currentLog=l.Poll(file,rescan && meta.Id==selected,
                    meta.Id==selected && index?.Info.Id==selected?index:null);
                bool replaced=currentLog!=l;
                if(replaced){
                    ledgers[meta.Id]=currentLog;
                    if(index?.Info.Id==meta.Id)index=null;
                }
                bool dirty=currentLog.Info!=meta;
                currentLog.Info=meta;
                if (reload || replaced || currentLog.Offset!=before || dirty || !views.ContainsKey(meta.Id))
                {
                    var next=currentLog.Freeze();
                    if(views.TryGetValue(meta.Id,out var old)){
                        // 仅追加正文时保留对应读数，下面仍按响应边界核对分类。
                        if(!reload && !replaced && old.Breakdown!=null && old.Latest==next.Latest)
                            next=next with{Breakdown=old.Breakdown};
                        if(next==old)continue;
                    }
                    views[meta.Id] = next; changed = true;
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
                // 保留已发布快照，丢弃可能只消费了一部分的读取器，重试时从文件头核对。
                ledgers.Remove(meta.Id);
                if(index?.Info.Id==meta.Id)index=null;
                failed++;
            }
        }
        if(initial!=null){
            foreach(var ledger in ReadHistory(initial)){
                if(ledger==null){failed++;continue;}
                ledgers[ledger.Info.Id]=ledger;
                views[ledger.Info.Id]=ledger.Freeze();
                changed=true;
            }
        }
        string issue = failed > 0 ? $"{failed} 个会话读取失败" :
            id!="" && !views.ContainsKey(id) && catalog.Any(m=>m.Id==id) ? "当前会话的本地记录不可用，请检查是否已同步到这台电脑" : "";
        if(views.TryGetValue(selected,out var current) && ledgers.TryGetValue(selected,out var source)){
            if(index==null || index.Info.Id!=selected || index.Info.File!=current.Info.File || index.Offset>source.Offset)
                index=new ContextIndex(current.Info);
            // 分类只有在完整行推进时才会变化。无可分类正文也是有效结果，不能每秒重新打开文件。
            if(current.Latest!=null){
                try{
                    var parts=index.Offset==source.Offset?index.Match(current):index.Read(current,source);
                    if(current.Breakdown!=parts){views[selected]=current with{Breakdown=parts};changed=true;}
                }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){index=null;}
            }
        }else index=null;
        // 请求日志可能比用量记录晚到。独立刷新计时，避免等待下一步才显示上一条的速度。
        // 只有明细消费计时。离开该页保留上一批读数，切回时仍执行缓存校验。
        var samples=family==null?View.Timings:timings.Read(views.Values.Where(s=>family.Contains(s.Info.Id)));
        // 即便日志没有再写入，进行中的会话到期也要刷新一次。保留原始读取和用量快照。
        long now=DateTime.Now.Ticks;
        if (changed || now>=nextStatus || View.Issue != issue || View.Active != id || !ReferenceEquals(View.Timings,samples) ||
            history && (!View.HistoryReady || View.MissingFiles!=missing)){
            var frame=new Frame(id, views.Values.OrderByDescending(x => x.Last).ToArray(), catalog.Count, issue){
                Timings=samples, HistoryReady=history || View.HistoryReady && !changed,
                MissingFiles=history?missing:View.MissingFiles
            };
            nextStatus=frame.NextStatusChange(now);
            View=frame;
        }
    }
    public async Task Watch(Func<int> process, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try { Step(process()); }
            catch (Exception ex)
            {
                string message=ex switch {
                    CatalogIssue => ex.Message,
                    UnauthorizedAccessException => "没有读取会话的权限，请检查本地目录",
                    IOException => "本地记录正在被占用，稍后会自动重试",
                    _ => "暂时无法读取会话，稍后会自动重试"
                };
                if (View.Issue != message || View.Active != "") View = View with { Active = "", Issue = message };
            }
            await wake.WaitAsync(1050,token);
        }
    }
}
