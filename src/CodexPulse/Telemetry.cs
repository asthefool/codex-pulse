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
        long total=j.N("total_tokens",-1);
        if(total<0 && input>=0 && output>=0 && input<=long.MaxValue-output)total=input+output;
        return new(Math.Max(0,input),Math.Max(0,cached),Math.Max(0,output),Math.Max(0,thought),Math.Max(0,total)){
            HasInput=input>=0,HasOutput=output>=0,MissingTotals=total<0?1:0,
            HasThought=thought>=0 && thought<=output, HasCache=cached>=0 && cached<=input,
        };
    }
    public bool HasInput {get;init;}=true;
    public bool HasOutput {get;init;}=true;
    public int MissingTotals {get;init;}
    public bool HasThought {get;init;}=true;
    public bool HasCache {get;init;}=true;
    public long? KnownInput=>HasInput?Input:null;
    public long? KnownOutput=>HasOutput?Output:null;
    public long? KnownTotal=>MissingTotals==0?Total:null;
    public long? Reasoning=>HasOutput && HasThought && Thought>=0 && Thought<=Output?Thought:null;
    public long? Body=>Output-Reasoning;
    public bool CacheKnown => HasInput && HasCache && Cached>=0 && Cached<=Input;
    public double Hit => CacheKnown && Input>0 ? 100d*Cached/Input : -1;

    // 总量和可拆分程度是两件事。某个步骤缺字段时，不把汇总后的零当作观测值。
    internal struct Accumulator
    {
        long input,cached,output,thought,total;
        int missingTotals;
        bool missingInput,missingOutput,missingCache,missingThought;
        public readonly long Total=>total;
        public void Add(Usage u){
            input+=u.Input; cached+=u.Cached; output+=u.Output; thought+=u.Thought; total+=u.Total;
            missingTotals+=u.MissingTotals;
            missingInput|=!u.HasInput;missingOutput|=!u.HasOutput;
            missingCache|=!u.CacheKnown;missingThought|=!u.Reasoning.HasValue;
        }
        public readonly Usage Value=>new(input,cached,output,thought,total){
            HasInput=!missingInput,HasOutput=!missingOutput,MissingTotals=missingTotals,
            HasCache=!missingCache,HasThought=!missingThought
        };
    }
    public static Usage Sum(IEnumerable<Usage> rows)
    {
        var sum=new Accumulator();
        foreach(var row in rows)sum.Add(row);
        return sum.Value;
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
    // 旧版累计和缺 ID 时的文件行号只在本会话内使用，不能跨会话去重或关联外部计时。
    public bool HasResponse {get;init;}=true;
    public bool HasOwner {get;init;}
    public bool CanMatchTiming=>HasResponse && U.HasInput && U.HasOutput;
    internal static string LocalKey(long ordinal)=>"local-"+ordinal;
    public string Effort {get;init;}="";
    public string ContextModel {get;init;}="";
    // 原始 Model 仍是计价依据。少量旧记录只有 turn_context 提供模型名。
    public ModelProfile Profile=>new(Model.Length==0?ContextModel:Model,Effort);
}
record Turn(string Id, DateTime At, long Duration, long Ttft, long Tools, long? Output, int Count)
{
    public double Speed => Duration>0 && Output is long n ? n*1000d/Duration : -1;
    public static double AverageSpeed(IEnumerable<Turn> turns)
    {
        long duration=0,output=0;
        foreach(var t in turns){
            if(t.Duration<=0 || t.Output is not long n)continue;
            output+=n;duration+=t.Duration;
        }
        return duration>0?1000d*output/duration:-1;
    }
}
record Compact(DateTime At,long? Before,long? After=null,bool Waiting=true);
record Meta(string Id, string File, string Name, string Project, string Parent, string Status);
record Snapshot(Meta Info, Call[] Calls, Turn[] Turns, Compact[] Compacts, Usage Total, long Window, Quota? Short, Quota? Week, DateTime? Started, long Tools, DateTime Last, int Skipped,Decode[] Messages)
{
    public Composition? Breakdown {get;init;}
    public ModelProfile? ActiveProfile {get;init;}
    public string ActiveTurn {get;init;}="";
    internal long? ActiveOutput {get;init;}
    public double Pace
    {
        get
        {
            if (!Busy || Started == null) return Turns.LastOrDefault()?.Speed ?? -1;
            double elapsed = (DateTime.Now - Started.Value).TotalSeconds;
            return elapsed >= .5 && ActiveOutput is >0 ? ActiveOutput.Value / elapsed : -1;
        }
    }
    // 采集按落盘顺序编号。旧轮次可以补写在文件尾部，概览仍取最近有效的一步。
    internal int? LatestIndex {get;init;}
    public Call? Latest => LatestIndex is int i ? Calls.ElementAtOrDefault(i) : Calls.LastOrDefault();
    public double Context => Window>0 && Latest?.U is {MissingTotals:0} u ? 100d*u.Total/Window : -1;
    internal long BusyUntilTicks=>Started==null?0:Last.Ticks+TimeSpan.FromMinutes(10).Ticks;
    public bool Busy => Started != null && DateTime.Now.Ticks<BusyUntilTicks;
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
    DateTime windowAt;
    readonly Dictionary<string,(long? Output,int Count)> pendingUsage = [];
    readonly Dictionary<string,int> completed = [];
    int skipped;
    string turn = "";
    readonly Dictionary<string,ModelProfile> profiles=[];
    readonly HashSet<string> observedTurns=[];
    string latestTurn="";
    DateTime latestTurnAt;
    int latestIndex=-1;
    string latestReadingTurn="";
    ModelProfile? activeProfile;
    DateTime? started;
    DateTime last;
    Usage total = new(0, 0, 0, 0, 0);
    bool modern;
    Snapshot? frozen;
    bool callsRevised, turnsRevised, compactsRevised;
    long? toolTime = 0;
    long Tools => toolTime ??= Union(intervals);
    public Snapshot Freeze()
    {
        // 已发布的数组保持只读。补齐旧版调用的响应 ID 时，步数不变也要替换数组。
        static T[] Copy<T>(List<T> rows, T[]? prior, bool revised = false) =>
            !revised && prior != null && prior.Length == rows.Count ? prior : rows.ToArray();
        var next = new Snapshot(Info, Copy(calls,frozen?.Calls,callsRevised), Copy(turns,frozen?.Turns,turnsRevised),
            Copy(compacts,frozen?.Compacts,compactsRevised), total, window, shortQ, week, started,
            Tools, last, skipped, Copy(messages,frozen?.Messages))
            {ActiveProfile=started!=null?activeProfile:null,ActiveTurn=started!=null?turn:"",
             ActiveOutput=started!=null?pendingUsage.GetValueOrDefault(turn).Output:null,
             LatestIndex=latestIndex==calls.Count-1?null:latestIndex};
        callsRevised = turnsRevised = compactsRevised = false;
        if (frozen != null && frozen == next) return frozen;
        return frozen = next;
    }
    public static long Union(IEnumerable<(long a, long b)> ranges)
    {
        long sum = 0, end = 0;
        foreach (var (a, b) in ranges.OrderBy(x => x.a)) { if (a > 0 && b >= a) { sum += Math.Max(0, b - Math.Max(end, a)); end = Math.Max(end, b); } }
        return sum;
    }
    void ObserveTurn(string id,DateTime at)
    {
        // 没有 task_started 的日志也能按首条记录排序。同一时间由先后出现顺序决定。
        if(id=="" || !observedTurns.Add(id) || at<latestTurnAt)return;
        latestTurn=id;
        latestTurnAt=at;
    }
    void Add(Call c, Usage thread, bool firstModern=false)
    {
        if (c.HasResponse && !seen.Add(c.Response)) return;
        var owner=c.Turn==""?turn:c.Turn;
        ObserveTurn(owner,c.At);
        // 跨轮按首次记录的顺序，同轮才比较单步时间。文件尾部可能补写旧轮的调用。
        bool newer=latestIndex<0 || c.At>=calls[latestIndex].At;
        bool current=owner=="" ? newer : owner==latestTurn && (owner!=latestReadingTurn || newer);
        if(current && c.Turn==turn && turn.Length>0)activeProfile=c.Profile;
        // 过渡日志可能先写 token_count。只有同轮、同累计、同分项才确认是同一步。
        if(firstModern && calls.Count>0 && c.Turn!="" && calls[^1].Turn==c.Turn &&
            thread.Total>0 && thread.Total==total.Total && c.U.HasInput && c.U.HasOutput && calls[^1].U==c.U){
            calls[^1]=c;
            callsRevised=true;
            return;
        }
        if(current){
            latestIndex=calls.Count;
            latestReadingTurn=owner;
            if (compacts.Count>0 && compacts[^1].Waiting && c.At>=compacts[^1].At) {
                compacts[^1] = compacts[^1] with { After=c.U.KnownTotal,Waiting=false };
                compactsRevised = true;
            }
        }
        calls.Add(c);
        if(thread.Total<=0)total=Usage.Sum([total,c.U]);
        else if(current || thread.Total>total.Total)total=thread;
        // 迟到的用量回写所属轮次。已经发布的快照保持不变，下一帧才显示修正值。
        if(owner!="" && completed.TryGetValue(owner,out int position)){
            var prior=turns[position];
            turns[position]=prior with {Output=(prior.Count==0?0:prior.Output)+c.U.KnownOutput,Count=prior.Count+1};
            turnsRevised = true;
        }else{
            var pending=pendingUsage.GetValueOrDefault(owner);
            pendingUsage[owner]=((pending.Count==0?0:pending.Output)+c.U.KnownOutput,pending.Count+1);
        }
    }
    public void Consume(string line){
        Consume(Encoding.UTF8.GetBytes(line));
        ordinal++;
    }
    void Consume(ReadOnlyMemory<byte> line)=>Consume(line,null);
    void Consume(ReadOnlyMemory<byte> line,ContextIndex? index)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r=doc.RootElement;
            Parse(r);
            index?.Observe(r,latestIndex<0?"":calls[latestIndex].Response,ordinal);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { skipped++; }
        void Parse(JsonElement r)
        {
            string kind = r.S("type"); var p = r.V("payload");
            if(kind is "response_item" or "world_state")return;
            // 子代理可以继承其他会话的整段历史。只信本文件首条元数据，避免嵌套的元数据覆盖边界。
            if(kind=="session_meta"){
                if(ordinal==0 && p.S("id")==Info.Id)firstOwnRecord=p.N("subagent_history_start_ordinal");
                return;
            }
            if (r.V("timestamp") is not {ValueKind:JsonValueKind.String} time || !time.TryGetDateTimeOffset(out var dto)) return;
            DateTime at = dto.LocalDateTime;
            string threadId=p.S("thread_id");
            if(threadId!="" && threadId!=Info.Id)return;
            if (kind == "turn_context")
            {
                string id=p.S("turn_id");
                ObserveTurn(id,at);
                var context=new ModelProfile(p.S("model"),p.S("effort").Trim().ToLowerInvariant());
                if(id.Length>0)profiles[id]=context;
                if(id.Length==0 || id==turn)activeProfile=context;
                return;
            }
            if (kind == "compacted") { compacts.Add(new(at,latestIndex<0?null:calls[latestIndex].U.KnownTotal)); return; }
            if (kind == "token_usage_record")
            {
                string key = p.S("response_id");
                string id=p.S("turn_id"), name=p.S("model");
                // 延迟写入的调用只能关联自身轮次，不能取最新会话或父代理的档位。
                profiles.TryGetValue(id,out var context);
                string effort=p.S("effort").Trim().ToLowerInvariant();
                if(effort=="" && (name=="" || context.Model==name || string.IsNullOrEmpty(context.Model)))
                    effort=context.Effort??"";
                var call=new Call(at,name,id,key.Length>0?key:Call.LocalKey(ordinal),Usage.Read(p.V("usage")))
                    {HasResponse=key.Length>0,HasOwner=threadId!="",Effort=effort,ContextModel=name==""?context.Model??"":""};
                Add(call,Usage.Read(p.V("thread_token_usage")),!modern);
                modern = true;
                if(at>last)last=at;
                return;
            }
            if (kind != "event_msg") return;
            if(at>last)last=at;
            string eventTurn=p.S("turn_id");
            string eventType=p.S("type");
            if(started==null && eventType=="token_count")ObserveTurn(eventTurn,at);
            string currentTurn=started!=null?turn:latestTurn;
            bool sameTurn=eventTurn=="" || eventTurn==currentTurn;
            switch (eventType)
            {
                case "task_started":
                    if(started!=null && eventTurn!="" && eventTurn==turn)break;
                    ObserveTurn(eventTurn,at);
                    if(at<latestTurnAt || eventTurn!="" && (latestTurn!=eventTurn || completed.ContainsKey(eventTurn)))break;
                    started=at; turn=eventTurn; intervals.Clear(); toolTime=0;
                    if(turn=="")pendingUsage.Remove("");
                    activeProfile=profiles.TryGetValue(turn,out var profile)?profile:null;
                    window = p.N("model_context_window", window); windowAt=at; break;
                case "item_completed":
                    if(!sameTurn || at<started)break;
                    if(p.V("item").S("type")=="AgentMessage"){
                        long count=p.N("content_token_count",p.V("item").N("content_token_count"));
                        long start=p.N("started_at_ms"),end=p.N("completed_at_ms");
                        if(count>=16 && start>0 && end-start>=200 && (messages.Count==0 || end>messages[^1].End))
                            messages.Add(new(end,end-start,count));
                    }
                    if (p.V("item").S("type") is "CommandExecution" or "McpToolCall" or "WebSearch" or "DynamicToolCall" or "ImageView") {
                        intervals.Add((p.N("started_at_ms"), p.N("completed_at_ms")));
                        toolTime = null;
                    }
                    break;
                case "task_complete":
                    if (started != null && eventTurn == turn && at>=started){
                        pendingUsage.Remove(turn,out var totals);
                        if(turn!="")completed[turn]=turns.Count;
                        turns.Add(new(turn, at, p.N("duration_ms", -1), p.N("time_to_first_token_ms", -1), Tools, totals.Output, totals.Count));
                        started = null;
                    }
                    break;
                case "turn_aborted": case "task_aborted":
                    if (sameTurn && at>=started){
                        pendingUsage.Remove(turn);
                        started=null;
                    }
                    break;
                case "token_count":
                    var info = p.V("info");
                    long size=info.N("model_context_window",-1);
                    if(sameTurn && at>=windowAt && size>=0){
                        window=size; windowAt=at;
                    }
                    var thread = Usage.Read(info.V("total_token_usage"));
                    // 新版同时写入 usage 和 count，两者不可相加。旧版仅使用递增快照。
                    if (!modern && thread.Total > total.Total && info.V("last_token_usage").ValueKind == JsonValueKind.Object){
                        var owner=eventTurn==""?currentTurn:eventTurn;
                        var context=owner==turn?activeProfile:profiles.GetValueOrDefault(owner);
                        Add(new(at,context?.Model??"",owner,"legacy-"+thread.Total,Usage.Read(info.V("last_token_usage")))
                            {HasResponse=false,Effort=context?.Effort??""},thread);
                    }
                    var limits = p.V("rate_limits");
                    if (limits.S("limit_id") is "" or "codex")
                    {
                        foreach (string name in new[] { "primary", "secondary" })
                        {
                            var item = limits.V(name);
                            if (item.V("used_percent").ValueKind != JsonValueKind.Number) continue;
                            var minutes = item.N("window_minutes");
                            var previous=minutes==300?shortQ:week;
                            if(previous?.At>at)continue;
                            var q = Quota.Next(previous, Math.Clamp(100 - item.V("used_percent").GetDouble(), 0, 100), item.N("resets_at"), minutes, at);
                            if (q.Minutes == 300) shortQ = q; if (q.Minutes == 10080) week = q;
                        }
                    }
                    break;
            }
        }
    }
    // 文件实际长度包含写到一半的行，Offset 仅表示已成功消费的完整行。
    internal readonly record struct Revision(long Length,DateTime Created,DateTime Written)
    {
        public static Revision From(FileInfo file)=>new(file.Length,file.CreationTimeUtc,file.LastWriteTimeUtc);
        public static Revision From(FileStream stream)=>new(stream.Length,
            File.GetCreationTimeUtc(stream.SafeFileHandle),File.GetLastWriteTimeUtc(stream.SafeFileHandle));
    }
    Revision? observed;
    int boundary;
    internal Ledger Poll(FileInfo? file=null,bool verify=false,ContextIndex? context=null)
    {
        if(!verify && file!=null && observed==Revision.From(file))return this;
        using var stream=new FileStream(Info.File,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1);
        return Refresh(stream,Revision.From(stream),context);
    }

    internal Ledger Refresh(Stream stream,Revision revision,ContextIndex? context=null)
    {
        // 同一路径可能被同步工具整份替换，长度甚至会增加。先核对已读部分，再决定是否续读。
        bool reset=observed is {} old && (revision.Created!=old.Created || revision.Length<old.Length ||
            revision.Length==old.Length && revision.Written!=old.Written || !MatchesBoundary(stream));
        var log=reset?new Ledger(Info):this;
        long scanned=log.observed?.Length??0;
        // 定期核对时，未增长的半行也可能已经被原地补齐。
        if(scanned==revision.Length && log.Offset<scanned)scanned=log.Offset;
        if(revision.Length>scanned){
            long through=Lines.LastComplete(stream,scanned,revision.Length);
            if(through>log.Offset){
                stream.Position=log.Offset;
                // 首次载入可跳过大段历史。追平后用量和分类共用新增行的解析结果。
                if(log==this && Offset>0 && context?.Offset==Offset && ordinal>=firstOwnRecord){
                    Offset=Lines.ReadUtf8(stream,line=>Consume(line,context),true,()=>ordinal++,through:through,includeItems:true);
                    context.Advance(Offset,ordinal);
                }else log.Read(stream,through);
                if(log.Offset!=through)throw new EndOfStreamException();
                log.boundary=Lines.Boundary(stream,through);
            }
        }
        log.observed=revision;
        return log;
    }
    internal bool MatchesBoundary(Stream stream)=>Offset==0 ||
        stream.Length>=Offset && Lines.Boundary(stream,Offset)==boundary;

    internal void Read(Stream stream,long through=long.MaxValue)
    {
        // 首条元数据确定继承边界后，只查找换行，不再拼接、解码继承的大段正文。
        Offset=Lines.ReadUtf8(stream,Consume,true,()=>ordinal++,()=>ordinal<firstOwnRecord,through);
    }
}



// 在字节层面找换行，兼容 CRLF、跨块 UTF-8 和写入中的半行。
static class Lines
{
    // 从新增字节末尾找最后一个换行。持续写入大段正文时，不反复拼接尚未写完的行。
    internal static long LastComplete(Stream stream,long start,long end)
    {
        Span<byte> buffer=stackalloc byte[4096];
        while(end>start){
            var block=buffer[..(int)Math.Min(buffer.Length,end-start)];
            end-=block.Length;
            stream.Position=end;
            stream.ReadExactly(block);
            int i=block.LastIndexOf((byte)'\n');
            if(i>=0)return end+i+1;
        }
        return 0;
    }

    // 小文件核对全文。长历史只采样开头、中间和已读末尾，不保存正文。
    internal static int Boundary(Stream stream,long end)
    {
        const int size=1024;
        Span<byte> buffer=stackalloc byte[3*size];
        if(end<=buffer.Length){
            buffer=buffer[..(int)end];
            stream.Position=0;
            stream.ReadExactly(buffer);
        }else{
            for(int i=0;i<3;i++){
                stream.Position=i==0?0:i==1?(end-size)/2:end-size;
                stream.ReadExactly(buffer.Slice(i*size,size));
            }
        }
        var hash=new HashCode();
        hash.AddBytes(buffer);
        return hash.ToHashCode();
    }

    public static long Read(Stream stream,Action<string> take,bool telemetry)=>
        ReadUtf8(stream,line=>take(Encoding.UTF8.GetString(line.Span)),telemetry);

    // 只在同步回调中使用缓冲区。历史汇总直接解析 UTF-8，不复制整行正文到 UTF-16。
    internal static long ReadUtf8(Stream stream,Action<ReadOnlyMemory<byte>> take,bool telemetry,
        Action? advance=null,Func<bool>? inherited=null,long through=long.MaxValue,bool includeItems=false)
    {
        long complete = stream.Position;
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        using var partial = new MemoryStream();
        bool skip = inherited?.Invoke() == true;
        try
        {
            int count;
            while (stream.Position<through && (count=stream.Read(buffer,0,(int)Math.Min(buffer.Length,through-stream.Position)))>0)
            {
                int start = 0;
                while (start < count)
                {
                    int end = Array.IndexOf(buffer, (byte)10, start, count - start);
                    var chunk = buffer.AsSpan(start, (end < 0 ? count : end) - start);
                    if (!skip && telemetry && !includeItems && partial.Length == 0 && chunk.Length >= 100)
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
                        if(telemetry)while(!line.IsEmpty && line.Span[0] is (byte)' ' or (byte)'\t')line=line[1..];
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
