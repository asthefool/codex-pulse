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
sealed class CallIndex
{
    public readonly Dictionary<string,string> Labels=[];
    public readonly Dictionary<string,string> Names=[];
    public readonly CallStep[] Steps;
    // 采集线程只在内容变化时替换数组和计时字典。正文、额度和最近活动不参与步骤排序。
    readonly record struct Input(Meta Info,Call[] Calls,Turn[] Turns,DateTime? Started,bool Busy);
    readonly Input[] inputs;
    readonly IReadOnlyDictionary<string,RequestSample>? timings;
    public static HashSet<string> Family(IEnumerable<Meta> catalog,string root)
    {
        var found=new HashSet<string>();
        if(root=="")return found;
        var children=catalog.Where(m=>m.Parent!="").ToLookup(m=>m.Parent,m=>m.Id);
        var queue=new Queue<string>();
        found.Add(root);queue.Enqueue(root);
        while(queue.TryDequeue(out var id))
            foreach(var child in children[id])if(found.Add(child))queue.Enqueue(child);
        return found;
    }
    static IEnumerable<Input> Inputs(Snapshot root,Frame? frame)
    {
        var all=frame?.All??[root];
        var ids=Family(all.Select(x=>x.Info),root.Info.Id);
        return all.Where(x=>ids.Contains(x.Info.Id) && x.Info.Id!=root.Info.Id)
            .DistinctBy(x=>x.Info.Id).OrderBy(x=>x.Info.Id,StringComparer.Ordinal).Prepend(root)
            .Select(s=>new Input(s.Info,s.Calls,s.Turns,s.Started,s.Busy));
    }
    public bool Matches(Snapshot root,Frame? frame)=>
        ReferenceEquals(timings,frame?.Timings) && Inputs(root,frame).SequenceEqual(inputs);
    public CallIndex(Snapshot root,Frame? frame)
    {
        inputs=Inputs(root,frame).ToArray();
        timings=frame?.Timings;
        var steps=new List<CallStep>();
        foreach(var s in inputs){
            int agent=Labels.Count;
            Labels.Add(s.Info.Id,agent==0?(s.Info.Parent==""?"主会话":"当前代理"):$"子{agent}");
            Names.Add(s.Info.Id,s.Info.Name);
            var turns=new Dictionary<string,Turn>();
            foreach(var t in s.Turns)if(t.Id!="")turns[t.Id]=t;
            var numbers=new Dictionary<string,int>();
            int ordinal=0;
            bool busy=s.Busy;
            for(int i=0;i<s.Calls.Length;i++){
                var c=s.Calls[i];
                // 没有轮次标识的旧记录不能并成同一轮。
                if(c.Turn=="" || !numbers.TryGetValue(c.Turn,out int round)){
                    round=++ordinal;
                    if(c.Turn!="")numbers.Add(c.Turn,round);
                }
                var turn=turns.GetValueOrDefault(c.Turn);
                bool running=turn==null && busy && c.At>=s.Started;
                var timing=timings?.GetValueOrDefault(c.Response)?.For(s.Info.Id,c);
                steps.Add(new(s.Info,agent,i+1,round,c,turn,running,timing));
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
    public readonly long Input,Cached,Output;
    public readonly long? Thought=0;
    public long? Body=>Output-Thought;
    public long Tokens=>Input+Output;
    public readonly bool HasCache=true;
    public double Hit=>HasCache && Input>0?100d*Cached/Input:-1;
    public string Dollars=>Cost.CallDollars+(Cost.Partial?"*":"");
    public CallTotals(IEnumerable<CallStep> steps)
    {
        foreach(var step in steps){
            var u=step.Call.U;
            Count++;
            Input+=u.Input;Cached+=u.Cached;Output+=u.Output;Thought+=u.Reasoning;
            if(!u.CacheKnown)HasCache=false;
            var price=UsageCost.ForCall(step.Call);
            Cost=new(Cost.Usd+price.Usd,Cost.Priced+price.Priced,Cost.Missing+price.Missing);
        }
    }
}
