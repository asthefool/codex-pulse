using Tone = CodexPulse.StatusStrip.Tone;
using Shade = CodexPulse.CallTable.Shade;
namespace CodexPulse;
static class Check
{
    static void Require(bool ok, string name) { if (!ok) throw new InvalidOperationException("验证失败 · " + name); }
    static void UsageRegression()
    {
        var day = new DateTime(2026, 1, 1);
        var calls = Enumerable.Range(1,4).Select(i =>
            new Call(day.AddHours(2), $"model-{i}", "test", $"response-{i}",
                new Usage(90*i, 60*i, 10*i, 3*i, 100*i))).ToArray();
        var bins = UsageBucket.Build(calls,day,1,day.AddHours(3));
        Require(bins.Length==4 && bins[0].Count==0 && bins[2].Count==4 &&
            bins[2].Tokens==new Usage(900,600,100,30,1000), "按小时汇总及空时段");
        Require(bins[2].Models.Length==3 && bins[2].Models[0].Name=="model-4 (未记录)" &&
            bins[2].Models.Sum(m=>m.Total)==1000, "模型占比合并尾项");
        var weekly=UsageBucket.Build(calls,day.AddDays(-6),7,day.AddHours(3));
        Require(weekly[6].Tokens==bins[2].Tokens && weekly[0].Start.Year==2025, "跨年日期和用量");

        var regular = calls[0] with { Model="gpt-6.3-astra", U=new(272000,200000,1000,800,273000) };
        var extended = regular with { U=new(272001,200000,1000,800,273001) };
        var missing=Usage.Read(JsonSerializer.SerializeToElement(new{input_tokens=272000,cached_input_tokens=200000,output_tokens=1000}));
        var zero=Usage.Read(JsonSerializer.SerializeToElement(new{output_tokens=1000,reasoning_output_tokens=0}));
        var unknown=Usage.Read(JsonSerializer.SerializeToElement(new{input_tokens=300,output_tokens=15}));
        var invalid=Usage.Read(JsonSerializer.SerializeToElement(new{input_tokens=2,cached_input_tokens=3,output_tokens=1}));
        var mixedBucket=UsageBucket.Build([regular,regular with{U=unknown}],day,1,day.AddHours(3))[2];
        Require(unknown.Hit<0 && invalid.Hit<0 && mixedBucket.Tokens.Hit<0 && mixedBucket.Tokens.Body==null &&
            mixedBucket.Cost.Missing==1 && mixedBucket.Models is [{UnsplitInput:272300,Fresh:0,Cached:0}],
            "缺失或冲突的缓存不能视为零，时段仍保留总量");
        var unknownParts=MetricTip.Segments(unknown,800);
        Require(unknownParts.Sum(part=>part.count)==800 && unknownParts[0].name=="输入合计" &&
            unknownParts[1].name=="输出合计","缺少缓存或推理时不推断未缓存量和正文");
        Require(regular.U.Reasoning==800 && regular.U.Body==200 && zero.Reasoning==0 && zero.Body==1000 &&
            missing.Reasoning==null && missing.Body==null && (regular.U with{Thought=1001}).Body==null,
            "明细拆分思考与正文，区分零值、缺失和异常");
        var price=UsageCost.ForCall(regular);
        var micro=regular with{U=new(1,0,1,0,2)};
        Require(price==UsageCost.ForCall(regular with{U=missing}) && price.CallDollars==$"${.696m:0.000}" &&
            UsageCost.ForCall(micro).CallDollars=="<$0.001" && UsageCost.Sum([regular,micro]).Usd==.696048m &&
            UsageCost.ForCall(calls[0]).CallDollars=="未定价" && UsageCost.ForCall(regular with{U=zero}).Missing==1,
            "明细按总输出计价，微额不舍入参与合计，费率或用量不足时不标零元");
        Require(UsageCost.Sum([regular]).Usd==.696m &&
            UsageCost.Sum([extended]).Usd==1.372016m,"单次输入含缓存判断长上下文，推理不另收费");
        var sol = regular with { Model="gpt-6.2-sol" };
        var mixed=UsageCost.Sum([regular,sol,calls[0]]);
        Require(mixed.Usd==.87m && mixed.Partial && mixed.Priced==2 && mixed.Missing==1 &&
            UsageCost.Sum([calls[0]]).Dollars=="未定价" && UsageCost.Sum([]).Dollars=="—","混合计价、未知模型和空时段");
        var costBins=UsageBucket.Build([regular,sol,calls[0]],day,1,day.AddHours(3));
        Require(costBins[2].Cost==mixed && costBins[2].Models.Sum(m=>m.Fresh+m.Cached+m.Output)==
            costBins[2].Tokens.Total,"时段价格和模型分段同源");
        foreach (var data in new[]{ bins, weekly, UsageBucket.Build([],day,1,day) })
        {
            var trend=new UsageTrend(data,data!=weekly,null,false);
            var host=new Grid {Children={trend,trend.Details}};
            var size=new Size(470,390);
            trend.VerticalAlignment=VerticalAlignment.Bottom;
            host.Measure(size);host.Arrange(new Rect(size));host.UpdateLayout();
            var card=(Border)trend.Details.Children[0];
            foreach(int index in new[]{0,data.Length-1,Math.Min(2,data.Length-1),0})
            {
                trend.Chart.InspectAt(trend.Chart.SampleX(index));
                host.UpdateLayout();
                var pt=card.TranslatePoint(new Point(),host);
                Require(trend.Selected==index && card.Visibility==Visibility.Visible && !trend.Details.IsHitTestVisible &&
                    pt.X>=0 && pt.X+card.ActualWidth<=size.Width+1 && pt.Y>=0 && pt.Y+card.ActualHeight<=size.Height,
                    "趋势浮卡命中和边界");
            }
            trend.Chart.InspectAt(-1);
            Require(trend.Selected==-1 && card.Visibility==Visibility.Hidden,"移出后收起明细");
        }
    }

    static void OverviewRegression()
    {
        var now=DateTime.Now;
        var info=new Meta("demo","","概览测试","","","");
        var u=new Usage(149000,146000,1000,560,150000);
        var call=new Call(now,"demo","t1","r1",u);
        var q=Quota.Next(null,27,DateTimeOffset.Now.AddHours(2).ToUnixTimeSeconds(),300,now);
        var sample=new Snapshot(info,[call],[],[],u,258400,q,null,null,0,now,0,
            [new(1000,1000,20),new(2000,1000,36),new(3000,1000,64)])
            {Breakdown=new("r1",[72000,34000,11000,750,9600,7800,396,9000])};
        var size=new Size(Panels.Width,Panels.Height);
        var view=new Panels(new(),()=>{},()=>{});
        Frame FrameOf(Snapshot s)=>new(s.Info.Id,[s],1,"");
        var dashboard=(DockPanel)view.Dashboard(FrameOf(sample));
        var root=Motion.Frame(dashboard);
        void Layout(Snapshot s){
            view.Dashboard(FrameOf(s),false,dashboard);
            root.Measure(size);root.Arrange(new Rect(size));root.UpdateLayout();
        }
        Layout(sample);
        var summary=view.Summary!;
        var viewer=Panels.Viewer(dashboard);
        var trace=summary.Trace;
        Require(trace.SampleX(0)>=8 && trace.SampleX(2)<=trace.ActualWidth-8,"概览光点两端留白");
        trace.InspectAt(trace.SampleX(1));
        Require(summary.InspectedSample?.Contains(UI.Rate(36))==true,"概览选中中间样本");
        var meter=summary.Breakdown!;
        meter.InspectAt(1);
        Require(meter.Selected=="工具结果","上下文分段与分类联动");
        var changed=sample with{Messages=[sample.Messages[0],new(5000,1000,52),sample.Messages[2]]};
        Layout(changed);
        Require(summary==view.Summary && viewer==Panels.Viewer(dashboard) &&
            summary.InspectedSample?.Contains(UI.Rate(52))==true && meter.Selected=="工具结果" &&
            !Panels.Pages(dashboard).NeedsRefresh(FrameOf(changed),changed),"同一会话刷新保留光点和分类，读数更新");
        string? old=summary.InspectedSample;
        Layout(changed with{Messages=[sample.Messages[0],new(8000,1000,52),sample.Messages[2]]});
        Require(summary.InspectedSample!=old,"相同速度的不同样本更新时间");
        meter.InspectAt(meter.ActualWidth-1);
        Require(meter.Selected=="剩余可用","剩余空间命中");
        view.Stream=new("demo",55,40,80,1,[20,45,55],Environment.TickCount64,3);
        Layout(sample);
        Require(summary.InspectedSample?.Contains(UI.Rate(45))==true,"已记录速度切换为实时估算");
        view.Stream=null;
        Layout(sample with{Messages=[],Calls=[],Window=0,Breakdown=null,Short=null});
        Require(summary.InspectedSample==null && meter.Selected==null,"无数据时清空概览悬停状态");
        Layout(sample);
        trace.InspectAt(trace.ActualWidth);
        Require(summary.InspectedSample?.Contains(UI.Rate(64))==true,"光点右边界");
        trace.InspectAt(-1);
        Require(summary.InspectedSample==null,"移出概览曲线复原");
        Layout(sample with{Info=info with{Id="another"},Messages=[]});
        Require(view.Summary!=summary && view.Summary?.InspectedSample==null,"切会话清空上一会话读数");
    }

    static void CheckCallViewport(Frame data)
    {
        foreach(double scale in new[]{1d,1.25,1.5,2}){
            var panel=new Panels(new(),()=>{},()=>{}){Tab=1};
            var dashboard=panel.Dashboard(data);
            var root=new Border{Child=Motion.Frame(dashboard),UseLayoutRounding=true,SnapsToDevicePixels=true};
            VisualTreeHelper.SetRootDpi(root,new DpiScale(scale,scale));
            var scroll=Panels.Viewer(dashboard);
            foreach(var size in new[]{Panels.DashboardSize(1200,800),Panels.DashboardSize(604,444),Panels.DashboardSize(680,652)}){
                root.Measure(size);root.Arrange(new Rect(size));root.UpdateLayout();
                var rows=((CallTable)Panels.Pages(dashboard).Body(1)!).Rows.Children.Cast<FrameworkElement>();
                double Bottom(FrameworkElement row)=>row.TranslatePoint(new Point(0,row.ActualHeight),scroll).Y;
                var visible=rows.TakeWhile(r=>Bottom(r)<=scroll.ViewportHeight+.01).ToArray();
                Require(visible.Length>=(size.Height==Panels.Height?12:5) &&
                    scroll.ViewportHeight-Bottom(visible[^1])<=1,"调整面板后完整显示明细行 "+scale+" "+size);
                var bar=(System.Windows.Controls.Primitives.ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar",scroll);
                var track=(System.Windows.Controls.Primitives.Track)bar.Template.FindName("PART_Track",bar);
                var thumb=track.Thumb;
                var point=thumb.TranslatePoint(new Point(thumb.ActualWidth/2,thumb.ActualHeight/2),root);
                Require(VisualTreeHelper.HitTest(root,point)?.VisualHit is {} hit && thumb.IsAncestorOf(hit),
                    "调整面板后滚动条可拖动 "+scale+" "+size);
            }
        }
    }

    static void TimingRegression()
    {
        var at=DateTime.Now;
        var sample=new RequestSample("s","s","gpt-6.3-astra",1200,400,9000,3000);
        var first=new Call(at,sample.Model,"same","resp_first",new(1200,1190,400,100,1600));
        var second=first with{Response="resp_second"};
        var other=first with{Response="resp_missing"};
        var s=new Snapshot(new("s","","同轮测速","","",""),[first,second,other],
            [new("same",at,90000,30000,25000,1200,3)],[],first.U,10000,null,null,null,0,at,0,[]);
        var rows=new Dictionary<string,RequestSample>{
            [first.Response]=sample,[second.Response]=sample with{First=9001,Duration=12001}};
        var frame=new Frame("s",[s],1,""){Timings=rows};
        var steps=new CallIndex(s,frame).Steps;
        Require(steps[2].Speed==50 && steps[2].Timing?.First==3000 &&
            steps[1].Speed==100 && steps[1].Timing?.First==9001 && steps[0].Timing==null && steps[0].Speed==null,
            "同轮步骤按响应 ID 独立测速，正文不重复计思考，不回填轮均值");
        Require(sample.For("child",first)==null && (sample with{Input=7}).For("s",first)==null &&
            (sample with{Output=7}).For("s",first)==null && (sample with{Model="other"}).For("s",first)==null,
            "来源、模型或用量冲突时不串用计时");
        Require((sample with{First=9001}).For("s",first)?.First==null &&
            (sample with{First=-1}).For("s",first)?.First==null &&
            (sample with{Duration=0}).For("s",first)==null &&
            new StepTiming(10,10).Speed(1)==null && new StepTiming(10,null).Speed(1)==null &&
            new StepTiming(1200,0).Speed(60)==50 && new StepTiming(10,1).Speed(null)==null &&
            new StepTiming(10,1).Speed(0)==null,"缺失首字、无正文和时间倒挂不产生伪速度");
        var open=s with{Turns=[],Started=at.AddSeconds(-20)};
        Require(new CallIndex(open,frame).Steps[2] is {Running:true,Speed:50},"即使整轮未结束也展示已完成步骤的速度");
        var missing=new RequestTimings(Path.Combine(AppContext.BaseDirectory,"missing-"+Guid.NewGuid()+".db"));
        Require(missing.Read([s]).Count==0,"没有计时库时继续显示用量");
    }

    static void CallsRegression()
    {
        var missing=Usage.Read(JsonSerializer.SerializeToElement(new{input_tokens=500,output_tokens=10}));
        Require(CallTable.CacheShade(missing.Hit)==Shade.Muted && CallTable.CacheShade(0)==Shade.Danger &&
            CallTable.CacheShade(29.999)==Shade.Danger && CallTable.CacheShade(30)==Shade.Warning &&
            CallTable.CacheShade(59.999)==Shade.Warning && CallTable.CacheShade(60)==Shade.Blue &&
            CallTable.CacheShade(84.999)==Shade.Blue && CallTable.CacheShade(85)==Shade.Green,
            "缓存分级保留真实零命中，缺失不误报，按原始命中率判档");
        Require(CallTable.CostShade(new(0,0,1))==Shade.Muted && CallTable.CostShade(new(.149999m,1,0))==Shade.Normal &&
            CallTable.CostShade(new(.15m,1,0))==Shade.Warning && CallTable.CostShade(new(.299999m,1,0))==Shade.Warning &&
            CallTable.CostShade(new(.30m,1,0))==Shade.Danger,"按未舍入美元费用分级");
        var now=DateTime.Now;
        var usage=new Usage(100,60,12,5,112);
        Call Entry(int i)=>new(now.AddSeconds(i-60),"gpt-6.3-astra",i==4?"slow":"normal",$"r{i}",
            i==9?usage with{Cached=59}:i==2?usage with{Input=0,Cached=0}:usage);
        var s=new Snapshot(new("calls","","明细测试","","",""),Enumerable.Range(0,61).Select(Entry).ToArray(),
            [new("normal",now,10000,8000,0,200,60),new("slow",now,10000,8001,0,200,1)],[],usage,1000,null,null,null,0,now,0,[]);
        Snapshot[] family=[];
        RequestSample Timed(long first)=>new("calls","calls","gpt-6.3-astra",100,12,first+500,first);
        var timings=new Dictionary<string,RequestSample>{{"r4",Timed(8001)},{"r5",Timed(8000)}};
        Frame Data()=>new(s.Info.Id,[s,..family],1+family.Length,""){Timings=timings};
        CheckCallViewport(Data());
        var panel=new Panels(new(),()=>{},()=>{}){Tab=1};
        var dashboard=(DockPanel)panel.Dashboard(Data());
        var root=Motion.Frame(dashboard);
        var size=new Size(Panels.Width,Panels.Height);
        void Layout(){
            panel.Dashboard(Data(),false,dashboard);
            root.Measure(size);root.Arrange(new Rect(size));root.UpdateLayout();
        }
        Layout();
        var table=(CallTable)Panels.Pages(dashboard).Body(1)!;
        var scroll=table.Viewer;
        Require(table.VisibleCount==30 && table.Inspected?.Response=="r60" && scroll.ScrollableHeight>0,"明细倒序和分页");
        scroll.ScrollToVerticalOffset(123);root.UpdateLayout();
        table.Inspect(8);
        s=s with{Calls=[..s.Calls,Entry(61)]};
        Layout();
        Require(Panels.Viewer(dashboard)==scroll && scroll.VerticalOffset>120 && table.Pending==1 &&
            table.Inspected?.Response=="r52","新增记录保持明细位置");
        table.Update(s,false,0,true,frame:Data());
        Require(table.Pending==0 && table.Inspected?.Response=="r61","返回最新记录");
        panel.Page=99;Layout();
        Require(panel.Page==2 && table.VisibleCount==2 && table.Inspected?.Response=="r1","明细末页边界");
        panel.Anomalies=true;Layout();
        Require(panel.Page==0 && table.VisibleCount==2 && table.Inspected?.Response=="r9","缓存和首字筛选，阈值相等及未知缓存不算异常");
        table.Inspect(1);
        Require(table.Inspected?.Response=="r4","首字超过八秒");
        s=s with{Calls=[]};Layout();
        Require(table.Inspected==null && table.VisibleCount==0 && table.Pending==0,"空明细不保留旧读数");
        s=s with{Info=s.Info with{Id="other"},Calls=[Entry(9)]};Layout();
        Require(Panels.Pages(dashboard).Body(1)!=table,"明细切换会话");
        panel.Anomalies=false;
        s=s with{Calls=Enumerable.Range(0,66).Select(i=>Entry(i) with{
            Model=i is 4 or 65?"gpt-6.2-sol":"gpt-6.3-astra",
            Effort=i switch{65=>"ultra",64=>"persistent",63=>"",62=>"medium",_=>"high"}
        }).ToArray()};
        Layout();
        table=(CallTable)Panels.Pages(dashboard).Body(1)!;
        static IEnumerable<DependencyObject> Elements(DependencyObject root){
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
                var child=VisualTreeHelper.GetChild(root,i);
                yield return child;
                foreach(var item in Elements(child))yield return item;
            }
        }
        Border Find(string name)=>Elements(table).OfType<Border>().Single(b=>b.IsHitTestVisible &&
            b.RenderSize.Width>0 && System.Windows.Automation.AutomationProperties.GetName(b)==name &&
            !Hidden(b));
        bool Hidden(DependencyObject node){
            for(var p=node;p!=null;p=VisualTreeHelper.GetParent(p))
                if(p is UIElement {Visibility:Visibility.Collapsed})return true;
            return false;
        }
        void CheckFooter(IEnumerable<Call> calls){
            var cost=UsageCost.Sum(calls);
            string label=$"预估 {cost.CallDollars}{(cost.Partial?"*":"")}";
            Require(Elements(table).OfType<TextBlock>().Any(t=>t.Text.TrimEnd().EndsWith(label)),
                "底栏显示全部匹配记录的预估费用，部分计价标星");
        }
        void Click(string name){
            var button=Find(name);
            Require(button.IsEnabled && button.ActualWidth>0,"筛选按钮可用 "+name);
            button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
                {RoutedEvent=UIElement.MouseLeftButtonUpEvent});
            root.UpdateLayout();
        }
        string[] Readings()=>Elements(Find("主 第 66 步")).OfType<TextBlock>().Select(t=>t.Text).ToArray();
        Require(!table.TimedColumns && Readings().Count(t=>t=="—")==2,"整项任务没有计时时收起首字和速度");
        timings=new(){{"r65",new("other","other","gpt-6.2-sol",100,12,3770,3270)}};
        Layout();
        Require(table.TimedColumns && Readings().Contains(UI.Rate(14)) && Readings().Contains($"{3.27:0.00}s"),
            "用量不变时补入晚到的逐步计时，明细不必翻页");
        timings=new(){{"r4",new("other","other","gpt-6.2-sol",100,12,9500,8650)}};
        Layout();
        Require(table.TimedColumns && Readings().Count(t=>t=="—")==2,"混合历史仍保留计时列且没有上一条的残留值");
        CheckFooter(s.Calls);
        Click("下一页");CheckFooter(s.Calls);
        Click("思考等级筛选，全部等级");Click("High");
        CheckFooter(s.Calls.Where(c=>c.Effort=="high"));
        Require(panel.Page==0 && table.VisibleCount==30 && table.Inspected?.Response=="r61","仅选档位，先筛选再分页");
        Click("模型筛选，全部模型");
        Require(Find("GPT-6.2 Sol").ToolTip?.ToString()=="GPT-6.2 Sol · 1 次调用","菜单次数受其他条件限制");
        Click("GPT-6.2 Sol");
        Require(table.VisibleCount==1 && table.Inspected?.Response=="r4" && !table.MenuOpen,"组合筛选");
        Click("仅异常");Layout();
        Require(table.VisibleCount==1 && table.Inspected?.Response=="r4","筛选与异常叠加，刷新保持");
        Click("思考等级筛选，High");Click("Medium");
        Require(table.VisibleCount==0 && table.Inspected==null,"筛选无结果时清空详情");
        Click("清除筛选");
        Require(!panel.Anomalies && table.Inspected?.Response=="r65","清除全部条件");
        Click("思考等级筛选，全部等级");Click("未记录");
        Require(table.VisibleCount==1 && table.Inspected?.Response=="r63","未记录与不限档位分开");
        Click("思考等级筛选，未记录");Click("持续");
        Require(table.VisibleCount==1 && table.Inspected?.Response=="r64","持续模式独立筛选");
        Click("思考等级筛选，持续");Click("全部等级");
        Click("模型筛选，全部模型");Click("GPT-6.2 Sol");
        Require(table.VisibleCount==2,"只按模型筛选");
        Click("模型筛选，GPT-6.2 Sol");Click("全部模型");
        Require(table.VisibleCount==30 && table.Inspected?.Response=="r65","取消模型筛选");
        // 全部命中缓存，首字也不超时。只有恰好达到 $0.30 的一条应命中异常筛选。
        var high=Entry(1) with{U=new(50000,50000,7000,1200,57000),Effort="high"};
        s=s with{Calls=[high,Entry(2) with{U=high.U with{Output=6999,Total=56999}},
            Entry(3) with{U=missing},Entry(5) with{Model="unpriced",U=high.U}]};
        Layout();
        Click("仅异常");Layout();
        Require(table.VisibleCount==1 && table.Inspected==high,"高费用单独触发异常，橙色、未定价和缺失缓存不误报");

        Click("全部");
        s=s with{Calls=Enumerable.Range(0,34).Select(i=>Entry(i) with{Turn="same",Effort="high",U=usage}).ToArray()};
        Snapshot Agent(string id,string parent,Call call)=>s with{
            Info=s.Info with{Id=id,Parent=parent},Calls=[call]};
        var sub=Agent("child",s.Info.Id,high with{Turn="same",Model="gpt-6.2-sol",Effort="low"});
        var nested=Agent("nested","child",high with{Turn="same",Model="unpriced"});
        family=[nested,Agent("elsewhere","",high),sub];
        Layout();
        var all=s.Calls.Concat(sub.Calls).Concat(nested.Calls).ToArray();
        CheckFooter(all);
        Click("主 第 34 步");
        Require(table.DetailsOpen,"点击步骤显示精确用量");
        Click("收起详情");
        Click("按轮查看");
        CheckFooter(all);
        Require(!table.DetailsOpen && table.VisibleCount==3,"同名轮次按来源隔离，排除无关会话");
        Click("主 第 1 轮");
        Require(table.Expanded==new CallKey(s.Info.Id,1) && table.ExpandedSteps==30,"长轮按需展开");
        Click("再显示 4 步");
        Require(table.ExpandedSteps==34,"长轮剩余步骤完整");
        Click("主 第 34 步");
        Require(table.DetailsOpen,"轮内查看精确用量");
        Click("总汇总");
        Require(table.SummaryTotals is {Count:36,Thought:2570,Body:11838} totals &&
            totals.Cost==UsageCost.Sum(all) && totals.Cost.Missing==1 &&
            Math.Abs(totals.Hit-100d*102040/103400)<.00001,"跨页聚合，按输入加权缓存命中率，保留未定价用量");
        Click("来源筛选，全部来源");Click("子1");
        Require(table.SummaryTotals is {Count:1} one && one.Cost==UsageCost.Sum(sub.Calls),"来源筛选同步汇总");
        Click("按步查看");
        Require(table.VisibleCount==1 && table.Inspected==sub.Calls[0],"跨视图保留子代理筛选");
        family[2]=sub with{Calls=[..sub.Calls,Entry(50) with{Turn="same",Model="gpt-6.2-sol",Effort="high"}]};
        Layout();
        Require(table.VisibleCount==2,"仅子代理更新也刷新当前任务");
        Click("思考等级筛选，全部等级");Click("Low");Click("按轮查看");Click("子1 第 1 轮");
        Require(table.ExpandedSteps==1,"轮内只展示符合叠加条件的步骤");
        Click("总汇总");
        Require(table.SummaryTotals?.Cost==UsageCost.Sum(sub.Calls),"跨轮与汇总使用同一筛选口径");
        var isolated=new CallIndex(s with{Calls=[Entry(1) with{Turn=""},Entry(2) with{Turn=""}]},null);
        Require(isolated.Steps.Select(x=>x.RoundKey).Distinct().Count()==2,"缺少轮次标识的记录互不合并");
    }

    static void SessionsRegression()
    {
        var now=DateTime.Now;
        Snapshot Item(int i)=>new(new($"s{i}","",$"会话 {i}","项目",i==1?"s0":"",""),[],[],[],
            new(800,400,10,8,810),1000,null,null,null,0,now.AddMinutes(-i),0,[]);
        var all=Enumerable.Range(0,16).Select(Item).ToArray();
        var frame=new Frame("s0",all,16,"");
        string opened="";
        var view=new SessionList(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Hidden},id=>opened=id);
        var size=new Size(498,408);
        void Draw(){
            view.Update(frame,null,false);
            view.Measure(size);view.Arrange(new Rect(size));view.UpdateLayout();
        }
        Draw();
        var rows=((StackPanel)view.Viewer.Content).Children;
        Require(view.ActiveId=="s0" && view.Count==15 && rows.Count==15,"当前会话单列无重复");
        var first=rows[0];
        view.Viewer.ScrollToVerticalOffset(125);view.UpdateLayout();
        frame=frame with{All=[..all.Take(15),all[15] with{Last=now,Started=now}]};
        Draw();
        Require(rows[0]==first && view.Viewer.VerticalOffset>120,"滚动浏览时活动变化不重排行");
        first.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
            {RoutedEvent=UIElement.MouseLeftButtonUpEvent});
        Require(opened=="s1" && view.ActiveId=="s0","固定子代理不改变当前聊天");
        frame=frame with{Active="s1",All=all[1..]};Draw();
        Require(view.ActiveId=="s1" && view.Count==14 && !rows.Contains(first),"切换聊天清除旧行");
        frame=new("",[],0,"");Draw();
        Require(view.ActiveId==null && rows.Count==0,"会话列表空状态");
    }

    static void SettingsRegression()
    {
        var p=new Preferences{Slots=["速度"],ComposerOffset=18};
        int writes=0;
        var settings=new PanelSettings(p,_=>writes++,()=>{});
        void Update()=>settings.Update(null,null,false,double.NaN);
        Update();settings.Toggle("速度");settings.Toggle("未知");
        Require(writes==0 && p.Slots.Count==1,"至少保留一个有效指标");
        foreach(var key in Panels.Metrics.Skip(1))settings.Toggle(key);
        Update();
        Require(writes==5 && p.Slots.Count==6,"最多选择六项");
        settings.Toggle("首字");settings.Toggle("首字");Update();
        Require(p.Slots.Last()=="首字" && writes==7,"重新点选调整顺序");
        static IEnumerable<DependencyObject> Children(DependencyObject parent){
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){
                var child=VisualTreeHelper.GetChild(parent,i);
                yield return child;
                foreach(var sub in Children(child))yield return sub;
            }
        }
        void Click(string name){
            var target=Children(settings).OfType<Border>().Single(b=>
                System.Windows.Automation.AutomationProperties.GetName(b).StartsWith(name,StringComparison.Ordinal));
            target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
                {RoutedEvent=UIElement.MouseLeftButtonUpEvent});
            Update();
        }
        var strip=Children(settings).OfType<StatusStrip>().Single();
        Require(strip.Children.Count==p.Slots.Count,"状态栏预览完整显示六项");
        Click("悬停预览");Click("实时估算输出速度");Click("重置位置");
        Require(!p.Preview && !p.LiveText && p.ComposerOffset==0 && writes==10,"预览、估速和位置恢复");
        Click("兼容显示");
        Require(p.Overlay && Preferences.Parse(JsonSerializer.Serialize(p)).Overlay && writes==11,"兼容显示保存并能重新加载");
        Click("兼容显示");
        Require(!p.Overlay && writes==12,"恢复默认嵌入模式");
        foreach(double scale in new[]{1d,1.25,1.5,2}){
            var dashboard=new Panels(p,()=>{},()=>{}){Tab=4}.Dashboard(new("",[],0,""));
            var root=new Border{Child=Motion.Frame(dashboard),UseLayoutRounding=true};
            VisualTreeHelper.SetRootDpi(root,new DpiScale(scale,scale));
            var size=new Size(Panels.Width,Panels.Height);
            root.Measure(size);root.Arrange(new Rect(size));root.UpdateLayout();
            Require(Panels.Viewer(dashboard).ScrollableHeight<.01,$"设置常规高度一屏显示 {scale} 额外高度 {Panels.Viewer(dashboard).ScrollableHeight}");
        }
    }

    static void WheelRegression()
    {
        var motion=new WheelScroll.Travel();
        motion.Push(0,0,300,48,false);
        double a=motion.At(16,300),b=motion.At(32,300);
        Require(a>0 && b>a && b<48,"单格滚动有连续中间帧");
        motion.Push(32,b,300,48,false);
        Require(Math.Abs(motion.At(32,300)-b)<.001 && motion.At(200,300)==96 && !motion.Moving,"连续滚动不丢格");
        motion.Push(210,96,300,48,false);
        double mid=motion.At(253,300);
        motion.Push(253,mid,300,-48,false);
        Require(motion.At(269,300)<mid && Math.Abs(motion.At(425,300)-(mid-48))<.001,"折返不继续向前");
        motion.Push(500,17,300,-48,false);
        Require(motion.At(680,300)==0 && !motion.Moving,"到顶不回弹");
        for(int i=0;i<12;i++)motion.Push(700+i*4,0,300,4,true);
        Require(motion.At(840,300)==48 && !motion.Moving,"细粒度输入按比例累加");
        motion.Push(900,48,300,480,false);
        Require(motion.At(1100,300)==300 && !motion.Moving,"到底停止");
    }

    static void EffortRegression()
    {
        var ledger=new Ledger(new("child","","","","parent",""));
        var at=new DateTimeOffset(2026,1,1,12,0,0,TimeSpan.Zero);
        const string model="gpt-6.3-astra";
        var usage=new{input_tokens=100,cached_input_tokens=60,output_tokens=20,total_tokens=120};
        void Feed(string type,object payload)=>ledger.Consume(JsonSerializer.Serialize(new{timestamp=at,type,payload}));
        void Start(string id)=>Feed("event_msg",new{type="task_started",turn_id=id});
        void Context(string id,string effort)=>Feed("turn_context",new{turn_id=id,model,effort});
        void Add(string id,string response,string name=model,string thread="child")=>
            Feed("token_usage_record",new{thread_id=thread,turn_id=id,response_id=response,model=name,usage});
        Start("a");Context("a","medium");Add("a","one");
        Start("b");
        Require(ledger.Freeze().ActiveProfile==null,"新轮等待自身档位");
        Context("b","xhigh");
        Require(UI.Model(ledger.Freeze())=="GPT-6.3 Astra (XHigh)","首次调用前显示本轮设置");
        Add("b","two");Add("a","late");Add("b","two");Add("b","parent",model,"parent");
        var s=ledger.Freeze();
        Require(s.Calls.Length==3 && s.Calls[2].Effort=="medium" && s.ActiveProfile?.Effort=="xhigh","晚到记录、去重和子会话隔离");
        Feed("event_msg",new{type="task_complete",turn_id="a",duration_ms=2000});
        Require(ledger.Freeze().Started!=null,"旧轮结束事件不关闭新轮");
        Feed("event_msg",new{type="task_complete",turn_id="b",duration_ms=1000});
        var finished=ledger.Freeze();
        Require(finished.Turns is [{Id:"b",Count:1,Output:20,Speed:20}],"旧轮补录不影响本轮速度");
        var bin=UsageBucket.Build(s.Calls,at.LocalDateTime.Date,1,at.LocalDateTime)[^1];
        Require(bin.Models.Length==2 && bin.Models[0].Total==240 && bin.Models[1].Total==120 &&
            bin.Cost==UsageCost.Sum(s.Calls.Select(c=>c with{Effort=""})) && bin.Cost.Priced==3,"同模型按档位分组不改变计价");
        Start("c");Add("c","missing");Add("a","other","gpt-6.2-sol");Add("b","blank","");
        var calls=ledger.Freeze().Calls;
        Require(ledger.Freeze().Turns is [{Id:"b",Count:2,Output:40,Speed:40}] &&
            finished.Turns[0].Count==1,"迟到的调用只回写原轮，上一帧不变");
        Require(calls[3].Effort=="" && calls[4].Effort=="" && calls[5].Profile==new ModelProfile(model,"xhigh")
            && calls[5].Model=="","缺档不猜测，模型冲突不借档，缺模型仅补显示");
        ledger=new(new("legacy","","","","",""));
        Start("old");Context("old","persistent");
        Feed("event_msg",new{type="token_count",info=new{total_token_usage=usage,last_token_usage=usage}});
        Require(ledger.Freeze().Latest?.Profile==new ModelProfile(model,"persistent") &&
            UI.Level("persistent")=="持续" && UI.Level("xhigh")!=UI.Level("ultra"),"旧版快照和持续模式");
        var child=new Ledger(new("child","","","","parent",""));
        string Line(string type,object payload)=>JsonSerializer.Serialize(new{timestamp=at,type,payload})+"\n";
        string inherited=Line("session_meta",new{id="child",subagent_history_start_ordinal=5})+
            Line("session_meta",new{id="parent",subagent_history_start_ordinal=99})+
            Line("world_state",new{data=new string('a',70000)})+
            Line("turn_context",new{turn_id="a",model,effort="high"})+
            Line("event_msg",new{type="token_count",info=new{total_token_usage=usage,last_token_usage=usage}});
        string own=Line("event_msg",new{type="task_started",turn_id="b"})+
            Line("turn_context",new{turn_id="b",model,effort="low"})+
            Line("token_usage_record",new{turn_id="b",thread_id="child",model,usage,response_id="new"});
        using var stream=new MemoryStream();
        stream.Write(System.Text.Encoding.UTF8.GetBytes(inherited[..^4]));stream.Position=0;
        child.Read(stream);
        stream.Position=stream.Length;stream.Write(System.Text.Encoding.UTF8.GetBytes(inherited[^4..]+own));
        stream.Position=child.Offset;child.Read(stream);
        Require(child.Freeze().Calls is [{Effort:"low",Response:"new"}],"子代理继承的快照不计为新调用，跨块和追加后序号不漂移");
    }

    static void StartupRegression(Frame sample)
    {
        int chosen=0;
        var welcome=new Welcome(()=>chosen=1,()=>chosen=2,()=>chosen=3);
        Require(!welcome.Overlay,"首次连接默认使用子窗口");
        var compatible=new Welcome(()=>{},()=>{},()=>{},true);
        Require(compatible.Overlay,"启动页沿用兼容模式偏好");
        var buttons=((Grid)((StackPanel)welcome.Children[0]).Children[^1]).Children.OfType<Button>().ToArray();
        Require(buttons.Length==3,"启动页提供演示、本地记录和连接");
        foreach(int state in new[]{0,1,2,4,5,3,2}){
            welcome.SetState(state);
            welcome.Measure(new Size(Welcome.PanelWidth,double.PositiveInfinity));
            welcome.Arrange(new Rect(welcome.DesiredSize));
            Require(buttons[2].IsEnabled==(state is 2 or 3 or 5) && buttons[0].IsEnabled && buttons[1].IsEnabled &&
                buttons.All(b=>b.ActualWidth>95),"等待、最小化、定位和重试时启动入口保持可用");
        }
        for(int i=0;i<buttons.Length;i++){
            buttons[i].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(chosen==new[]{2,3,1}[i],"启动按钮独立分发");
        }
        var ui=new Panels(new(),()=>{},()=>{}){Tab=2,LocalOnly=true,Standalone=true};
        var dock=(DockPanel)ui.Dashboard(sample);
        ui.Tab=3;
        var newer=sample with{All=sample.All[..^1]};
        ui.Dashboard(newer,true,dock);
        ui.Tab=2;
        ui.Dashboard(newer,true,dock);
        var pages=Panels.Pages(dock);
        if(pages.NeedsRefresh(newer,ui.Selected(newer)))ui.Dashboard(newer,false,dock);
        Require(!pages.NeedsRefresh(newer,ui.Selected(newer)),"独立窗口切回统计后显示最后一帧");
    }

    internal static void Regression()
    {
        var home=Catalog.DataHome(@"D:\sample 桌面\.codex");
        Require(Catalog.SessionFile(home,@"\\?\D:\sample 桌面\.codex\sessions\one.jsonl")!=null &&
            Catalog.SessionFile(home,home+@"\archived_sessions\old.jsonl")!=null &&
            Catalog.SessionFile(home,home+@"\sessions\..\not-a-session.jsonl")==null &&
            Catalog.SessionFile(home,home+@"\sessions2\other.jsonl")==null &&
            Catalog.SessionFile(home,home+@"\sessions\log.txt:alias.jsonl")==null &&
            Catalog.SessionFile(home,@"\\example\share\sample.jsonl")==null,"仅读取本机会话目录内的 JSONL");
        bool rejected=false;
        try { Catalog.DataHome(@"..\other"); } catch(CatalogIssue) { rejected=true; }
        Require(rejected,"非绝对的自定义目录不回退到用户默认会话");
        var restored=Preferences.Parse("""{"Theme":"other","Slots":["速度","速度","无效",null,"首字"],"ComposerOffset":-5,"LastTab":99}""");
        Require(restored.Theme=="自动" && restored.Slots.SequenceEqual(["速度","首字"]) &&
            restored.ComposerOffset==0 && restored.LastTab==0 && !restored.Overlay,"旧偏好仍使用嵌入模式，校正异常值且保留顺序");
        Require(Preferences.Parse("""{"Slots":null}""").Slots.Count==3,"空白偏好回退到默认值");
        var sample=Demo.Create();
        var simulated=new CallIndex(sample.Current!,sample);
        Require(sample.All.Length>3 && simulated.Labels.Count==3 && simulated.Steps.Length>30 &&
            simulated.Steps.All(x=>x.Speed>0) && simulated.Steps.GroupBy(x=>x.RoundKey)
                .Any(g=>g.Select(x=>x.Speed).Distinct().Count()>1),"独立演示包含子代理和单步计时");
        StartupRegression(sample);
        UsageRegression();
        EffortRegression();
        TimingRegression();
        OverviewRegression();
        CallsRegression();
        SessionsRegression();
        SettingsRegression();
        WheelRegression();
        // 不依赖屏幕帧率，核对按下、取消、快速折返时动画结束后的实际落点。
        var move=new TranslateTransform();
        var stretch=new ScaleTransform();
        double Destination()=>(double)move.GetAnimationBaseValue(TranslateTransform.XProperty);
        double WidthScale()=>(double)stretch.GetAnimationBaseValue(ScaleTransform.ScaleXProperty);
        Motion.MoveTab(move,stretch,400,90,preview:true);
        Require(Motion.On ? Destination() is >0 and <=18 : Destination()==0,"按下时只短距离预览");
        Motion.MoveTab(move,stretch,0,90);
        Require(Destination()==0 && WidthScale()==1,"取消预览后恢复原位和宽度");
        foreach(int tab in new[]{2,3,4,2,1,2,1,0}){
            Motion.MoveTab(move,stretch,tab*100,90,preview:true);
            Motion.MoveTab(move,stretch,tab*100,90);
            Require(Destination()==tab*100 && WidthScale()==1,"快速切页落点");
        }
        Motion.MoveTab(move,stretch,200,90,preview:true);
        Motion.MoveTab(move,stretch,100,0);
        Require(move.X==100 && stretch.ScaleX==1,"布局重置后取消预览动画");
        // 同一帧内多次反向切页，任何时候都只有当前页可交互。
        var stack = new PageStack();
        var empty = new Frame("", [], 0, "");
        Border[] pages = Panels.Tabs.Select(_ => new Border { Child = new ScrollViewer() }).ToArray();
        for (int i = 0; i < pages.Length; i++) stack.Replace(i, pages[i], empty, null);
        stack.Show(0, false);
        foreach (int tab in new[] { 2, 3, 4, 2, 1, 2, 1, 0 })
        {
            stack.Show(tab, true);
            Require(stack.Current == pages[tab] && pages.Count(p => p.IsHitTestVisible) == 1 &&
                    pages[tab].IsHitTestVisible, "连切时正文命中目标页");
            foreach (var page in pages)
                Require((double)page.GetAnimationBaseValue(UIElement.OpacityProperty) ==
                        (page == pages[tab] ? 1 : 0), "切页动画结束时只显示目标正文");
        }
        // 复合字体的实际字形通过文本格式化器选择，单独核验随包的中等字重字库。
        var embeddedFace=new FontFamily(new Uri("pack://application:,,,/"),"./#Google Sans Flex");
        var probe=new Typeface(embeddedFace,FontStyles.Normal,FontWeights.Medium,FontStretches.Normal);
        Require(probe.TryGetGlyphTypeface(out var family) && family.FamilyNames.Values.Any(n=>n.StartsWith("Google Sans Flex")),"状态栏内置字体");
        foreach(var (key,limit,below,at) in new[]{
            ("速度",20,Tone.Danger,Tone.Warning),("速度",35,Tone.Warning,Tone.Good),("速度",60,Tone.Good,Tone.Fast),
            ("首字",18,Tone.Normal,Tone.Warning),("首字",30,Tone.Warning,Tone.Danger),
            ("上下文",70,Tone.Normal,Tone.Warning),("上下文",88,Tone.Warning,Tone.Danger)}){
            Require(StatusStrip.Stage(key,limit-.001)==below && StatusStrip.Stage(key,limit)==at,key+" 颜色边界 "+limit);
            Require(StatusStrip.Stage(key,null)==Tone.Normal && StatusStrip.Stage(key,-1)==Tone.Normal && StatusStrip.Stage(key,double.NaN)==Tone.Normal,key+" 缺失数据");
        }
        Require(StatusStrip.Stage("速度",0)==Tone.Normal,"无输出时不标红");
        var strip=new StatusStrip();
        string[] metrics=["速度","首字","上下文"];
        var room=new Size(double.PositiveInfinity,double.PositiveInfinity);
        foreach(var w in new[]{310,185,130,80,45,20,310}){
            strip.Update(metrics,null,new Readout("sample",128.5,100,82,3,[],Environment.TickCount64,6),w);
            strip.Measure(room);
            Require(strip.DesiredSize.Width<=w && strip.Children.Count>0,"状态栏宽度与窄屏退让");
        }
        var first=strip.Children[0];
        strip.Update(metrics,null,new Readout("sample",129.3,120,95,4,[],Environment.TickCount64,7),310);
        Require(ReferenceEquals(first,strip.Children[0]) && strip.Children.Count==3,"流速刷新保留原指标控件");
        var number=(TextBlock)((StackPanel)first).Children[1];
        var green=number.Foreground;
        strip.Update(metrics,null,new Readout("sample",19.9,120,95,4,[],Environment.TickCount64,7),310);
        Require(number.Foreground!=green && ReferenceEquals(first,strip.Children[0]),"流速跨档原位变色");
        strip.Update(metrics,null,null,310);
        Require(strip.Children.Count==3 && strip.Background==null,"状态栏无底色");
        foreach(var order in new[]{metrics,metrics.Reverse().ToArray()}){
            strip.Update(order,null,null,310);strip.Measure(room);strip.Arrange(new Rect(strip.DesiredSize));strip.UpdateLayout();
            foreach(var key in order)Require(strip.MetricAt(strip.Center(key))==key,key+" 悬停命中");
            Require(strip.Center(order[0])<strip.Center(order[2]),"悬停跟随布局顺序");
        }
        var bands=MetricTip.Segments(new Usage(80,65,15,6,95),120);
        Require(bands.Select(b=>b.count).SequenceEqual(new long[]{65,15,9,6,0,25}),"上下文分段无重复");
        var bounds=new Rect(725,942,921,123);
        Rect[] row=[new(735,1020,36,35),new(770,1020,88,35),new(1380,1027,21,21),new(1405,1020,141,35),new(1555,1020,36,35),new(1600,1020,36,35)];
        var slot=Composer.Locate(bounds,row,1.25,1920,1084);
        Require(slot is {Left:870, Right:1372, Center:1038},"避开原生圆环与权限按钮");
        long measured=slot!.At;
        Require(slot.Fits(1920,1084,1.25,measured) && !slot.Fits(1920,1084,1.5,measured) &&
            !slot.Fits(1920,1084,1.25,measured+2401),"同尺寸跨屏或定位过期时不复用旧坐标");
        var highDpi=Composer.Locate(new Rect(0,0,900,90),[new(12,35,90,42),new(824,35,54,42)],1.5,960,600);
        Require(highDpi is {Left:116,Right:815,Center:56} && highDpi.Fits(960,600,1.5,measured+100),
            "150% 缩放下按客户区物理像素避让工具栏");
        Require(Embedded.ResizeAnchor(slot,1410,840,measured+200) is {Left:360,Right:862,Center:794} &&
            Embedded.ResizeAnchor(slot,1920,1084,measured+200)==null &&
            Embedded.ResizeAnchor(slot,1410,840,measured+901)==null,"只在调整窗口期间短暂保留面板的右下角定位");
        var taller=Composer.Locate(new Rect(725,780,921,285),row,1.25,1920,1084);
        Require(taller?.Center==slot?.Center,"多行输入");
        Require(Composer.Locate(bounds,[],1.25,1920,1084)==null,"输入框不可用");
        var narrow=Composer.Locate(new Rect(0,0,205,55),[new(10,10,90,35),new(122,10,58,35)],1,220,100);
        Require(narrow==null,"窄窗口隐藏");
        using var m = new MemoryStream();
        byte[] a = System.Text.Encoding.UTF8.GetBytes(new string('x', 65535) + "测试\r\n半");
        m.Write(a); m.Position = 0; List<string> items = [];
        long start = Lines.Read(m, items.Add, false);
        Require(items.Count == 1 && items[0].EndsWith("测试\r"), "跨块 UTF-8");
        m.Write(System.Text.Encoding.UTF8.GetBytes("行\n")); m.Position = start;
        Lines.Read(m, items.Add, false);
        Require(items.Count == 2 && items[1] == "半行", "不完整行续读");
        var ledger = new Ledger(new("test", "", "", "", "", ""));
        void Feed(string type, object payload) => ledger.Consume(JsonSerializer.Serialize(new { timestamp = DateTimeOffset.Now, type, payload }));
        var usage = new { input_tokens = 80, cached_input_tokens = 60, output_tokens = 20, reasoning_output_tokens = 4, total_tokens = 100 };
        var count = new { type = "token_count", info = new { model_context_window = 1000, last_token_usage = usage, total_token_usage = usage } };
        var call = new { thread_id = "test", turn_id = "turn", response_id = "response", usage, thread_token_usage = usage };
        Feed("event_msg", new { type = "task_started", turn_id = "turn" });
        Feed("token_usage_record", call); Feed("token_usage_record", call); Feed("event_msg", count);
        Feed("event_msg", new { type = "task_complete", turn_id = "turn", duration_ms = 2000, time_to_first_token_ms = 0 });
        var s = ledger.Freeze();
        foreach(bool dark in new[]{false,true}){
            UI.Dark=dark;
            var sheet=new HoverSheet();var detail=new HoverSheet(true);
            var bar=new StatusStrip();
            foreach(var (rate,delay,pct) in new[]{(60.8,5600,60),(42.2,18000,70),(26.8,30000,88),(15.2,0,15)}){
                var snap=s with {Window=100,Calls=[s.Calls[0] with {U=new Usage(pct,0,0,0,pct)}],Turns=[s.Turns[0] with {Ttft=delay}]};
                var live=new Readout("sample",rate,120,95,4,[25,rate],Environment.TickCount64,7);
                bar.Update(metrics,snap,live,310);sheet.Refresh(snap,live);detail.Refresh(snap,live);
                string[] keys=["speed","ttft","percent"];
                for(int i=0;i<3;i++){
                    var label=(TextBlock)LogicalTreeHelper.FindLogicalNode(sheet,keys[i]);
                    var other=(TextBlock)((StackPanel)bar.Children[i]).Children[1];
                    var wide=(TextBlock)LogicalTreeHelper.FindLogicalNode(detail,keys[i]);
                    Require(wide.Foreground==label.Foreground && (keys[i]=="ttft" && wide.Text!="—"?wide.Text+"s":wide.Text)==label.Text,keys[i]+" 详情与预览一致");
                    Require(label.Foreground==other.Foreground && (i==0?other.Text=="≈"+label.Text+" t/s":other.Text==label.Text),keys[i]+" 面板与状态栏一致");
                }
            }
        }
        UI.Dark=false;
        Require(s.Calls.Length == 1 && s.Context == 10 && s.Total.Hit == 75 && s.Turns[0].Speed == 10 && s.Turns[0].Ttft == 0, "去重、用量与延迟");
        ledger = new(new("test", "", "", "", "", "")); Feed("event_msg", count); Feed("event_msg", count);
        Require(ledger.Freeze().Calls.Length == 1, "旧版快照");
        Feed("event_msg",new {type="item_completed",item=new{type="AgentMessage"},content_token_count=74,started_at_ms=1000,completed_at_ms=3707});
        Feed("event_msg",new {type="item_completed",item=new{type="AgentMessage"},content_token_count=300,started_at_ms=2000,completed_at_ms=2000});
        Feed("event_msg",new {type="item_completed",item=new{type="AgentMessage"},content_token_count=3,started_at_ms=1000,completed_at_ms=3707});
        var msg=ledger.Freeze().Messages;
        Require(msg.Length==1 && Math.Round(msg[0].Speed,2)==27.34,"正文速度防抖");
        Require(Bpe.Count("hello world")==2 && Bpe.Count("お誕生日おめでとう")==8,"离线分词");
        var ctx=new ContextIndex(s.Info);
        ctx.Consume("""{"type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"old"}]}}""");
        ctx.Consume("""{"type":"compacted","payload":{"replacement_history":[{"type":"message","role":"user","content":[{"type":"input_text","text":"hello world"}]},{"type":"message","role":"developer","content":[{"type":"input_text","text":"hello"}]}]}}""");
        ctx.Consume("""{"type":"response_item","payload":{"type":"custom_tool_call_output","output":[{"type":"input_text","text":"hello world"},{"type":"input_image","image_url":"ignored"}]}}""");
        ctx.Consume("""{"type":"token_usage_record","payload":{"response_id":"sample"}}""");
        ctx.Consume("""{"type":"response_item","payload":{"type":"function_call_output","output":"not yet used"}}""");
        Require(ctx.Result!.Counts.Take(4).SequenceEqual(new long[]{2,0,1,2}),"压缩后重建，排除图片和未入账结果");
        Require(ctx.Result.Parts(4,20).Sum(p=>p.count)==20 && ctx.Result.Parts(10,20).Last().count==10,"分类与窗口总量对齐");
        var flow=new SampleWindow();
        Require(flow.Feed("a","1","hello",1000)==null && flow.Feed("a","1","hello world",1200)==null,"增量预热");
        var speed=flow.Feed("a","1","hello world one two three four five six seven",1600);
        Require(speed!=null && Math.Abs(speed.Rate-8/.6)<.01 && flow.Feed("b","1","hello world",1700)==null,"滑窗与切会话");
        var now = DateTime.Now; var q = Quota.Next(null, 95, 1000, 300, now);
        Require(Quota.Next(q, 80, 1000, 300, now.AddMinutes(1)).Initial == 95 && Quota.Next(q, 80, 2000, 300, now.AddMinutes(1)).Initial == 80, "额度周期切换");
    }
    public static Frame Run(string path)
    {
        Regression();
        var host = Host.Find(); Host.GetWindowRect(host.handle, out var rect);
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var logs=Route.LogFiles(local,host.pid);
        var packaged=Path.Combine(local,"Packages","OpenAI.Codex_2p2nqsd0c76g0","LocalCache","Local","Codex","Logs");
        if(Directory.Exists(packaged) && Directory.EnumerateFiles(packaged,$"codex-desktop-*-{host.pid}-t0-*.log",SearchOption.AllDirectories).Any())
            Require(logs.Length>0,"识别应用包内的窗口日志");
        Require(logs.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).Count()==logs.Length,"窗口日志去重");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        Engine engine = new(); engine.Step(host.pid, true);
        var frame = engine.View; var s = frame.Current;
        var second = frame.All.Sum(x => x.Calls.Length); engine.Step(host.pid, true);
        var measured=s==null?[]:new CallIndex(s,frame).Steps.Where(step=>step.Source.Id==s.Info.Id).ToArray();
        var timing=new{matched=measured.Count(x=>x.Timing!=null),first=measured.Count(x=>x.Timing?.First!=null),
            speed=measured.Count(x=>x.Speed!=null),varied=measured.GroupBy(x=>x.RoundKey)
                .Count(g=>g.Where(x=>x.Speed!=null).Select(x=>x.Speed).Distinct().Skip(1).Any())};
        var next=engine.View.All.ToDictionary(x=>x.Info.Id);
        int appended=engine.View.All.Sum(x=>x.Calls.Length)-second;
        // 自检期间可能有新调用落盘。原序列必须是新序列的前缀，追加记录不能重复。
        bool stable=frame.All.All(before=>next.TryGetValue(before.Info.Id,out var after) &&
            after.Calls.Take(before.Calls.Length).SequenceEqual(before.Calls)) &&
            next.Values.All(x=>x.Calls.DistinctBy(c=>c.Response).Count()==x.Calls.Length);
        var r = new Route();
        r.Take("2026-01-01T10:00:00.000Z IAB_LIFECYCLE received browser sidebar owner sync ownerRoutePath=/local/11111111-1111-1111-1111-111111111111 windowId=1");
        bool match = r.Current.Length == 36;
        r.Take("2026-01-01T10:00:01.000Z IAB_LIFECYCLE received browser sidebar owner sync ownerRoutePath=/settings windowId=1");
        bool tests = match && r.Current == "" && Ledger.Union([(100, 200), (150, 300), (400, 410)]) == 210;
        Require(tests, "窗口路由与工具耗时");
        File.WriteAllText(path, JsonSerializer.Serialize(new { host.pid, rect.Left, rect.Top, rect.Right, rect.Bottom,
            dpi = Host.GetDpiForWindow(host.handle), ms = timer.ElapsedMilliseconds, frame.Indexed, frame.MissingFiles,
            frame.Issue, files = frame.All.Length, calls = second, skipped = frame.All.Sum(x => x.Skipped),
            current = s?.Calls.Length, timing, s?.Window, s?.Context, appended, stable, tests }));
        return frame;
    }
}
