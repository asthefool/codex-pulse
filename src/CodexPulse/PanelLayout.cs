namespace CodexPulse;

// 页面读取和结构编辑共用同一份目录。持久化使用稳定标识，显示名称可独立修改。
sealed record LayoutGroup(int Page, string Title, (string Key,string Label)[] Items, bool Optional=false)
{
    public string Label(string key)=>Items.First(x=>x.Key==key).Label;
}

sealed class PanelLayout
{
    internal static readonly Dictionary<string,LayoutGroup> Catalog=new(){
        ["overview"]=new(0,"概览模块",[("metrics","指标卡"),("trace","速度曲线"),("context","上下文窗口"),
            ("quota","剩余额度"),("session","会话累计"),("turn","上一轮")]),
        ["metrics"]=new(0,"指标卡",[("speed","输出速度"),("ttft","上轮首字"),("avg","会话均速"),("cost","最近一步估价"),
            ("turn","轮均速度"),("hit","会话缓存命中率"),("tokens","会话用量")]),
        ["context"]=new(0,"上下文窗口",[("legend","显示分类明细")],true),
        ["quota"]=new(0,"剩余额度",[("reset","显示重置时间")],true),
        ["steps"]=new(1,"按步查看",[("speed","速度"),("ttft","首字"),("input","输入"),("thought","思考"),
            ("body","正文"),("cache","缓存"),("cost","费用")]),
        ["rounds"]=new(1,"按轮查看",[("count","步数"),("duration","耗时"),("input","输入"),("thought","思考"),
            ("body","正文"),("cache","缓存"),("cost","费用")]),
        ["summary"]=new(1,"总汇总",[("count","调用"),("input","输入"),("thought","思考"),("body","正文"),
            ("cost","费用"),("share","占比")]),
        ["usage"]=new(2,"统计模块",[("totals","用量概况"),("trend","用量趋势"),("rank","用量排行"),
            ("heat","每小时用量"),("performance","模型表现")]),
        ["headline"]=new(2,"概况指标",[("total","总 Token"),("cost","预估费用"),("hit","缓存命中率")]),
        ["distribution"]=new(2,"用量构成",[("numbers","显示分类用量"),("bar","显示占比条")],true),
        ["sessions"]=new(3,"会话模块",[("current","当前会话"),("list","会话列表")]),
        ["sessionFields"]=new(3,"会话信息",[("role","项目或所属会话"),("status","会话状态"),("tokens","Token 用量"),
            ("model","模型与思考档位"),("time","更新时间")],true),
        ["hover"]=new(4,"综合悬浮窗",[("hero","输出速度与曲线"),("metrics","首字与均速"),("context","上下文窗口"),("quota","剩余额度")]),
        ["tips"]=new(4,"单项悬浮窗",[("speed","显示速度曲线"),("ttft","显示首字曲线"),("legend","显示上下文分类")],true)
    };

    // 仅保存偏离默认值的分组。编辑总是替换快照，避免后台写入时与下次拖动共享可变集合。
    public Dictionary<string,string[]> Groups {get;init;}=[];
    public Dictionary<string,int> Widths {get;init;}=[];
    static string[] Default(string group)=>Catalog[group].Items.Take(group=="metrics"?4:int.MaxValue).Select(x=>x.Key).ToArray();
    public string[] Visible(string group)=>Groups.TryGetValue(group,out var items)?[..items]:Default(group);
    public bool Shows(string group,string key)=>Visible(group).Contains(key);
    public int Span(string key)=>Widths.GetValueOrDefault(key,3);

    internal static bool Valid(string group,string[] items)=>group switch {
        "sessions"=>items.Contains("list"),
        // 无计时的任务会自动收起速度和首字列。
        "steps"=>items.Any(x=>x is not ("speed" or "ttft")),
        _=>items.Length>0 || Catalog[group].Optional
    };

    public PanelLayout With(string group,string[] order)
    {
        var allowed=Catalog[group].Items;
        var items=order.Where(key=>allowed.Any(x=>x.Key==key)).Distinct().ToArray();
        if(!Valid(group,items))return this;
        var next=new Dictionary<string,string[]>(Groups);
        if(items.SequenceEqual(Default(group)))next.Remove(group);
        else next[group]=items;
        return new(){Groups=next,Widths=Widths};
    }

    public PanelLayout WithSpan(string key,int span)
    {
        if(!Catalog["metrics"].Items.Any(x=>x.Key==key) || span is not (3 or 4 or 6 or 12))return this;
        var next=new Dictionary<string,int>(Widths);
        if(span==3)next.Remove(key);
        else next[key]=span;
        return new(){Groups=Groups,Widths=next};
    }

    internal static PanelLayout Normalize(PanelLayout? layout)
    {
        var result=new PanelLayout();
        foreach(var (key,group) in Catalog){
            if(layout?.Groups?.GetValueOrDefault(key) is {} items)result=result.With(key,items);
            if(key=="metrics")
                foreach(var (id,_) in group.Items)
                    if(layout?.Widths?.GetValueOrDefault(id) is 4 or 6 or 12)result=result.WithSpan(id,layout.Widths[id]);
        }
        return result;
    }

    internal bool SamePage(PanelLayout other,int page)=>
        (page!=0 || Widths.Count==other.Widths.Count && Widths.All(x=>other.Span(x.Key)==x.Value)) &&
        Catalog.Where(x=>x.Value.Page==page).All(x=>Visible(x.Key).SequenceEqual(other.Visible(x.Key)));

    internal PanelLayout Reset(int page)=>new(){
        Groups=Groups.Where(x=>Catalog[x.Key].Page!=page).ToDictionary(),
        Widths=page==0?[]:Widths
    };

    internal static readonly PanelLayout Compact=new PanelLayout()
        .With("overview",["metrics","context","quota"])
        .With("context",[]).With("usage",["totals","trend","rank"])
        .With("steps",["speed","ttft","input","cache","cost"])
        .With("rounds",["count","duration","input","cost"])
        .With("summary",["count","input","cost","share"])
        .With("sessionFields",["status","tokens","time"])
        .With("hover",["hero","context"]).With("tips",["speed","ttft"]);
}

sealed record LayoutPreset(PanelLayout Layout,string[] Slots)
{
    internal bool Matches(Preferences prefs)=>Slots.SequenceEqual(prefs.Slots) &&
        (Layout==prefs.Layout || Enumerable.Range(0,5).All(i=>Layout.SamePage(prefs.Layout,i)));
}
