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
    internal readonly int[][] MissingByHour;
    internal readonly long Peak;
    internal readonly Performance[] Models;
    internal readonly record struct Performance(ModelProfile Profile,int Count,double Speed,long Median);
    internal readonly record struct Rank(string Name,long Tokens,int Calls,UsageCost Cost,int MissingTotals)
    {
        public Rank Add(Usage u,UsageCost cost)=>new(Name,Tokens+u.Total,Calls+1,Cost+cost,MissingTotals+u.MissingTotals);
        public Rank Merge(Rank other)=>new(Name,Tokens+other.Tokens,Calls+other.Calls,Cost+other.Cost,MissingTotals+other.MissingTotals);
    }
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
        MissingByHour=new int[days][];
        for(int i=0;i<days;i++){Hours[i]=new long[24];MissingByHour[i]=new int[24];}
        var buckets=Enumerable.Range(0,days==1?now.Hour+1:days)
            .Select(i=>new UsageBucket.Builder(days==1?Since.AddHours(i):Since.AddDays(i))).ToArray();
        Peak=1;
        var inherited=new InheritedCalls(frame.All.Select(s=>(s.Info,s.Calls)));
        var usage=new Usage.Accumulator();
        var samples=new Dictionary<ModelProfile,List<Turn>>();
        var profiles=new Dictionary<ModelProfile,Rank>();
        var models=new Dictionary<string,Rank>();
        var projects=new Dictionary<string,Rank>();
        var sessions=new List<Rank>();
        foreach(var s in frame.All){
            var info=s.Info;
            var session=new Rank(info.Name,0,0,default,0);
            // 轮均速度仍按整轮计算。跨日轮次必须核对其全部步骤的模型，不能只看今天的部分。
            Dictionary<string,ModelProfile?>? turns=null;
            foreach(var t in s.Turns){
                if(t.At>now){if(t.At<next)next=t.At;continue;}
                if(t.At>=Since && t.Duration>0 && t.Id!="")(turns??=[]).TryAdd(t.Id,null);
            }
            foreach(var c in s.Calls){
                // 核对时查看祖先的完整历史，避免今天重放的旧记录再次入账。
                bool included=c.At>=Since && c.At<=now;
                if(c.At>now && c.At<next)next=c.At;
                if(!included && turns==null)continue;
                if(inherited.Contains(info,c)){
                    turns?.Remove(c.Turn);
                    continue;
                }
                var profile=c.Profile;
                if(turns!=null && turns.TryGetValue(c.Turn,out var previous)){
                    if(c.At>now || previous!=null && previous!=profile)turns.Remove(c.Turn);
                    else if(previous==null)turns[c.Turn]=profile;
                }
                if(!included)continue;
                // 每个响应只计价一次，同时更新当前时段、热力图、档位和会话。
                int day=(c.At.Date-Since).Days,hour=c.At.Hour;
                var total=Hours[day][hour]+=c.U.Total;
                MissingByHour[day][hour]+=c.U.MissingTotals;
                Peak=Math.Max(Peak,total);
                var price=UsageCost.ForCall(c);
                buckets[days==1?hour:day].Add(profile,c.U,price);
                usage.Add(c.U);
                session=session.Add(c.U,price);
                ref var rank=ref CollectionsMarshal.GetValueRefOrAddDefault(profiles,profile,out bool exists);
                if(!exists)rank=new(UI.ProfileName(profile),0,0,default,0);
                rank=rank.Add(c.U,price);
            }
            if(session.Calls>0){
                Count+=session.Calls;
                Cost+=session.Cost;
                sessions.Add(session);
                if(!projects.TryGetValue(info.Project,out var project))project=new(info.Project,0,0,default,0);
                projects[info.Project]=project.Merge(session);
            }
            if(turns==null)continue;
            foreach(var t in s.Turns){
                if(t.At<Since || t.At>now || t.Duration<=0 || turns.GetValueOrDefault(t.Id) is not {} profile)continue;
                if(!samples.TryGetValue(profile,out var list))samples[profile]=list=[];
                list.Add(t);
            }
        }
        foreach(var (profile,rank) in profiles){
            if(!models.TryGetValue(profile.Model,out var model))model=new(UI.ModelName(profile.Model),0,0,default,0);
            models[profile.Model]=model.Merge(rank);
        }
        Tokens=usage.Value;
        Buckets=Array.ConvertAll(buckets,b=>b.Finish());
        Ranks=[models.Values.ToArray(),profiles.Values.ToArray(),projects.Values.ToArray(),sessions.ToArray()];
        Models=samples.OrderByDescending(g=>g.Value.Count).Select(g=>{
            var times=g.Value.Where(t=>t.Ttft>=0).Select(t=>t.Ttft).Order().ToArray();
            long median=times.Length==0?-1:(times[times.Length/2]+times[(times.Length-1)/2])/2;
            return new Performance(g.Key,g.Value.Count,Turn.AverageSpeed(g.Value),median);
        }).ToArray();
    }
}
