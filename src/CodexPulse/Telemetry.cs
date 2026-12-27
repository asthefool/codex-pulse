global using System.IO;
global using System.Text.Json;
global using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
namespace CodexPulse;

static class Fields
{
    public static JsonElement V(this JsonElement j, string key) => j.ValueKind == JsonValueKind.Object && j.TryGetProperty(key, out var v) ? v : default;
    public static long N(this JsonElement j, string key, long fallback = 0) => j.V(key).ValueKind == JsonValueKind.Number && j.V(key).TryGetInt64(out long n) ? n : fallback;
    public static string S(this JsonElement j, string key) => j.V(key).ValueKind == JsonValueKind.String ? j.V(key).GetString()! : "";
}
record Usage(long Input, long Cached, long Output, long Thought, long Total)
{
    public static Usage Read(JsonElement j)
    {
        long input=j.N("input_tokens",-1),cached=j.N("cached_input_tokens",-1);
        long output=j.N("output_tokens",-1),thought=j.N("reasoning_output_tokens",-1);
        return new(Math.Max(0,input),Math.Max(0,cached),Math.Max(0,output),Math.Max(0,thought),
            j.N("total_tokens",Math.Max(0,input)+Math.Max(0,output))){
            HasThought=thought>=0 && thought<=output, HasCache=cached>=0 && cached<=input,
            HasPricingData=input>=0 && cached>=0 && cached<=input && output>=0
        };
    }
    public bool HasThought {get;init;}=true;
    public bool HasCache {get;init;}=true;
    public bool HasPricingData {get;init;}=true;
    public long? Reasoning=>HasThought && Thought>=0 && Thought<=Output?Thought:null;
    public long? Body=>Output-Reasoning;
    public bool CacheKnown => HasCache && Cached>=0 && Cached<=Input;
    public double Hit => CacheKnown && Input>0 ? 100d*Cached/Input : -1;

    // 总量和可拆分程度是两件事。某个步骤缺字段时，不把汇总后的零当作观测值。
    public static Usage Sum(IEnumerable<Usage> rows)
    {
        long input=0,cached=0,output=0,thought=0,total=0;
        bool cacheKnown=true,reasoningKnown=true,priced=true;
        foreach (var u in rows)
        {
            input+=u.Input; cached+=u.Cached; output+=u.Output; thought+=u.Thought; total+=u.Total;
            cacheKnown &= u.CacheKnown;
            reasoningKnown &= u.Reasoning.HasValue;
            priced &= u.HasPricingData;
        }
        return new(input,cached,output,thought,total) {
            HasCache=cacheKnown,HasThought=reasoningKnown,HasPricingData=priced
        };
    }
}
record Quota(double Left, long Reset, long Minutes, DateTime At, DateTime Start, double Initial)
{
    public static Quota Next(Quota? previous, double left, long reset, long minutes, DateTime at)
    {
        // 只比较同一个窗口内的历史快照，额度增加或重置时间变更时重新采样。
        if (previous != null && reset == previous.Reset && left <= previous.Left && at >= previous.At)
            return previous with { Left = left, At = at };
        return new(left, reset, minutes, at, at, left);
    }
    public string Trend()
    {
        double hours = (At - Start).TotalHours; double drop = Initial - Left;
        if (DateTime.Now - At > TimeSpan.FromMinutes(10)) return "快照超过 10 分钟，暂停预测";
        if (hours < 1d / 6 || drop < 2 || !UI.Valid(this) || Reset > 253402300799) return "同周期样本不足";
        double pace = drop / hours, until = Left / pace;
        var forecast = DateTimeOffset.FromUnixTimeSeconds(Reset).LocalDateTime <= At.AddHours(Math.Min(until, 8760)) ? "预计可用至重置" : $"预计 {until:0.#} 小时后耗尽";
        return $"观测 {hours * 60:0} 分钟 · 每小时下降 {pace:0.#} 个百分点 · {forecast}";
    }
}
record Decode(long End,long Duration,long Tokens) {
 public double Speed=>1000d*Tokens/Duration;
}
// 档位是该轮请求的设置，和实际推理 Token 数分开记录。
readonly record struct ModelProfile(string Model,string Effort);
record Call(DateTime At, string Model, string Turn, string Response, Usage U)
{
    public string Effort {get;init;}="";
    public string ContextModel {get;init;}="";
    // 原始 Model 仍是计价依据。少量旧记录只有 turn_context 提供模型名。
    public ModelProfile Profile=>new(Model.Length==0?ContextModel:Model,Effort);
}
record Turn(string Id, DateTime At, long Duration, long Ttft, long Tools, long Output, int Count)
{
    public double Speed => Duration > 0 ? Output * 1000d / Duration : -1;
}
record Compact(DateTime At, long Before, long After);
record Meta(string Id, string File, string Name, string Project, string Parent, string Status);
record Snapshot(Meta Info, Call[] Calls, Turn[] Turns, Compact[] Compacts, Usage Total, long Window, Quota? Short, Quota? Week, DateTime? Started, long Tools, DateTime Last, int Skipped,Decode[] Messages)
{
    public Composition? Breakdown {get;init;}
    public ModelProfile? ActiveProfile {get;init;}
    public string ActiveTurn {get;init;}="";
    public double Pace
    {
        get
        {
            if (!Busy || Started == null) return Turns.LastOrDefault()?.Speed ?? -1;
            double elapsed = (DateTime.Now - Started.Value).TotalSeconds;
            long output = Calls.Reverse().TakeWhile(c => c.At >= Started.Value)
                .Where(c => ActiveTurn=="" || c.Turn=="" || c.Turn==ActiveTurn).Sum(c => c.U.Output);
            return elapsed >= .5 && output > 0 ? output / elapsed : -1;
        }
    }
    public Call? Latest => Calls.LastOrDefault();
    public double Context => Window > 0 && Latest != null ? 100d * Latest.U.Total / Window : -1;
    public bool Busy => Started != null && DateTime.Now - Last < TimeSpan.FromMinutes(10);
}
class Ledger(Meta info)
{
    public Meta Info = info;
    public long Offset;
    long ordinal, firstOwnRecord;
    readonly List<Decode> messages=[];
    readonly List<Call> calls = [];
    readonly List<Turn> turns = [];
    readonly List<Compact> compacts = [];
    readonly HashSet<string> seen = [];
    readonly List<(long a, long b)> intervals = [];
    Quota? shortQ, week;
    long window;
    readonly Dictionary<string,(long Output,int Count)> pendingUsage = [];
    readonly Dictionary<string,int> completed = [];
    int skipped;
    string turn = "";
    readonly Dictionary<string,ModelProfile> profiles=[];
    ModelProfile? activeProfile;
    DateTime? started;
    DateTime last;
    Usage total = new(0, 0, 0, 0, 0);
    bool modern;
    Snapshot? frozen;
    bool turnsRevised, compactsRevised;
    long? toolTime = 0;
    long Tools => toolTime ??= Union(intervals);
    public Snapshot Freeze()
    {
        // 已发布的数组保持只读。调用和消息只追加，轮次和压缩记录还可能原位补写。
        static T[] Copy<T>(List<T> rows, T[]? prior, bool revised = false) =>
            !revised && prior != null && prior.Length == rows.Count ? prior : rows.ToArray();
        var next = new Snapshot(Info, Copy(calls,frozen?.Calls), Copy(turns,frozen?.Turns,turnsRevised),
            Copy(compacts,frozen?.Compacts,compactsRevised), total, window, shortQ, week, started,
            Tools, last, skipped, Copy(messages,frozen?.Messages))
            {ActiveProfile=started!=null?activeProfile:null,ActiveTurn=started!=null?turn:""};
        turnsRevised = compactsRevised = false;
        if (frozen != null && frozen == next) return frozen;
        return frozen = next;
    }
    public static long Union(IEnumerable<(long a, long b)> ranges)
    {
        long sum = 0, end = 0;
        foreach (var (a, b) in ranges.OrderBy(x => x.a)) { if (a > 0 && b >= a) { sum += Math.Max(0, b - Math.Max(end, a)); end = Math.Max(end, b); } }
        return sum;
    }
    void Add(Call c, Usage thread)
    {
        if (!seen.Add(c.Response)) return;
        if(c.Turn==turn && turn.Length>0)activeProfile=c.Profile;
        if (compacts.Count > 0 && compacts[^1].After == 0) {
            compacts[^1] = compacts[^1] with { After = c.U.Total };
            compactsRevised = true;
        }
        calls.Add(c);
        total = thread.Total > 0 ? thread : Usage.Sum([total,c.U]);
        // 迟到的用量回写所属轮次。已经发布的快照保持不变，下一帧才显示修正值。
        var owner=c.Turn==""?turn:c.Turn;
        if(owner!="" && completed.TryGetValue(owner,out int position)){
            var prior=turns[position];
            turns[position]=prior with {Output=prior.Output+c.U.Output,Count=prior.Count+1};
            turnsRevised = true;
        }else{
            var pending=pendingUsage.GetValueOrDefault(owner);
            pendingUsage[owner]=(pending.Output+c.U.Output,pending.Count+1);
        }
    }
    public void Consume(string line)=>Consume(Encoding.UTF8.GetBytes(line));
    void Consume(ReadOnlyMemory<byte> line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement; string kind = r.S("type"); var p = r.V("payload");
            // 子代理可以继承其他会话的整段历史。只信本文件首条元数据，避免嵌套的元数据覆盖边界。
            if(kind=="session_meta"){
                if(ordinal==0 && p.S("id")==Info.Id)firstOwnRecord=p.N("subagent_history_start_ordinal");
                return;
            }
            if (!r.V("timestamp").TryGetDateTimeOffset(out var dto)) return;
            DateTime at = dto.LocalDateTime;
            if (kind == "turn_context")
            {
                if(p.S("thread_id") is {Length:>0} threadId && threadId!=Info.Id)return;
                string id=p.S("turn_id");
                var context=new ModelProfile(p.S("model"),p.S("effort").Trim().ToLowerInvariant());
                if(id.Length>0)profiles[id]=context;
                if(id.Length==0 || id==turn)activeProfile=context;
                return;
            }
            if (kind == "compacted") { compacts.Add(new(at, calls.LastOrDefault()?.U.Total ?? 0, 0)); return; }
            if (kind == "token_usage_record")
            {
                if (p.S("thread_id") != "" && p.S("thread_id") != Info.Id) return;
                modern = true;
                string key = p.S("response_id");
                string id=p.S("turn_id"), name=p.S("model");
                // 延迟写入的调用只能关联自身轮次，不能取最新会话或父代理的档位。
                profiles.TryGetValue(id,out var context);
                string effort=p.S("effort").Trim().ToLowerInvariant();
                if(effort=="" && (name=="" || context.Model==name || string.IsNullOrEmpty(context.Model)))
                    effort=context.Effort??"";
                var call=new Call(at,name,id,key.Length>0?key:r.S("timestamp"),Usage.Read(p.V("usage")))
                    {Effort=effort,ContextModel=name==""?context.Model??"":""};
                Add(call,Usage.Read(p.V("thread_token_usage")));
                last = at; return;
            }
            if (kind != "event_msg") return;
            last = at;
            switch (p.S("type"))
            {
                case "task_started":
                    started = at; turn = p.S("turn_id"); intervals.Clear(); toolTime = 0;
                    if(turn=="")pendingUsage.Remove("");
                    activeProfile=profiles.TryGetValue(turn,out var profile)?profile:null;
                    window = p.N("model_context_window", window); break;
                case "item_completed":
                    if(p.V("item").S("type")=="AgentMessage"){
                        long count=p.N("content_token_count",p.V("item").N("content_token_count"));
                        long start=p.N("started_at_ms"),end=p.N("completed_at_ms");
                        if(count>=16 && start>0 && end-start>=200)messages.Add(new(end,end-start,count));
                    }
                    if (p.V("item").S("type") is "CommandExecution" or "McpToolCall" or "WebSearch" or "DynamicToolCall" or "ImageView") {
                        intervals.Add((p.N("started_at_ms"), p.N("completed_at_ms")));
                        toolTime = null;
                    }
                    break;
                case "task_complete":
                    if (started != null && p.S("turn_id") == turn){
                        pendingUsage.Remove(turn,out var totals);
                        if(turn!="")completed[turn]=turns.Count;
                        turns.Add(new(turn, at, p.N("duration_ms", -1), p.N("time_to_first_token_ms", -1), Tools, totals.Output, totals.Count));
                        started = null;
                    }
                    break;
                case "turn_aborted": case "task_aborted":
                    if (p.S("turn_id") is "" || p.S("turn_id")==turn){
                        pendingUsage.Remove(turn);
                        started=null;
                    }
                    break;
                case "token_count":
                    var info = p.V("info"); window = info.N("model_context_window", window);
                    var thread = Usage.Read(info.V("total_token_usage"));
                    // 新版同时写入 usage 和 count，两者不可相加。旧版仅使用递增快照。
                    if (!modern && thread.Total > total.Total && info.V("last_token_usage").ValueKind == JsonValueKind.Object)
                        Add(new(at,activeProfile?.Model??"",turn,"legacy-"+thread.Total,Usage.Read(info.V("last_token_usage")))
                            {Effort=activeProfile?.Effort??""},thread);
                    var limits = p.V("rate_limits");
                    if (limits.S("limit_id") is "" or "codex")
                    {
                        foreach (string name in new[] { "primary", "secondary" })
                        {
                            var item = limits.V(name);
                            if (item.V("used_percent").ValueKind != JsonValueKind.Number) continue;
                            var minutes = item.N("window_minutes");
                            var q = Quota.Next(minutes == 300 ? shortQ : week, Math.Clamp(100 - item.V("used_percent").GetDouble(), 0, 100), item.N("resets_at"), minutes, at);
                            if (q.Minutes == 300) shortQ = q; if (q.Minutes == 10080) week = q;
                        }
                    }
                    break;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { skipped++; }
    }
    // 只消费完整换行，正在追加的最后一行留至下一次。
    public bool Poll()
    {
        using var stream = new FileStream(Info.File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
        if (stream.Length <= Offset) return false;
        stream.Position = Offset;
        long before = Offset;
        Read(stream);
        return Offset != before;
    }
    internal void Read(Stream stream)
    {
        // 首条元数据确定继承边界后，只查找换行，不再拼接、解码继承的大段正文。
        Offset=Lines.ReadUtf8(stream,Consume,true,()=>ordinal++,()=>ordinal<firstOwnRecord);
    }
}



// 在字节层面找换行，兼容 CRLF、跨块 UTF-8 和写入中的半行。
static class Lines
{
    public static long Read(Stream stream,Action<string> take,bool telemetry)=>
        ReadUtf8(stream,line=>take(Encoding.UTF8.GetString(line.Span)),telemetry);

    // 只在同步回调中使用缓冲区。历史汇总直接解析 UTF-8，不复制整行正文到 UTF-16。
    internal static long ReadUtf8(Stream stream,Action<ReadOnlyMemory<byte>> take,bool telemetry,
        Action? advance=null,Func<bool>? inherited=null)
    {
        long complete = stream.Position;
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        using var partial = new MemoryStream();
        bool skip = inherited?.Invoke() == true;
        try
        {
            int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                int start = 0;
                while (start < count)
                {
                    int end = Array.IndexOf(buffer, (byte)10, start, count - start);
                    var chunk = buffer.AsSpan(start, (end < 0 ? count : end) - start);
                    if (!skip && telemetry && partial.Length == 0 && chunk.Length >= 100)
                    {
                        var head = chunk[..100];
                        skip = head.IndexOf("\"type\":\"response_item\""u8) >= 0 || head.IndexOf("\"type\":\"world_state\""u8) >= 0;
                    }
                    if (!skip && partial.Length + chunk.Length > 16777216) skip = true;
                    if (!skip && (partial.Length > 0 || end < 0)) partial.Write(chunk);
                    if (end < 0) break;
                    if (!skip)
                    {
                        ReadOnlyMemory<byte> line = partial.Length > 0
                            ? partial.GetBuffer().AsMemory(0,(int)partial.Length) : buffer.AsMemory(start,chunk.Length);
                        if (line.Span.StartsWith(Encoding.UTF8.Preamble)) line = line[3..];
                        if (!line.IsEmpty && (!telemetry || line.Span[0] == '{')) take(line);
                    }
                    // 起始序号包含已跳过的正文和世界状态，半行等下次读完再计数。
                    advance?.Invoke();
                    skip = inherited?.Invoke() == true; partial.SetLength(0);
                    complete = stream.Position - count + end + 1; start = end + 1;
                }
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer, true); }
        return complete;
    }
}
