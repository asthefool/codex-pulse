using System.Text;
namespace CodexPulse;

// 延迟从请求开始计。与 codex-lb 的 TPS 一致，只用非推理输出和首字后的时长。
readonly record struct StepTiming(long Duration,long? First)
{
    public long? OutputTime=>Duration-First;
    public double? Speed(long? body)=>body>0 && OutputTime>0?1000d*body/OutputTime:null;
}

sealed record RequestSample(string Session,string Conversation,string Model,long Input,long Output,long Duration,long? First)
{
    public string Owner=>Conversation.Length>0?Conversation:Session;
    public StepTiming? For(string source,Call call)
    {
        // 响应 ID 已精确匹配。会话、模型及用量用于剔除继承历史、重放和错误关联。
        if(Owner.Length>0 && Owner!=source)return null;
        if(Model.Length>0 && call.Profile.Model.Length>0 &&
            !Model.Equals(call.Profile.Model,StringComparison.OrdinalIgnoreCase))return null;
        if(!call.CanMatchTiming || Input!=call.U.Input || Output!=call.U.Output || Duration<=0)return null;
        return new(Duration,First>=0 && First<=Duration?First:null);
    }
}

// 只在采集线程访问可选的本地计时库。只缓存选中任务的匹配项，不写文件。
sealed class RequestTimings
{
    static readonly string DefaultPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".codex-lb","store.db");
    readonly string path;
    public RequestTimings(string? database=null)=>path=database??DefaultPath;
    Dictionary<string,RequestSample> samples=[];
    Call[][] previous=[];
    (long Db,long Wal) stamp;
    long refresh;

    public IReadOnlyDictionary<string,RequestSample> Read(IEnumerable<Snapshot> selected)
    {
        var calls=selected.Select(s=>s.Calls).ToArray();
        long now=Environment.TickCount64;
        (long,long) current;
        try{current=(File.GetLastWriteTimeUtc(path).Ticks,File.GetLastWriteTimeUtc(path+"-wal").Ticks);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return samples;}
        if(now<refresh && stamp==current && previous.SequenceEqual(calls))return samples;
        var ids=calls.SelectMany(a=>a).Where(c=>c.CanMatchTiming).Select(c=>c.Response)
            .Where(id=>id.Length is >0 and <=256 && !id.Contains('\0'))
            .Distinct(StringComparer.Ordinal).ToArray();
        Dictionary<string,RequestSample>? next=ids.Length>0 && File.Exists(path)?Catalog.ReadTimings(path,ids):[];
        // 被占用时保留同一批已核对的读数，稍后再试。不让可选数据源阻断主会话。
        // 写入中的文件在 Windows 上不一定立即改变修改时间，新步骤缺计时时短暂加快复查。
        bool waiting=next==null || calls.Any(a=>a.LastOrDefault() is {CanMatchTiming:true} c && c.At>DateTime.Now.AddSeconds(-15) &&
            next.GetValueOrDefault(c.Response)?.First==null);
        refresh=now+(waiting?2000:15000);
        stamp=current;previous=calls;
        if(next!=null && (next.Count!=samples.Count || next.Any(p=>samples.GetValueOrDefault(p.Key)!=p.Value)))
            samples=next;
        return samples;
    }
}

static partial class Catalog
{
    [DllImport("winsqlite3",CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_bind_text(nint stmt,int index,byte[] value,int size,nint destructor);
    [DllImport("winsqlite3",CallingConvention=CallingConvention.Cdecl)]
    static extern long sqlite3_column_int64(nint stmt,int col);
    [DllImport("winsqlite3",CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_column_type(nint stmt,int col);
    [DllImport("winsqlite3",CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_limit(nint db,int category,int value);

    internal static Dictionary<string,RequestSample>? ReadTimings(string path,string[] ids)
    {
        var result=new Dictionary<string,RequestSample>(StringComparer.Ordinal);
        var ambiguous=new HashSet<string>(StringComparer.Ordinal);
        int rc=sqlite3_open_v2(Encoding.UTF8.GetBytes(path+"\0"),out var db,1,0);
        try{
            if(rc!=0)return null;
            // 有些计时库没有 request_id 索引，每批都要再扫一次日志。只查询当前连接的参数上限。
            const int variableNumber=9;
            int limit=sqlite3_limit(db,variableNumber,-1);
            if(limit<=0)return null;
            foreach(var batch in ids.Chunk(limit)){
                string query="SELECT request_id,session_id,conversation_id,model,input_tokens,output_tokens,"+
                    "latency_ms,latency_first_token_ms FROM request_logs WHERE status='success' AND deleted_at IS NULL "+
                    "AND request_kind='normal' AND request_id IN ("+string.Join(',',Enumerable.Repeat("?",batch.Length))+")";
                if(sqlite3_prepare_v2(db,Encoding.UTF8.GetBytes(query+"\0"),-1,out var stmt,0)!=0)return null;
                try{
                    for(int i=0;i<batch.Length;i++){
                        byte[] value=Encoding.UTF8.GetBytes(batch[i]);
                        if(sqlite3_bind_text(stmt,i+1,value,value.Length,-1)!=0)return null;
                    }
                    string Text(int i)=>Marshal.PtrToStringUTF8(sqlite3_column_text(stmt,i))??"";
                    long? Number(int i)=>sqlite3_column_type(stmt,i)==1?sqlite3_column_int64(stmt,i):null;
                    while((rc=sqlite3_step(stmt))==100){
                        string id=Text(0);
                        if(!result.TryAdd(id,new(Text(1),Text(2),Text(3),Number(4)??-1,Number(5)??-1,
                            Number(6)??-1,Number(7))))ambiguous.Add(id);
                    }
                    if(rc!=101)return null;
                }finally{sqlite3_finalize(stmt);}
            }
            foreach(var id in ambiguous)result.Remove(id);
            return result;
        }finally{if(db!=0)sqlite3_close(db);}
    }
}
