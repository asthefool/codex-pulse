using System.Text.RegularExpressions;
namespace CodexPulse;

// 只保留当前会话的分类计数。按 usage 边界发布，工具刚返回但还未送入下一次请求的内容不提前计入。
sealed record Composition(string Response,long[] Counts)
{
    public static readonly string[] Names=["工具结果","模型回复","系统提示词（可见）","用户消息","工具调用","工具定义","环境与规则","压缩摘要"];
    static readonly string[] Colors=["#19AE9C","#397ADC","#6E8AB6","#8151F3","#F57820","#BB4AD7","#22AA65","#F0A21B"];
    public IEnumerable<(string name,long count,string tint)> Parts(long used,long window){
        long sum=Counts.Sum(),total=0;
        double scale=sum>used && sum>0?(double)used/sum:1;
        foreach(var i in Enumerable.Range(0,Counts.Length).OrderByDescending(i=>Counts[i])){
            long count=(long)Math.Floor(Counts[i]*scale);
            if(count==0 && i>=4)continue;
            total+=count;yield return (Names[i],count,Colors[i]);
        }
        yield return ("其他 / 无法归类",Math.Max(0,used-total),"#939BA7");
        yield return ("剩余可用",Math.Max(0,window-used),UI.Dark?"#515459":"#D2D4D8");
    }
}
sealed class ContextIndex(Meta meta)
{
    public readonly Meta Info=meta;
    public long Offset;
    long baseline,ordinal,firstOwnRecord;
    readonly long[] counts=new long[Composition.Names.Length];
    public Composition? Result;
    DateTime skipUntil;
    void Text(int group,string text){
        if(text.Length==0)return;
        if(group==3 && (text.StartsWith("<environment_context>") || text.StartsWith("# AGENTS.md") || text.StartsWith("<permissions instructions>") || text.StartsWith("<app-context>")))group=6;
        // 限制长串分词的递归深度，二进制图片和密文不作为文本计算。
        int n=0;
        for(int i=0;i<text.Length;i+=16384)n+=Bpe.Count(text.Substring(i,Math.Min(16384,text.Length-i)));
        counts[group]+=n;
    }
    void Content(int group,JsonElement content){
        if(content.ValueKind==JsonValueKind.String)Text(group,content.GetString()!);
        else if(content.ValueKind==JsonValueKind.Array){
            foreach(var part in content.EnumerateArray())if(part.S("type") is "input_text" or "output_text" or "text")Text(group,part.S("text"));
        }else if(content.ValueKind==JsonValueKind.Object)Text(group,content.S("content"));
    }
    void Item(JsonElement p){
        switch(p.S("type")){
            case "message":
                int group=p.S("role") switch{"assistant"=>1,"system" or "developer"=>2,"user"=>3,"tool"=>0,_=>-1};
                if(group>=0)Content(group,p.V("content"));
                break;
            case "function_call_output":case "custom_tool_call_output":case "local_shell_call_output":
                Content(0,p.V("output"));break;
            case "function_call":case "custom_tool_call":
                Text(4,p.S("name"));Text(4,p.S("arguments"));Text(4,p.S("input"));break;
            case "additional_tools":
                if(p.V("tools").ValueKind==JsonValueKind.Array)Text(5,p.V("tools").GetRawText());break;
            case "compaction":Text(7,p.S("text"));break;
        }
    }
    internal void Consume(string line){
        Consume(System.Text.Encoding.UTF8.GetBytes(line),null);
        ordinal++;
    }
    void Consume(ReadOnlyMemory<byte> line,string? target){
        try{
            using var doc=JsonDocument.Parse(line);
            Observe(doc.RootElement,target,ordinal);
        }catch(JsonException){}
    }
    // 续读时可直接接收用量解析器的同一行。只在同步调用内使用 JsonElement。
    internal void Observe(JsonElement r,string? target,long row){
        try{
            var p=r.V("payload");
            var kind=r.S("type");
            if(kind=="session_meta"){
                if(row==0 && p.S("id")==Info.Id)firstOwnRecord=p.N("subagent_history_start_ordinal");
                Text(2,p.V("base_instructions").S("text"));baseline=counts[2];return;
            }
            if(skipUntil!=default){
                if(kind!="compacted" || !r.V("timestamp").TryGetDateTimeOffset(out var stamp) || stamp.LocalDateTime<skipUntil)return;
                skipUntil=default;
            }
            switch(kind){
                case "compacted":
                    Array.Clear(counts);counts[2]=baseline;Result=null;
                    if(p.V("replacement_history").ValueKind==JsonValueKind.Array){
                        foreach(var item in p.V("replacement_history").EnumerateArray())Item(item);
                    }else Text(7,p.S("message"));
                    break;
                case "response_item":Item(p);break;
                case "token_usage_record":
                    // 继承的正文仍占上下文，继承的用量记录不能作为本轮分类的截止位置。
                    if(row<firstOwnRecord)return;
                    if(p.S("thread_id")!="" && p.S("thread_id")!=Info.Id)return;
                    string id=p.S("response_id");
                    if(id=="")id=Call.LocalKey(row);
                    if((target==null || id==target) && Result?.Response!=id)
                        Result=new(id,(long[])counts.Clone());
                    break;
                case "event_msg" when p.S("type")=="thread_rolled_back":
                    Array.Clear(counts);counts[2]=baseline;Result=null;break;
            }
        }catch(Exception e) when(e is JsonException or InvalidOperationException or RegexMatchTimeoutException){}
    }
    internal void Advance(long offset,long nextRow){Offset=offset;ordinal=nextRow;}
    internal Composition? Match(Snapshot s)=>Result is {} result && result.Response==s.Latest?.Response &&
        result.Counts.Sum()>0?result:null;
    public Composition? Read(Snapshot s,Ledger source){
        if(s.Latest==null)return null;
        using var file=new FileStream(Info.File,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1);
        if(!source.MatchesBoundary(file))throw new IOException("会话文件已更换");
        return Read(file,s,source.Offset);
    }
    internal Composition? Read(Stream file,Snapshot s,long through){
        if(s.Latest is not {} latest)return null;
        if(Offset==0)skipUntil=s.Compacts.LastOrDefault()?.At??default;
        file.Position=Offset;
        // 分类与用量共用同一帧的文件边界。旧轮补写或下一帧的新响应不能覆盖当前分类。
        Offset=Lines.ReadUtf8(file,line=>Consume(line,latest.Response),false,()=>ordinal++,through:through);
        return Match(s);
    }
}
