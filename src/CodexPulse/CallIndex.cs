namespace CodexPulse;

// 每个来源独立编号。显示顺序可以因筛选、时间、分页而变，原始步号和轮号不变。
readonly record struct CallKey(string Source,int Number);
sealed record CallStep(Meta Source,int Agent,int Number,int Round,Call Call,Turn? Turn,bool Running,StepTiming? Timing)
{
    public double? Speed=>Timing?.Speed(Call.U.Body);
    public CallKey Key=>new(Source.Id,Number);
    public CallKey RoundKey=>new(Source.Id,Round);
    public string Tag=>Agent==0?"主":$"子{Agent}";
}
// Ledger 已在单个文件内去重。跨文件只过滤可核实的继承副本，显式归属始终优先。
sealed class InheritedCalls(IEnumerable<(Meta Info,Call[] Calls)> sources)
{
    readonly Dictionary<string,(Meta Info,Call[] Calls)> all=sources.ToDictionary(x=>x.Info.Id);
    readonly Dictionary<string,Dictionary<string,Call>> lookups=[];
    public bool Contains(Meta source,Call call)
    {
        if(!call.HasResponse || call.HasOwner || source.Parent=="")return false;
        string id=source.Parent;
        bool match=false;
        // 只在确有归属不明的步骤时索引祖先。环形或断开的关系不凭刷新次序判断。
        for(int left=all.Count;id!="" && all.TryGetValue(id,out var parent);left--){
            if(left==0 || id==source.Id)return false;
            if(!lookups.TryGetValue(id,out var rows)){
                rows=new(parent.Calls.Length,StringComparer.Ordinal);
                foreach(var row in parent.Calls)if(row.HasResponse)rows.TryAdd(row.Response,row);
                lookups.Add(id,rows);
            }
            if(rows.TryGetValue(call.Response,out var prior) && prior.Model==call.Model && prior.U==call.U)match=true;
            id=parent.Info.Parent;
        }
        return match;
    }
}
sealed class CallIndex
{
    public readonly Dictionary<string,string> Labels=[];
    public readonly Dictionary<string,string> Names=[];
    public readonly CallStep[] Steps;
    // 采集线程只在内容变化时替换数组和计时字典。正文、额度和最近活动不参与步骤排序。
    readonly record struct Input(Meta Info,Call[] Calls,Turn[] Turns,DateTime? Started,string ActiveTurn,bool Busy,int Agent);
    readonly Input[] inputs;
    readonly IReadOnlyDictionary<string,RequestSample>? timings;
    public static (HashSet<string> Visible,HashSet<string> Ancestors) Family(IEnumerable<Meta> catalog,string root)
    {
        var found=new HashSet<string>();
        var ancestors=new HashSet<string>();
        if(root=="")return (found,ancestors);
        var children=catalog.Where(m=>m.Parent!="").ToLookup(m=>m.Parent,m=>m.Id);
        var queue=new Queue<string>();
        found.Add(root);queue.Enqueue(root);
        while(queue.TryDequeue(out var id))
            foreach(var child in children[id])if(found.Add(child))queue.Enqueue(child);
        // 单独选中代理时只向上核对直系祖先。不能把上级或兄弟代理加进本次筛选。
        string parent=catalog.FirstOrDefault(m=>m.Id==root)?.Parent??"";
        while(parent!="" && !found.Contains(parent) && ancestors.Add(parent))
            parent=catalog.FirstOrDefault(m=>m.Id==parent)?.Parent??"";
        return (found,ancestors);
    }
    static IEnumerable<Input> Inputs(Snapshot root,Frame? frame)
    {
        var all=frame?.All??[root];
        var (ids,ancestors)=Family(all.Select(x=>x.Info),root.Info.Id);
        if(ancestors.Count>0){
            foreach(var s in all.Where(x=>ancestors.Contains(x.Info.Id)).OrderBy(x=>x.Info.Id,StringComparer.Ordinal))
                yield return new(s.Info,s.Calls,[],null,"",false,-1);
        }
        int agent=0;
        foreach(var s in all.Where(x=>ids.Contains(x.Info.Id) && x.Info.Id!=root.Info.Id)
            .DistinctBy(x=>x.Info.Id).OrderBy(x=>x.Info.Id,StringComparer.Ordinal).Prepend(root))
            yield return new(s.Info,s.Calls,s.Turns,s.Started,s.ActiveTurn,s.Busy,agent++);
    }
    public bool Matches(Snapshot root,Frame? frame)=>
        ReferenceEquals(timings,frame?.Timings) && Inputs(root,frame).SequenceEqual(inputs);
    public CallIndex(Snapshot root,Frame? frame)
    {
        inputs=Inputs(root,frame).ToArray();
        timings=frame?.Timings;
        var steps=new List<CallStep>();
        var inherited=new InheritedCalls(inputs.Select(x=>(x.Info,x.Calls)));
        var unowned=new Dictionary<string,int>(StringComparer.Ordinal);
        foreach(var s in inputs){
            int agent=s.Agent;
            if(agent<0){
                // 祖先步骤不显示，但仍能排除同一条无归属计时被当前代理误用。
                if(timings is {Count:>0})foreach(var c in s.Calls)
                    if(c.CanMatchTiming && timings.GetValueOrDefault(c.Response) is {Owner:""} candidate &&
                        candidate.For(s.Info.Id,c)!=null)unowned[c.Response]=-1;
                continue;
            }
            Labels.Add(s.Info.Id,agent==0?(s.Info.Parent==""?"主会话":"当前代理"):$"子{agent}");
            Names.Add(s.Info.Id,s.Info.Name);
            var turns=new Dictionary<string,Turn>();
            foreach(var t in s.Turns)if(t.Id!="")turns[t.Id]=t;
            var numbers=new Dictionary<string,int>();
            int ordinal=0;
            bool busy=s.Busy;
            for(int i=0;i<s.Calls.Length;i++){
                var c=s.Calls[i];
                if(inherited.Contains(s.Info,c))continue;
                // 没有轮次标识的旧记录不能并成同一轮。
                if(c.Turn=="" || !numbers.TryGetValue(c.Turn,out int round)){
                    round=++ordinal;
                    if(c.Turn!="")numbers.Add(c.Turn,round);
                }
                var turn=turns.GetValueOrDefault(c.Turn);
                bool running=turn==null && busy && c.At>=s.Started &&
                    (s.ActiveTurn=="" || c.Turn=="" || c.Turn==s.ActiveTurn);
                var sample=c.CanMatchTiming?timings?.GetValueOrDefault(c.Response):null;
                var timing=sample?.For(s.Info.Id,c);
                // 一条无会话标识的计时不能同时给两个独立请求测速。
                if(timing!=null && sample is {Owner:""} && !unowned.TryAdd(c.Response,steps.Count)){
                    int prior=unowned[c.Response];
                    if(prior>=0)steps[prior]=steps[prior] with{Timing=null};
                    timing=null;
                }
                steps.Add(new(s.Info,s.Agent,i+1,round,c,turn,running,timing));
            }
        }
        Steps=steps.OrderByDescending(x=>x.Call.At).ThenBy(x=>x.Agent).ThenByDescending(x=>x.Number).ToArray();
    }
}

// 仅汇总通过筛选的原始记录。命中率按输入量加权，费用先按单步计价再相加。
sealed class CallTotals
{
    public readonly int Count;
    public readonly UsageCost Cost;
    public readonly Usage Usage;
    public long? Input=>Usage.KnownInput;
    public long? Output=>Usage.KnownOutput;
    public long? Cached=>Usage.CacheKnown?Usage.Cached:null;
    public long? Thought=>Usage.Reasoning;
    public long? Body=>Usage.Body;
    public long Tokens=>Usage.Total;
    public double Hit=>Usage.Hit;
    public string Dollars=>Cost.CallDollars+(Cost.Partial?"*":"");
    public CallTotals(IEnumerable<CallStep> steps)
    {
        var sum=new Usage.Accumulator();
        foreach(var step in steps){
            Count++;
            sum.Add(step.Call.U);
            Cost+=UsageCost.ForCall(step.Call);
        }
        Usage=sum.Value;
    }
}
