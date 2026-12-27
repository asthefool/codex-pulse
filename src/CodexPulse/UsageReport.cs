namespace CodexPulse;

// 只读快照上的汇总，不持有 WPF 对象。排行、热力图和趋势使用完全相同的去重结果。
sealed class UsageReport
{
    internal readonly DateTime Since;
    internal readonly int Days;
    internal readonly int Count;
    internal readonly Usage Tokens;
    internal readonly UsageCost Cost;
    internal readonly UsageBucket[] Buckets;
    internal readonly long[][] Hours;
    internal readonly long Peak;
    internal readonly Performance[] Models;
    internal readonly record struct Performance(ModelProfile Profile,int Count,double Speed,long Median);
    internal readonly record struct Rank(string Name,long Tokens,int Calls,UsageCost Cost);
    internal readonly Rank[][] Ranks;
    readonly Frame source;
    readonly DateTime at;
    DateTime next=DateTime.MaxValue;
    internal bool Expired(DateTime now)=>now.Date!=at.Date || now.Hour!=at.Hour || now<at || now>=next;

    // 正文、额度和逐步耗时不会改变统计。轮次补写、改名、重排、跨小时和未来记录到点都要重算。
    internal bool Matches(Frame frame,int days,DateTime now)
    {
        if(days!=Days || Expired(now))return false;
        if(ReferenceEquals(frame,source))return true;
        if(source.All.Length!=frame.All.Length || source.Indexed!=frame.Indexed ||
           source.MissingFiles!=frame.MissingFiles || source.HistoryReady!=frame.HistoryReady)return false;
        for(int i=0;i<source.All.Length;i++){
            var a=source.All[i];
            var b=frame.All[i];
            if(a.Calls!=b.Calls || a.Turns!=b.Turns || a.Skipped!=b.Skipped || a.Info!=b.Info)return false;
        }
        return true;
    }

    internal UsageReport(Frame frame,int days,DateTime now)
    {
        source=frame;
        at=now;
        Days=days;
        Since=now.Date.AddDays(1-days);
        Hours=new long[days][];
        for(int i=0;i<days;i++)Hours[i]=new long[24];
        Peak=1;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        var calls=new List<Call>();
        var samples=new Dictionary<ModelProfile,List<Turn>>();
        var profiles=new Dictionary<ModelProfile,Rank>();
        var models=new Dictionary<string,Rank>();
        var projects=new Dictionary<string,Rank>();
        var sessions=new Dictionary<string,Rank>();
        static Rank Add(Rank old,string name,long tokens,UsageCost price)=>
            new(old.Name??name,old.Tokens+tokens,old.Calls+1,
                new(old.Cost.Usd+price.Usd,old.Cost.Priced+price.Priced,old.Cost.Missing+price.Missing));
        foreach(var s in frame.All){
            var info=s.Info;
            // 轮均速度仍按整轮计算。跨日轮次必须核对其全部步骤的模型，不能只看今天的部分。
            Dictionary<string,ModelProfile?>? turns=null;
            foreach(var t in s.Turns){
                if(t.At>now){if(t.At<next)next=t.At;continue;}
                if(t.At>=Since && t.Duration>0)(turns??=[]).TryAdd(t.Id,null);
            }
            foreach(var c in s.Calls){
                var profile=c.Profile;
                if(turns!=null && turns.TryGetValue(c.Turn,out var previous)){
                    if(previous==null)turns[c.Turn]=profile;
                    else if(previous!=profile)turns.Remove(c.Turn);
                }
                if(c.At>now){if(c.At<next)next=c.At;continue;}
                if(c.At<Since)continue;
                string id=c.Response.StartsWith("legacy-",StringComparison.Ordinal)?c.At.Ticks.ToString()+c.Response:c.Response;
                if(!seen.Add(id))continue;
                calls.Add(c);
                long tokens=c.U.Total;
                var total=Hours[(c.At.Date-Since).Days][c.At.Hour]+=tokens;
                Peak=Math.Max(Peak,total);
                var price=UsageCost.ForCall(c);
                Cost=new(Cost.Usd+price.Usd,Cost.Priced+price.Priced,Cost.Missing+price.Missing);
                profiles.TryGetValue(profile,out var rank);
                profiles[profile]=Add(rank,rank.Name??UI.ProfileName(profile),tokens,price);
                models.TryGetValue(profile.Model,out rank);
                models[profile.Model]=Add(rank,rank.Name??UI.ModelName(profile.Model),tokens,price);
                projects[info.Project]=Add(projects.GetValueOrDefault(info.Project),info.Project,tokens,price);
                sessions[info.Id]=Add(sessions.GetValueOrDefault(info.Id),info.Name,tokens,price);
            }
            if(turns==null)continue;
            foreach(var t in s.Turns){
                if(t.At<Since || t.At>now || t.Duration<=0 || turns.GetValueOrDefault(t.Id) is not {} profile)continue;
                if(!samples.TryGetValue(profile,out var list))samples[profile]=list=[];
                list.Add(t);
            }
        }
        Count=calls.Count;
        Tokens=Usage.Sum(calls.Select(c=>c.U));
        Buckets=UsageBucket.Build(calls,Since,days,now);
        Ranks=[models.Values.ToArray(),profiles.Values.ToArray(),projects.Values.ToArray(),sessions.Values.ToArray()];
        Models=samples.OrderByDescending(g=>g.Value.Count).Select(g=>{
            var times=g.Value.Where(t=>t.Ttft>=0).Select(t=>t.Ttft).Order().ToArray();
            long median=times.Length==0?-1:(times[times.Length/2]+times[(times.Length-1)/2])/2;
            return new Performance(g.Key,g.Value.Count,1000d*g.Value.Sum(t=>t.Output)/g.Value.Sum(t=>t.Duration),median);
        }).ToArray();
    }
}
