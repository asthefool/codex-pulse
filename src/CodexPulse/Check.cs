using Tone = CodexPulse.StatusStrip.Tone;
using Shade = CodexPulse.CallTable.Shade;
namespace CodexPulse;
static class Check
{
    static void Require(bool ok, string name) { if (!ok) throw new InvalidOperationException("验证失败 · " + name); }
    static IEnumerable<DependencyObject> Elements(DependencyObject root){
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
            var child=VisualTreeHelper.GetChild(root,i);
            yield return child;
            foreach(var item in Elements(child))yield return item;
        }
    }
    static UsageBucket[] Buckets(Call[] calls,int days,DateTime now)
    {
        var sample=new Snapshot(new("test","","测试","项目","",""),calls,[],[],Usage.Sum(calls.Select(c=>c.U)),
            0,null,null,null,0,now,0,[]);
        return new UsageReport(new("test",[sample],1,""),days,now).Buckets;
    }
    static void RollupRegression()
    {
        var now=new DateTime(2026,1,9,16,30,0);
        var incomplete=Usage.Read(JsonSerializer.SerializeToElement(new{input_tokens=300}));
        var totalOnly=Usage.Read(JsonSerializer.SerializeToElement(new{total_tokens=91}));
        string[] models=["gpt-6.2-sol","gpt-6.3-astra","other"];
        string[] levels=["medium","high","persistent",""];
        // 三代会话逆序到达。独立请求可以同刻同量，继承的请求也可能以新的时间戳重放。
        Call[] Rows(string id)=>Enumerable.Range(0,32*12).Select(i=>{
            int n=271990+i;
            var u=i%17==1?incomplete:i%17==2?totalOnly:new Usage(n,n-200,i,0,n+i);
            bool local=i%11==0;
            return new Call(now.Date.AddDays(-(i/12)).AddHours(2*(i%12)),models[i%3],"t"+i,
                local?Call.LocalKey(i):id+i,u){HasResponse=!local,Effort=levels[(i/3)%4]};
        }).ToArray();
        Snapshot Session(string id,string parent,Call[] calls)=>new(new(id,"",id,id=="z"?"x":"y",parent,""),
            calls,[],[],Usage.Sum(calls.Select(c=>c.U)),0,null,null,null,0,now,0,[]);
        var main=Rows("z");var child=Rows("m");var leaf=Rows("a");
        var root=Session("z","",main);
        var middle=Session("m","z",[main[3],main[^1] with{At=now},..child]);
        var grandchild=Session("a","m",[child[6],main[3],..leaf]);
        var frame=new Frame("z",[grandchild,middle,root],3,"");
        var steps=new CallIndex(root,frame).Steps;
        Require(steps.Length==main.Length*3 && steps.Single(c=>c.Call.Response==child[6].Response).Source.Id=="m",
            "三代代理按源响应去重，编号和刷新次序不改变归属");
        var pinned=new CallIndex(middle,frame);
        var lastAgent=new CallIndex(grandchild,frame);
        Require(pinned.Steps.Length==child.Length+leaf.Length && pinned.Labels.Count==2 &&
            !pinned.Labels.ContainsKey("z") && lastAgent.Steps.Select(s=>s.Call).ToHashSet().SetEquals(leaf) &&
            lastAgent.Labels.Count==1 && lastAgent.Steps.All(s=>s.Agent==0),
            "单独查看子代理时仍核对上级的继承副本，祖先的步骤和标签不进入筛选");
        var delayed=frame with{All=[grandchild,middle]};
        var waiting=new CallIndex(middle,delayed);
        Require(waiting.Steps.Length==child.Length+leaf.Length+2 && !waiting.Matches(middle,frame) &&
            pinned.Matches(middle,frame with{All=[root with{Last=now.AddSeconds(2)},grandchild,middle]}) &&
            !pinned.Matches(middle,frame with{All=[root with{Calls=[]},grandchild,middle]}),
            "祖先日志缺失时不猜测继承，晚到或重读后重建明细，纯进度更新复用索引");
        foreach(int days in new[]{1,7,14,30}){
            bool Inside(Call c)=>c.At>=now.Date.AddDays(1-days) && c.At<=now;
            var rows=main.Concat(child).Concat(leaf).Where(Inside).ToArray();
            var report=new UsageReport(frame,days,now);
            var detail=new CallTotals(steps.Where(s=>Inside(s.Call)));
            long total=rows.Sum(c=>c.U.Total);
            int missing=rows.Count(c=>c.U.MissingTotals>0);
            var price=UsageCost.Sum(rows);
            Require(report.Count==rows.Length && report.Tokens.Total==total && report.Tokens.MissingTotals==missing &&
                report.Cost==price && detail.Count==rows.Length && detail.Cost==price && detail.Usage==report.Tokens &&
                report.Hours.Sum(d=>d.Sum())==total && report.MissingByHour.Sum(d=>d.Sum())==missing &&
                report.Buckets.Sum(b=>b.Count)==rows.Length && report.Buckets.Sum(b=>b.Tokens.Total)==total &&
                report.Buckets.Sum(b=>b.Cost.Usd)==price.Usd && report.Buckets.Sum(b=>b.Cost.Missing)==price.Missing &&
                report.Buckets.All(b=>b.Models.Sum(m=>m.Total)==b.Tokens.Total &&
                    b.Models.All(m=>m.Fresh+m.Cached+m.Output+m.Unsplit==m.Total)) &&
                report.Ranks.All(r=>r.Sum(g=>g.Tokens)==total && r.Sum(g=>g.Calls)==rows.Length &&
                    r.Sum(g=>g.MissingTotals)==missing && r.Sum(g=>g.Cost.Usd)==price.Usd &&
                    r.Sum(g=>g.Cost.Priced)==price.Priced && r.Sum(g=>g.Cost.Missing)==price.Missing),
                $"近 {days} 天跨页明细、时段、热力图和四种排行与独立原始请求一致");
        }
    }
    static void UsageRegression()
    {
        var day = new DateTime(2026, 1, 1);
        var calls = Enumerable.Range(1,4).Select(i =>
            new Call(day.AddHours(2), $"model-{i}", "test", $"response-{i}",
                new Usage(90*i, 60*i, 10*i, 3*i, 100*i))).ToArray();
        var bins = Buckets(calls,1,day.AddHours(3));
        Require(bins.Length==4 && bins[0].Count==0 && bins[2].Count==4 &&
            bins[2].Tokens==new Usage(900,600,100,30,1000), "按小时汇总及空时段");
        Require(bins[2].Models.Length==3 && bins[2].Models[0].Name=="model-4 (未记录)" &&
            bins[2].Models.Sum(m=>m.Total)==1000, "模型占比合并尾项");
        var weekly=Buckets(calls,7,day.AddHours(3));
        Require(weekly[6].Tokens==bins[2].Tokens && weekly[0].Start.Year==2025, "跨年日期和用量");

        var regular = calls[0] with { Model="gpt-6.3-astra", U=new(272000,200000,1000,800,273000) };
        var extended = regular with { U=new(272001,200000,1000,800,273001) };
        var missing=Usage.Read(JsonSerializer.SerializeToElement(new{input_tokens=272000,cached_input_tokens=200000,output_tokens=1000}));
        var zero=Usage.Read(JsonSerializer.SerializeToElement(new{output_tokens=1000,reasoning_output_tokens=0}));
        var unknown=Usage.Read(JsonSerializer.SerializeToElement(new{input_tokens=300,output_tokens=15}));
        var invalid=Usage.Read(JsonSerializer.SerializeToElement(new{input_tokens=2,cached_input_tokens=3,output_tokens=1}));
        var totalOnly=Usage.Read(JsonSerializer.SerializeToElement(new{total_tokens=330}));
        var noOutput=Usage.Read(JsonSerializer.SerializeToElement(new{input_tokens=20,cached_input_tokens=0}));
        var measuredZero=Usage.Read(JsonSerializer.SerializeToElement(new{input_tokens=0,cached_input_tokens=0,output_tokens=0,reasoning_output_tokens=0}));
        var totalStep=new CallStep(new("s","","","","",""),0,1,1,regular with{U=totalOnly},null,false,null);
        var totalOnlyCalls=new CallTotals([totalStep]);
        Require(totalOnlyCalls.Tokens==330 && totalOnlyCalls.Cost.Missing==1 && totalOnlyCalls.Hit<0 &&
            totalOnlyCalls.Body==null,"只有总量的记录保留实测 Token，不推算分项和价格");
        Require(new RequestSample("s","",regular.Model,0,0,9200,9000).For("s",totalStep.Call)==null &&
            new RequestSample("s","",regular.Model,0,0,9200,9000).For("s",totalStep.Call with{U=measuredZero})!=null,
            "未记录的输入输出不与零用量请求匹配，避免虚假计时和异常");
        var partial=Usage.Sum([totalOnly,noOutput,measuredZero]);
        Require(noOutput is {KnownInput:20,KnownOutput:null,MissingTotals:1} &&
            measuredZero is {KnownInput:0,KnownOutput:0,MissingTotals:0} &&
            partial is {KnownInput:null,KnownOutput:null,Total:330,MissingTotals:1} &&
            UI.Tokens(totalOnly.KnownInput)=="—" && UI.Tokens(measuredZero.KnownInput)=="0" &&
            UI.Recorded(0,1)=="—" && UI.Recorded(0,0)=="0" && UI.Recorded(330,1)=="≥330" &&
            UI.Recorded(1999,1)=="≥"+UI.K(1900) && UI.Recorded(1_999_900,1)=="≥"+UI.K(1_990_000),
            "缺少分项不冒充真实零值，有总量的步骤参与合计");
        var mixedBucket=Buckets([regular,regular with{Response="unknown",U=unknown}],1,day.AddHours(3))[2];
        Require(unknown.Hit<0 && invalid.Hit<0 && mixedBucket.Tokens.Hit<0 && mixedBucket.Tokens.Body==null &&
            mixedBucket.Cost.Missing==1 && mixedBucket.Models is [{Unsplit:272300,Fresh:0,Cached:0}],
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
        var costBins=Buckets([regular,sol with{Response="sol"},calls[0] with{Response="other"}],1,day.AddHours(3));
        Require(costBins[2].Cost==mixed && costBins[2].Models.Sum(m=>m.Fresh+m.Cached+m.Output)==
            costBins[2].Tokens.Total,"时段价格和模型分段同源");
        var previous=sol with{At=day.AddMinutes(-1),Response="past"};
        var later=regular with{At=day.AddHours(3.5),Response="later"};
        var childCall=regular with{Response="child-call",U=unknown,Effort="high"};
        var main=new Snapshot(new("main","","主","项目","",""),[previous,regular,later],
            [new("test",day.AddHours(2),4000,0,0,400,2)],[],regular.U,0,null,null,null,0,day,0,[]);
        var child=main with{Info=new("child","","子","项目","main",""),Calls=[regular with{Turn="prior"},childCall],
            Turns=[new("test",day.AddHours(2),2000,900,0,100,1)]};
        var family=new Frame("main",[main,child],2,"");
        var clock=day.AddHours(3);
        var report=new UsageReport(family,1,clock);
        Require(report.Count==2 && report.Cost==UsageCost.Sum([regular,childCall]) &&
            report.Cost.Missing==1 && report.Tokens.Hit<0 && report.Tokens.Body==null &&
            report.Buckets[2].Cost==report.Cost && report.Hours[0].Sum()==report.Tokens.Total &&
            report.Peak==report.Tokens.Total && report.Ranks.All(set=>set.Sum(x=>x.Calls)==2 &&
                set.Sum(x=>x.Tokens)==report.Tokens.Total && set.Sum(x=>x.Cost.Usd)==report.Cost.Usd &&
                set.Sum(x=>x.Cost.Missing)==1),"统计继承去重、缺失值和四种排行守恒");
        Require(report.Models is [{Profile.Effort:"high",Speed:50,Median:900,Count:1}],
            "跨日多模型轮次排除，主子会话同名轮次不串用");
        Require(report.Matches(family with{All=[main with{Messages=[new(1,2,3)]},child]},1,clock) &&
            !report.Expired(clock) && report.Expired(clock.AddHours(1)) && report.Expired(clock.AddDays(1)) &&
            !report.Matches(family,7,clock) && !report.Matches(family,1,later.At) &&
            !report.Matches(family with{All=[main,child with{Turns=[]}]},1,clock) &&
            !report.Matches(family with{All=[main with{Calls=[regular]},child]},1,clock) &&
            !report.Matches(family with{MissingFiles=1},1,clock),"正文不重算汇总，跨时段、晚到记录与索引变化要刷新");
        var week=new UsageReport(family,7,later.At);
        Require(week.Count==4 && week.Hours[5][23]==previous.U.Total && week.Buckets.Sum(b=>b.Count)==4 &&
            week.Cost==UsageCost.Sum([previous,regular,later,childCall]),"跨年用量按本地日期入桶，未来记录到点后可见");
        var reversed=family with{All=[child,main]};
        var reordered=new UsageReport(reversed,1,clock);
        Require(reordered.Ranks[3].Single(r=>r.Name=="主").Cost==UsageCost.ForCall(regular) &&
            reordered.Ranks[3].Single(r=>r.Name=="子").Cost==UsageCost.ForCall(childCall) &&
            reordered.Cost==report.Cost,"子会话先刷新时，继承记录仍归属主会话");
        var replay=new CallIndex(main,reversed).Steps;
        Require(replay.Count(x=>x.Call.Response==regular.Response)==1 &&
            replay.Single(x=>x.Call.Response==regular.Response).Source.Id=="main" &&
            new CallTotals(replay).Cost==week.Cost,"任务明细与历史统计对继承响应只计一次");
        var partialRows=new[]{regular,regular with{Response="only",U=totalOnly},
            sol with{Response="partial",U=noOutput},sol with{Response="zero",U=measuredZero}};
        var incomplete=main with{Calls=partialRows,Turns=[]};
        var known=new UsageReport(new("main",[incomplete],1,""),1,clock);
        var subtotal=new CallTotals(new CallIndex(incomplete,null).Steps);
        Require(known.Count==4 && known.Tokens==subtotal.Usage && known.Tokens.Total==273330 &&
            known.Tokens.MissingTotals==1 && known.Cost==subtotal.Cost && known.Cost.Missing==2 &&
            known.Hours[0][2]==273330 && known.MissingByHour[0][2]==1 &&
            known.Buckets[2].Tokens==known.Tokens && known.Buckets[2].Cost==known.Cost &&
            known.Ranks.All(r=>r.Sum(x=>x.MissingTotals)==1 && r.Sum(x=>x.Tokens)==273330),
            "部分总量的统计、排行、热力图和当前任务汇总保持一致");
        var paced=main with{
            Calls=[regular,regular with{Response="zero",Turn="zero",U=measuredZero},
                regular with{Response="missing",Turn="missing",U=noOutput}],
            Turns=[new("test",clock,4000,200,0,1000,1),new("zero",clock,1000,0,0,0,1),
                new("missing",clock,2000,-1,0,null,1)]};
        var stats=new UsageReport(new("main",[paced],1,""),1,clock);
        Require(stats.Models is [{Count:3,Speed:200,Median:100}] && Turn.AverageSpeed(paced.Turns)==200 &&
            Turn.AverageSpeed([paced.Turns[1]])==0 && Turn.AverageSpeed([paced.Turns[2]])<0,
            "会话和模型轮均速对真实零值计入时长，缺失输出整轮排除");
        double[] series=[100,10,-1,double.NaN,0,20,double.PositiveInfinity,30];
        Require(UI.Recent(series,4,x=>x).SequenceEqual([10d,0,20,30]) &&
            UI.Recent(paced.Turns,18,t=>t.Ttft).SequenceEqual([200d,0]),
            "首字和速度从尾部取有效样本，保留先后顺序和零值");
        TipMotionRegression();
        var longModel=calls[0] with{Model="gpt-example-very-long-model-name-2026-12",Effort="persistent"};
        var dense=Buckets([longModel,calls[1],calls[2]],1,day.AddHours(3));
        foreach(var size in new[]{new Size(470,390),new Size(470,320)}){
            var sample=new UsageTrend(dense,true,null,false){VerticalAlignment=VerticalAlignment.Bottom};
            var panel=new Grid{Children={sample,sample.Details}};
            panel.Measure(size);panel.Arrange(new Rect(size));panel.UpdateLayout();
            sample.Chart.InspectPoint(new Point(sample.Chart.SampleX(2),80));
            panel.UpdateLayout();
            var level=Elements(sample.Details).OfType<TextBlock>().Single(e=>e.Text==" (持续)");
            Require(level.ActualWidth>0 && level.ActualWidth>=level.DesiredSize.Width-.01 &&
                level.TranslatePoint(new Point(level.ActualWidth,level.ActualHeight),panel).X<=size.Width,
                "趋势浮卡保留长模型名后的思考档位 "+size);
            sample.Chart.InspectAt(-1);
        }
        // 图表停在视口上部，空时段蓝点在零线，浮卡仍应在整个行程内随鼠标移动。
        foreach(double height in new[]{496d,322d}){
            var trend=new UsageTrend(dense,true,null,false){VerticalAlignment=VerticalAlignment.Top};
            var panel=new Grid{Children={trend,trend.Details}};
            var size=new Size(470,height);
            panel.Measure(size);panel.Arrange(new Rect(size));panel.UpdateLayout();
            var chart=trend.Chart;
            var card=(Border)trend.Details.Children[0];
            double Top(double x,double y){
                chart.InspectPoint(new Point(x,y));
                panel.UpdateLayout();
                var pos=card.TranslatePoint(new Point(),chart);
                var bounds=trend.CardBounds;
                Require(bounds.Height>0 && pos.Y+chart.TranslatePoint(new Point(),panel).Y+bounds.Height<=height &&
                    !bounds.Contains(chart.TranslatePoint(chart.MarkerAt(x),card)) &&
                    !bounds.Contains(chart.TranslatePoint(new Point(x,y),card)),"上部趋势图浮卡避让指针、蓝点和下边界");
                return pos.Y;
            }
            double x=chart.SampleX(1),start=Top(x,20),last=start;
            for(int y=30;y<=110;y+=10){
                double current=Top(x,y);
                Require(current>last+1,"图表在视口上部时空时段跟随纵向移动");
                last=current;
            }
            Require(last-start>25 && Math.Abs(Top(x,20)-start)<.01,"浮卡沿同一路径折返");
            foreach(int i in new[]{1,2,1,2,3})
                Require(Top(chart.SampleX(i),60)>chart.ActualHeight+24,"上部图表跨高峰不翻边或遮挡横轴");
            trend.Chart.InspectAt(-1);
        }
        foreach (var data in new[]{ bins, weekly, Buckets([],1,day) })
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
            var chart=trend.Chart;
            double left=chart.SampleX(0),step=chart.SampleX(1)-left;
            if(data.Length==1){
                chart.InspectAt(10);
                Require(trend.Selected==0 && trend.MarkerX==left,"今天只有一个时段时固定到唯一采样点");
                chart.InspectAt(-1);
                continue;
            }
            double BottomAt(double y){
                chart.InspectPoint(new Point(left,y));
                host.UpdateLayout();
                return card.TranslatePoint(new Point(0,card.ActualHeight),host).Y;
            }
            Require(BottomAt(110)-BottomAt(20)>30 && trend.Selected==0,
                "同一空时段内纵向移动时，浮卡跟随指针");
            foreach(double sample in new[]{.1,.4,.6,1.8,2.4,1.2,.1}){
                double x=left+sample*step;
                chart.InspectPoint(new Point(x,chart.ActualHeight*.62));
                host.UpdateLayout();
                Require(trend.Selected==(int)Math.Round(sample) && Math.Abs(trend.MarkerX-x)<.001,
                    "时段读数吸附最近样本，蓝点连续跟随鼠标和折返");
                var marker=chart.TranslatePoint(chart.MarkerAt(x),card);
                Require(!new Rect(card.RenderSize).Contains(marker),"浮卡不遮住蓝点");
            }
            chart.InspectAt(-1);
        }
        ReportViewport();
    }

    static void TipMotionRegression()
    {
        var sweep=new UsageTrend.Sweep(0);
        Require(sweep.Passing(20,.01),"快扫先显示摘要");
        sweep.Changed();
        Require(sweep.Passing(0,.01) && !sweep.Passing(0,.09),"扫动折返后停留自动展开");
        var slow=new UsageTrend.Spring();
        slow.Reset(54);
        var fast=slow;
        for(int i=0;i<3;i++)slow.Move(172,49,1d/60);
        for(int i=0;i<6;i++)fast.Move(172,49,1d/120);
        Require(Math.Abs(slow.Value-fast.Value)<.01 && slow.Value is >54 and <172,
            "浮卡展开在不同刷新率下按相同时间推进");
        double turning=fast.Value;
        fast.Move(54,57,.001);
        Require(fast.Value>turning && fast.Value-turning<2,"浮卡反向时延续当前速度");
        for(int i=0;i<40;i++){
            fast.Move(54,57,1d/120);
            Require(fast.Value is >=54 and <=172,"折返时高度不越界");
        }
        Require(fast.Value==54 && fast.Velocity==0,"浮卡停稳后结束动画");
    }

    static void ReportViewport()
    {
        var frame=Demo.Create();
        bool original=UI.Dark;
        foreach(bool dark in new[]{false,true})
        foreach(double scale in new[]{1d,1.25,1.5,2}){
            UI.Dark=dark;
            var ui=new Panels(new(),()=>{},()=>{}){Tab=2,Days=30};
            var dashboard=ui.Dashboard(frame);
            var root=new Border{Child=Motion.Frame(dashboard),UseLayoutRounding=true,SnapsToDevicePixels=true};
            VisualTreeHelper.SetRootDpi(root,new DpiScale(scale,scale));
            var viewer=Panels.Viewer(dashboard);
            var chart=ui.HistoryChart!;
            DependencyObject? node=chart;
            while(node!=null && node is not UsageTrend)node=VisualTreeHelper.GetParent(node);
            var trend=node as UsageTrend??throw new InvalidOperationException("统计页缺少趋势图");
            var card=(Border)trend.Details.Children[0];
            foreach(var size in new[]{Panels.DashboardSize(1200,800),Panels.DashboardSize(604,444)}){
                root.Measure(size);root.Arrange(new Rect(size));root.UpdateLayout();
                viewer.ScrollToVerticalOffset(156.25);root.UpdateLayout();
                double y=((FrameworkElement)viewer.Content).TranslatePoint(new Point(),viewer).Y;
                Require(Math.Abs(y+156.25)<.01,"统计内容平移保留小数 "+scale+" "+size);
                double CardLeft(double x){
                    chart.InspectPoint(new Point(x,chart.ActualHeight*.6));
                    root.UpdateLayout();
                    return card.TranslatePoint(new Point(),viewer).X;
                }
                double center=chart.ActualWidth/2;
                Require(Math.Abs(CardLeft(center-4)-CardLeft(center+4))<=9,
                    "统计浮卡经过图表中线时不横跳 "+scale+" "+size);
                foreach(int i in new[]{0,14,15,29,0,29}){
                    var mouse=new Point(chart.SampleX(i),chart.ActualHeight*.55);
                    chart.InspectPoint(mouse);root.UpdateLayout();
                    var start=card.TranslatePoint(new Point(),viewer);
                    var end=card.TranslatePoint(new Point(card.ActualWidth,card.ActualHeight),viewer);
                    var bounds=new Rect(card.RenderSize);
                    Require(start.Y>=0 && end.Y<=viewer.ViewportHeight+1 && start.X>=0 && end.X<=viewer.ViewportWidth+1 &&
                        !bounds.Contains(chart.TranslatePoint(mouse,card)) &&
                        !bounds.Contains(chart.TranslatePoint(chart.MarkerAt(mouse.X),card)),
                        "统计浮卡完整显示并避让指针和蓝点 "+scale+" "+size+" "+start+" "+end);
                }
                var bar=(System.Windows.Controls.Primitives.ScrollBar)viewer.Template.FindName("PART_VerticalScrollBar",viewer);
                var thumb=((System.Windows.Controls.Primitives.Track)bar.Template.FindName("PART_Track",bar)).Thumb;
                var at=thumb.TranslatePoint(new Point(thumb.ActualWidth*.5,thumb.ActualHeight*.5),root);
                Require(VisualTreeHelper.HitTest(root,at)?.VisualHit is {} hit && thumb.IsAncestorOf(hit),"统计滚动条命中");
                var image=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(size.Width*scale),
                    (int)Math.Ceiling(size.Height*scale),96*scale,96*scale,PixelFormats.Pbgra32);
                image.Render(root);
                chart.InspectAt(-1);
                viewer.ScrollToBottom();root.UpdateLayout();
                Require(viewer.ScrollableHeight>500 && Math.Abs(viewer.VerticalOffset-viewer.ScrollableHeight)<.01,
                    "30 天热力图和模型表现能滚到底");
            }
        }
        UI.Dark=original;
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
        var current=data.Current!;
        var longCall=current.Latest! with{Model="gpt-example-very-long-model-name-2026-12",Effort="persistent"};
        var timing=new RequestSample(current.Info.Id,"",longCall.Model,longCall.U.Input,longCall.U.Output,65432,2100);
        data=data with{All=[current with{Calls=[..current.Calls[..^1],longCall]}],
            Timings=new Dictionary<string,RequestSample>{{longCall.Response,timing}}};
        bool theme=UI.Dark;
        foreach(bool dark in new[]{false,true})
        foreach(double scale in new[]{1d,1.25,1.5,2}){
            UI.Dark=dark;
            var panel=new Panels(new(),()=>{},()=>{}){Tab=1};
            var dashboard=panel.Dashboard(data);
            var root=new Border{Child=Motion.Frame(dashboard),UseLayoutRounding=true,SnapsToDevicePixels=true};
            VisualTreeHelper.SetRootDpi(root,new DpiScale(scale,scale));
            var scroll=Panels.Viewer(dashboard);
            var normal=Panels.DashboardSize(1200,800);
            Require(normal==new Size(644,616),"常规窗口采用紧凑尺寸");
            foreach(var size in new[]{normal,Panels.DashboardSize(604,444),normal}){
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
                var grid=(Grid)((Border)visible[0]).Child;
                var number=grid.Children.OfType<CallTable.NumberCell>().First(c=>c.Visibility==Visibility.Visible);
                var center=number.TranslatePoint(new Point(number.ActualWidth*.5,number.ActualHeight*.5),root);
                Require(number.Text.Length>0 && number.ToolTip!=null && VisualTreeHelper.HitTest(root,center)?.VisualHit==number,
                    "缩放后数字列可命中提示 "+scale+" "+size);
                var identity=(Viewbox)grid.Children.Cast<UIElement>().Single(c=>Grid.GetColumn(c)==2);
                var model=(Grid)((Border)identity.Child).Child;
                var level=(TextBlock)((Border)model.Children[1]).Child;
                Require(level.Text==UI.Level("persistent") && level.ActualWidth>0 &&
                    level.TranslatePoint(new Point(level.ActualWidth,0),grid).X<=identity.TranslatePoint(new Point(identity.ActualWidth,0),grid).X+1,
                    "长模型名保留思考档位 "+scale+" "+size);
                var image=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(size.Width*scale),
                    (int)Math.Ceiling(size.Height*scale),96*scale,96*scale,PixelFormats.Pbgra32);
                image.Render(root);
                void Press(FrameworkElement e){
                    e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
                        {RoutedEvent=UIElement.MouseLeftButtonUpEvent});
                    root.UpdateLayout();
                }
                Press(visible[0]);
                var table=(CallTable)Panels.Pages(dashboard).Body(1)!;
                var texts=Elements(table).OfType<TextBlock>().Where(t=>t.ActualWidth>0).ToArray();
                var effort=texts.Single(t=>t.Text==" (持续)");
                var total=texts.Single(t=>t.Text==$"总计 {longCall.U.Total:N0} Token");
                var duration=texts.Single(t=>t.Text.StartsWith("本步耗时  "));
                var close=Elements(table).OfType<Border>().Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)=="收起详情");
                double Left(FrameworkElement e)=>e.TranslatePoint(new Point(),root).X;
                double Right(FrameworkElement e)=>Left(e)+e.ActualWidth;
                var button=close.TranslatePoint(new Point(close.ActualWidth/2,close.ActualHeight/2),root);
                Require(effort.ActualWidth>0 && Right(effort)<=Left(total) && Right(total)<=Left(duration) &&
                    Right(duration)<=Left(close) && Right(close)<=size.Width &&
                    VisualTreeHelper.HitTest(root,button)?.VisualHit is {} target && (target==close || close.IsAncestorOf(target)),
                    "窄屏详情保留思考档位、总量和耗时，关闭按钮可点 "+scale+" "+size);
                image.Render(root);
                Press(close);
                Require(!table.DetailsOpen,"缩放后关闭单步详情");
            }
        }
        UI.Dark=theme;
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
        var index=new CallIndex(s,frame);
        Require(index.Matches(s with{Last=at.AddSeconds(1),Tools=500},frame) &&
            !index.Matches(open,frame) && !index.Matches(s with{Calls=[second,first,other]},frame) &&
            !index.Matches(s,frame with{Timings=null}),"无关进度复用索引，忙闲、同长度更正和计时变化必须重建");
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
        string[] Readings()=>Elements(Find("主 第 66 步")).OfType<CallTable.NumberCell>().Select(t=>t.Text).ToArray();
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
        Require(panel.Page==1 && table.Inspected?.Response=="r35","翻页选中下一页首条");
        Click("下一页");
        Require(panel.Page==2 && table.VisibleCount==6 && table.Inspected?.Response=="r5" &&
            !Find("下一页").IsEnabled,"尾页不残留上一页记录");
        Click("上一页");Click("上一页");
        Require(panel.Page==0 && table.Inspected?.Response=="r65" && !Find("上一页").IsEnabled,"连续返回首页");
        Click("下一页");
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
        var firstLine=Find("主 第 34 步");
        var viewport=table.Viewer;
        viewport.ScrollToVerticalOffset(280);root.UpdateLayout();
        var reading=Find("主 第 25 步");
        double Position()=>reading.TranslatePoint(new Point(),viewport).Y;
        double before=Position();
        Require(before>0 && before<viewport.ViewportHeight && reading.Child!=null,"长轮滚动后实际内容可见");
        family[2]=sub with{Calls=[..sub.Calls,Entry(60) with{Response="agent-new",Turn="same"}]};
        Layout();root.UpdateLayout();
        Require(firstLine==Find("主 第 34 步") && table.DetailsOpen && Math.Abs(Position()-before)<1 &&
            table.ExpandedSteps==34 && table.Pending==1,"其他代理更新不重建长轮或挤走当前读到的步骤");
        var oldTimings=timings;
        timings=new(){{"r33",new("other","other","gpt-6.3-astra",100,12,4567,1250)}};
        Layout();
        Require(table.DetailsOpen && firstLine==Find("主 第 34 步") &&
            Elements(firstLine).OfType<CallTable.NumberCell>().Any(t=>t.Text==$"{1.25:0.00}s") &&
            Elements(table).OfType<TextBlock>().Any(t=>t.Text==$"本步耗时  {4.57:0.00}s"),"保留展开区时晚到计时刷新行和固定详情");
        var oldRoot=s;
        s=s with{Calls=[..s.Calls,Entry(61) with{Turn="same",Effort="high"}]};
        Layout();root.UpdateLayout();
        Require(table.DetailsOpen && table.ExpandedSteps==35 && firstLine==Find("主 第 34 步") &&
            reading==Find("主 第 25 步") && Math.Abs(Position()-before)<1,"同轮追加保留固定详情、阅读位置和原行");
        viewport.ScrollToBottom();root.UpdateLayout();
        Require(Find("主 第 1 步").Child is {Visibility:Visibility.Visible},"展开轮滚动到底时末步已绘制");
        s=oldRoot;family[2]=sub;timings=oldTimings;
        Layout();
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
        panel.Page=0;
        panel.Dashboard(Data(),false,dashboard,reopening:true);root.UpdateLayout();
        Require(table==Panels.Pages(dashboard).Body(1) && table.Inspected?.Response=="r50" && table.VisibleCount==30 &&
            !table.DetailsOpen && table.Pending==0 && table.Viewer.VerticalOffset==0,"重开明细复用界面但清空临时筛选");
        family=[];
        s=s with{Calls=Enumerable.Range(0,65).Select(i=>Entry(i) with{Turn=$"turn{i}"}).ToArray()};
        Layout();Click("按轮查看");Click("下一页");Click("主 第 35 轮");Click("主 第 35 步");
        var oldStep=Find("主 第 35 步");
        s=s with{Calls=[..s.Calls,Entry(80) with{Turn="turn34"}]};
        Layout();
        Require(table.ExpandedSteps==2 && table.DetailsOpen && panel.Page==0 &&
            Find("主 第 35 步")==oldStep && Find("主 第 66 步").Child!=null,"翻页后的展开轮收到新步骤仍可见");
        Click("下一页");table.Viewer.ScrollToBottom();root.UpdateLayout();
        Require(Find("主 第 6 轮").Child is {Visibility:Visibility.Visible},"按轮翻页后滚动到底，显示对应的末轮");
        Click("下一页");Click("上一页");Click("上一页");
        Require(Find("主 第 35 轮").Child is {Visibility:Visibility.Visible} && table.Expanded==null &&
            !table.DetailsOpen,"回到首轮时复用正确的轮次标题并收起旧详情");
        Click("下一页");
        table.Viewer.ScrollToBottom();root.UpdateLayout();Click("主 第 6 轮");
        table.Viewer.ScrollToTop();root.UpdateLayout();
        s=s with{Calls=[..s.Calls,Entry(81) with{Turn="turn5"}]};
        Layout();
        Require(panel.Page==1 && table.Expanded==null && table.Viewer.VerticalOffset==0,
            "已滚出视口又未固定的旧轮有新步骤时不跳页");
        // 未满页时补入时间居中的代理，原末行随之下移，展开区不能换成另一个控件。
        s=oldRoot;
        family=[Agent("newer",s.Info.Id,Entry(63))];
        panel.Page=0;Layout();Click("主 第 1 轮");
        table.Viewer.ScrollToVerticalOffset(300);root.UpdateLayout();
        reading=Find("主 第 25 步");before=Position();
        family=[..family,Agent("middle",s.Info.Id,Entry(57))];
        Layout();root.UpdateLayout();
        Require(table.ExpandedSteps==30 && reading==Find("主 第 25 步") && Math.Abs(Position()-before)<1,
            "子代理补入未满页的中间位置时，保留展开末轮和阅读位置");
        // 另一个标签收起后重开，再进入缓存的明细页也必须回到最新步骤。
        panel.Tab=4;
        panel.Dashboard(Data(),false,dashboard,reopening:true);root.UpdateLayout();
        panel.Tab=1;
        panel.Dashboard(Data(),true,dashboard);root.UpdateLayout();
        Require(table==Panels.Pages(dashboard).Body(1) && table.Expanded==null && table.Inspected!=null &&
            table.Viewer.VerticalOffset==0 && table.Pending==0,"重开其他标签后明细不保留旧展开区");
        panel.Tab=2;
        var historyFrame=Data();
        panel.Dashboard(historyFrame,false,dashboard);root.UpdateLayout();
        var oldViewer=Panels.Viewer(dashboard);
        panel.Dashboard(historyFrame,false,dashboard,reopening:true);root.UpdateLayout();
        Require(Panels.Viewer(dashboard)==oldViewer,"同一份统计快照复用视口");
        panel.Tab=4;
        s=s with{Calls=[..s.Calls,Entry(90)]};
        panel.Dashboard(Data(),false,dashboard,reopening:true);root.UpdateLayout();
        Require(!Panels.Pages(dashboard).Has(2),"重开时丢弃过期统计，防止下一次切页显示旧读数");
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
        Require(view.ActiveId=="s0" && view.Count==15 && rows.Count>1 && rows.Count<15,"当前会话单列无重复");
        var first=rows[0];
        view.Viewer.ScrollToVerticalOffset(125);view.UpdateLayout();
        frame=frame with{All=[..all.Take(15),all[15] with{Last=now,Started=now}]};
        Draw();
        Require(frame.NextStatusChange(now.Ticks)==now.AddMinutes(10).Ticks &&
            frame.NextStatusChange(now.AddMinutes(10).Ticks)==long.MaxValue,"无新日志的进行中会话仅在到期时触发一次刷新");
        Require(rows[0]==first && view.Viewer.VerticalOffset>120,"滚动浏览时活动变化不重排行");
        first.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
            {RoutedEvent=UIElement.MouseLeftButtonUpEvent});
        Require(opened=="s1" && view.ActiveId=="s0","固定子代理不改变当前聊天");
        frame=frame with{Active="s1",All=all[1..]};Draw();
        Require(view.ActiveId=="s1" && view.Count==14 && !rows.Cast<Border>().Any(row=>
            System.Windows.Automation.AutomationProperties.GetName(row).StartsWith("会话 1，")),"切换聊天清除旧行");
        frame=new("s0",Enumerable.Range(0,175).Select(Item).ToArray(),175,"");Draw();
        Require(view.Count==174 && rows.Count<16 && view.Viewer.ScrollableHeight>8500,"长列表按视口创建会话内容");
        view.Viewer.ScrollToBottom();view.UpdateLayout();
        var last=(Border)rows[rows.Count-1];
        Require(last.Child is {Visibility:Visibility.Visible} &&
            System.Windows.Automation.AutomationProperties.GetName(last).StartsWith("会话 174，"),"跳到末尾后显示正确会话");
        last.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
            {RoutedEvent=UIElement.MouseLeftButtonUpEvent});
        Require(opened=="s174","滚动后点击末行打开对应会话");
        view.Viewer.ScrollToTop();view.UpdateLayout();
        Require(((Border)rows[0]).Child is {Visibility:Visibility.Visible} && !rows.Cast<Border>().Any(row=>
            System.Windows.Automation.AutomationProperties.GetName(row).StartsWith("会话 174，")),"回到顶部重新显示首行并回收屏外布局");
        for(int i=0;i<24;i++){
            view.Viewer.ScrollToVerticalOffset(i*365);view.UpdateLayout();
            Require(rows.Count is >0 and <16,"反复滚动后只保留视口附近的会话内容");
        }
        Border Reading()=>rows.Cast<Border>().First(row=>row.TranslatePoint(new Point(),view.Viewer).Y>=-1);
        var reading=Reading();
        string title=System.Windows.Automation.AutomationProperties.GetName(reading);
        size=new(498,575);Draw();
        Require(Reading()==reading && System.Windows.Automation.AutomationProperties.GetName(Reading())==title,
            "改变窗口行数后保留可见会话及对应控件");
        view.Viewer.ScrollToBottom();view.UpdateLayout();
        size=new(498,408);Draw();
        Require(Math.Abs(view.Viewer.VerticalOffset-view.Viewer.ScrollableHeight)<1,"缩小窗口时末行仍然可见");
        view.Viewer.ScrollToTop();view.UpdateLayout();
        view.Update(frame,null,true);view.UpdateLayout();
        Require(System.Windows.Automation.AutomationProperties.GetName(rows[0]).StartsWith("会话 1，子代理 · 会话 0"),
            "滚动复用后子代理仍显示正确的上级会话");
        frame=new("",[],0,"");Draw();
        Require(view.ActiveId==null && rows.Count==0,"会话列表空状态");

        var local=new SessionList(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Hidden},id=>opened=id,true);
        var source=Item(0);
        var agent=Item(1) with{
            Info=new("s1","","核对缓存命中","Project-A","s0",""),
            Calls=[new(now,"gpt-6.3-astra","one","sample",source.Total){Effort="persistent"}]
        };
        var results=new Frame("",[source,agent,..all.Skip(2)],16,"");
        local.Update(results,null,true);
        void Arrange(){
            local.Measure(size);local.Arrange(new Rect(size));local.UpdateLayout();
        }
        Arrange();
        var field=Elements(local).OfType<TextBox>().SingleOrDefault();
        Require(field!=null && !Elements(view).OfType<TextBox>().Any(),"独立窗口提供搜索，嵌入面板保持宿主输入焦点");
        field!.Text=" project-a 缓存  ASTRA ";Arrange();
        Require(local.Count==1 && local.Rows.Children.Count==1 && local.Viewer.VerticalOffset==0,
            "中英文关键词可跨标题、项目和模型查找");
        void Press(string label){
            var control=Elements(local).OfType<Border>().Single(b=>
                System.Windows.Automation.AutomationProperties.GetName(b)==label);
            control.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
                {RoutedEvent=UIElement.MouseLeftButtonUpEvent});
            Arrange();
        }
        Press("主会话");
        Require(local.Count==0 && Elements(local).OfType<TextBlock>().Any(t=>t.Text=="没有匹配的会话"),
            "会话类型与关键词叠加，空结果能与空历史区分");
        Press("子代理");
        field.Text="持续 会话 0";Arrange();
        Require(local.Count==1,"可按上级标题和显示档位查找子代理");
        local.Rows.Children[0].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
            {RoutedEvent=UIElement.MouseLeftButtonUpEvent});
        Require(opened=="s1","过滤后点击命中对应的子代理");
        Press("清空搜索");
        Require(field.Text=="" && local.Count==1,"清空输入保留会话类型");
        Press("全部");
        local.Viewer.ScrollToVerticalOffset(160);Arrange();
        var anchor=local.Rows.Children[4];
        double y=anchor.TranslatePoint(new Point(),local).Y;
        var fewer=results with{All=results.All.Where(s=>s.Info.Id!="s0").ToArray()};
        local.Update(fewer,"s1",false);Arrange();
        Require(local.Rows.Children[3]==anchor && Math.Abs(anchor.TranslatePoint(new Point(),local).Y-y)<2,
            "上方会话移除时按原行保持阅读位置");
    }

    static void SessionKeysRegression()
    {
        var app=Application.Current;
        var shutdown=app.ShutdownMode;
        var dark=UI.Dark;
        var window=DashboardWindow.Create(true);
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        try{
            window.WindowStartupLocation=WindowStartupLocation.Manual;
            window.Left=window.Top=-16000;
            window.ShowActivated=window.ShowInTaskbar=false;
            window.Show();
            window.UpdateLayout();
            var find=ApplicationCommands.Find;
            Require(find.CanExecute(null,window) && find.InputGestures.OfType<KeyGesture>().Any(g=>
                g.Key==Key.F && g.Modifiers==ModifierKeys.Control),"独立窗口支持 Ctrl+F");
            find.Execute(null,window);
            window.UpdateLayout();
            var view=Elements(window).OfType<SessionList>().Single();
            var box=Elements(view).OfType<TextBox>().Single();
            bool Press(UIElement element,Key key){
                var e=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(window),Environment.TickCount,key)
                    {RoutedEvent=Keyboard.PreviewKeyDownEvent};
                element.RaiseEvent(e);
                if(!e.Handled){e.RoutedEvent=Keyboard.KeyDownEvent;element.RaiseEvent(e);}
                window.UpdateLayout();
                return e.Handled;
            }
            box.Text="没有这条记录";
            find.Execute(null,box);
            Require(box.SelectedText==box.Text && Press(box,Key.Escape) && box.Text=="" &&
                window.IsVisible && view.Count>0,"再次查找选中现有关键词，Esc 先清空");
            box.Text="gpt";
            Require(view.Count>0 && Press(box,Key.Down) && Press(view.Rows.Children[0],Key.Escape) &&
                box.Text=="" && FocusManager.GetFocusedElement(window)==box && window.IsVisible,
                "在结果行按 Esc 清空搜索并返回输入框");
            Require(Press(box,Key.Down) && Press(view.Rows.Children[0],Key.End) &&
                view.Viewer.VerticalOffset>=view.Viewer.ScrollableHeight-1,"向下进入结果，End 跳到最后一行");
            Require(Press(view.Rows.Children[^1],Key.Enter) &&
                FocusManager.GetFocusedElement(window) is Border tab &&
                System.Windows.Automation.AutomationProperties.GetName(tab)=="概览","打开会话后焦点离开隐藏的搜索页");
        }finally{
            window.Close();
            app.ShutdownMode=shutdown;
            UI.Dark=dark;
        }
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

    static void EditorRegression()
    {
        var data=Demo.Create();
        var prefs=new Preferences();
        Panels ui=null!;
        DockPanel? dock=null;
        void Refresh()=>dock=(DockPanel)ui.Dashboard(data,false,dock);
        ui=new Panels(prefs,Refresh,()=>{}){Tab=4};
        Refresh();
        var root=Motion.Frame(dock!);
        var size=Panels.DashboardSize(604,444);
        void Layout(){root.Measure(size);root.Arrange(new Rect(size));root.UpdateLayout();}
        Layout();
        var options=ui.Options!;
        void Click(string name){
            var button=Elements(options).OfType<Border>().Single(b=>b.IsHitTestVisible && b.ActualWidth>0 &&
                System.Windows.Automation.AutomationProperties.GetName(b)==name);
            Require(button.IsEnabled,"布局编辑按钮可用 "+name);
            button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
                {RoutedEvent=UIElement.MouseLeftButtonUpEvent});
            Layout();
        }
        Click("结构");Click("添加会话用量");Click("6 栏");Click("前移会话用量");
        Require(prefs.Layout.Visible("metrics")[3]=="tokens" && prefs.Layout.Span("tokens")==6,
            "指标卡增补、调宽与移动");
        Click("下移指标卡");Click("常规");Click("模型");Click("结构");Click("撤销");
        Require(prefs.Slots.Last()=="模型" && prefs.Layout.Visible("overview")[0]=="metrics",
            "撤销模块排序不覆盖常规页新选择");
        Click("编辑调用明细");Click("上移费用");Click("速度，已开启");
        Click("编辑状态栏");Click("上移模型");Click("布局预设");Click("保存当前布局");
        var saved=prefs.Presets.Single();
        Require(saved.Layout.Visible("steps")[^2]=="cost" && !saved.Layout.Shows("steps","speed")
            && saved.Slots[2]=="模型","明细自选列与状态栏同步存为预设");
        Click("应用极简聚焦");Click("应用布局 1");
        Require(saved.Matches(prefs) && prefs.Layout.Span("tokens")==6,"切换预设后还原自定义布局");
        Click("结构");Click("编辑概览");Click("还原本页");
        Require(prefs.Layout.SamePage(new(),0) && !prefs.Layout.Shows("steps","speed"),
            "页面还原保留其他页面的选择");
    }

    static void LayoutRegression(Frame sample)
    {
        var legacy=Preferences.Parse("""{"Slots":["模型","首字"],"LastTab":3}""");
        Require(legacy.LastTab==3 && legacy.Slots.SequenceEqual(["模型","首字"]) &&
            legacy.Layout.Visible("metrics").Length==4 && legacy.Presets.Length==0,"旧偏好沿用状态栏和默认面板");
        var clean=Preferences.Parse("""
            {"Layout":{"Groups":{"overview":["quota",null,"bad","quota","context"],"unknown":[],
              "metrics":null,"steps":["speed","ttft"],"sessions":["current"],"sessionFields":[]},
              "Widths":{"speed":6,"ttft":-1,"bad":4}},"Presets":[null,{"Layout":null}]}
            """);
        Require(clean.Layout.Visible("overview").SequenceEqual(["quota","context"]) &&
            clean.Layout.Shows("steps","input") && clean.Layout.Shows("sessions","list") &&
            clean.Layout.Visible("sessionFields").Length==0 && clean.Layout.Span("speed")==6 &&
            clean.Layout.Span("ttft")==3 && clean.Presets.Length==0,"异常布局逐组修复，保留有效次序和可选空组");
        var saved=PanelLayout.Compact.WithSpan("speed",6);
        legacy.Layout=saved;
        legacy.Presets=Enumerable.Repeat(new LayoutPreset(saved,[..legacy.Slots]),Preferences.MaxPresets+1).ToArray();
        var restored=Preferences.Parse(JsonSerializer.Serialize(legacy));
        Require(restored.Presets.Length==Preferences.MaxPresets && restored.Presets[0].Matches(restored) &&
            restored.Layout.Span("speed")==6,"预设、栏宽和状态栏往返保存");
        restored.Layout=restored.Layout.Reset(0);
        Require(!restored.Presets[0].Matches(restored) && restored.Presets[0].Layout.Span("speed")==6 &&
            restored.Layout.Span("speed")==3 && saved.SamePage(restored.Layout,1),"单页重置不改快照或其他页");

        var steps=new CallIndex(sample.Current!,sample).Steps;
        var top=steps[0];
        var total=new CallTotals(steps);
        var round=new CallTotals(steps.Where(x=>x.RoundKey==top.RoundKey));
        bool original=UI.Dark;
        foreach(bool dark in new[]{false,true}){
            UI.Dark=dark;
            var prefs=new Preferences();
            var ui=new Panels(prefs,()=>{},()=>{});
            var dock=(DockPanel)ui.Dashboard(sample);
            var pages=Panels.Pages(dock);
            var root=new Border{Child=Motion.Frame(dock),UseLayoutRounding=true};
            var size=Panels.DashboardSize(604,444);
            double scale=dark?2:1.25;
            VisualTreeHelper.SetRootDpi(root,new DpiScale(scale,scale));
            var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)(size.Width*scale),
                (int)(size.Height*scale),96*scale,96*scale,PixelFormats.Pbgra32);
            UIElement Show(int tab,Frame? data=null){
                ui.Tab=tab;
                ui.Dashboard(data??sample,false,dock);
                root.Measure(size);root.Arrange(new Rect(size));root.UpdateLayout();
                bitmap.Render(root);
                return pages.Body(tab)!;
            }
            void Click(UIElement target){
                target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
                    {RoutedEvent=UIElement.MouseLeftButtonUpEvent});
                root.UpdateLayout();
            }
            // 先缓存全部数据页，再一直复用同一面板，确保修改布局不会继续呈现旧页。
            for(int tab=0;tab<4;tab++)Show(tab);
            prefs.Layout=prefs.Layout.With("overview",["quota","context"]);
            var overview=Show(0);
            Require(ui.Summary?.QuotaCard is {} quota && ui.Summary.ContextCard is {} context &&
                quota.TranslatePoint(new Point(),overview).Y<context.TranslatePoint(new Point(),overview).Y &&
                !Elements(overview).OfType<SpeedTrace>().Any(),"概览按新顺序显示所选模块");
            prefs.Layout=prefs.Layout.With("overview",["metrics"]).With("metrics",["cost","tokens"]).WithSpan("cost",12);
            var metrics=Elements(Show(0)).OfType<RollingValue>().ToArray();
            Require(metrics.Length==2 && metrics[0].TranslatePoint(new Point(),metrics[1]).Y<0 &&
                Elements(metrics[0]).OfType<TextBlock>().Any(t=>t.Text==UsageCost.ForCall(top.Call).CallDollars) &&
                Elements(metrics[1]).OfType<TextBlock>().Any(t=>t.Text==UI.K(sample.Current!.Total.Total)),
                "独立指标卡按栏宽换行，区分最近一步费用和会话总量");
            var preserved=pages.Body(0);
            prefs.Layout=prefs.Layout.With("usage",["trend"]);
            var usage=Show(2);
            Require(pages.Body(0)==preserved && Elements(usage).OfType<UsageTrend>().Single().ActualWidth>0 &&
                !Elements(usage).OfType<TextBlock>().Any(t=>t.Text is "每小时用量" or "模型表现" or "总 Token"),
                "统计仅保留趋势时不重建概览");
            prefs.Layout=prefs.Layout.With("usage",["heat","totals"]).With("headline",["hit","total"]).With("distribution",[]);
            var headings=Elements(Show(2)).OfType<TextBlock>().Select(t=>t.Text)
                .Where(t=>t is "每小时用量" or "总 Token" or "缓存命中率" or "预估费用" or "新输入");
            Require(ui.HistoryChart==null && headings.SequenceEqual(["每小时用量","缓存命中率","总 Token"]),
                "统计模块、概况指标分别排序，关闭趋势后不保留旧曲线");

            prefs.Layout=prefs.Layout.With("steps",["cost","speed","input"]).With("rounds",["input","count"])
                .With("summary",["cost","count"]);
            var table=(CallTable)Show(1,sample with{Timings=null});
            string[] Values(UIElement row)=>Elements(row).OfType<CallTable.NumberCell>()
                .Where(c=>c.Visibility==Visibility.Visible && c.ActualWidth>0)
                .OrderBy(c=>c.TranslatePoint(new Point(),row).X).Select(c=>c.Text).ToArray();
            Border Button(string name)=>Elements(table).OfType<Border>().Single(b=>b.ActualWidth>0 &&
                System.Windows.Automation.AutomationProperties.GetName(b)==name);
            string cost=UsageCost.ForCall(top.Call).CallDollars,input=UI.K(top.Call.U.Input);
            Require(Values(table.Rows.Children[0]).SequenceEqual([cost,input]),"自选列中无计时只收起速度");
            Require(Show(1)==table && Values(table.Rows.Children[0]).SequenceEqual([cost,UI.Rate(top.Speed),input]),
                "计时补入后按设置位置恢复速度");
            Click(Button("按轮查看"));
            Require(Values(Button($"{top.Tag} 第 {top.Round} 轮")).SequenceEqual([UI.Tokens(round.Input),round.Count.ToString()]),
                "轮次独立列顺序");
            Click(Button("总汇总"));
            Require(table.SummaryTotals is {} sum && sum.Count==total.Count && sum.Cost==total.Cost &&
                Elements(table).OfType<Grid>().Any(g=>g.Children.OfType<Viewbox>().Select(v=>(v.Child as TextBlock)?.Text)
                    .SequenceEqual(["合计",total.Dollars,total.Count.ToString("N0")])),"汇总按新列顺序显示跨页总量与费用");

            prefs.Layout=prefs.Layout.With("sessions",["list"]).With("sessionFields",[]);
            var sessions=(SessionList)Show(3);
            var current=sessions.Rows.Children.OfType<Border>().Single(row=>
                System.Windows.Automation.AutomationProperties.GetName(row).StartsWith(sample.Current!.Info.Name,StringComparison.Ordinal));
            Click(current);
            Require(sessions.ActiveId==null && sessions.Count==sample.All.Length && ui.Pin==sample.Active && ui.Tab==0,
                "隐藏当前会话卡后仍能从列表选择当前会话");
        }
        UI.Dark=original;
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
        // 等间隔滚动进入稳定段后，每一格交界处不应再有明显速度突变。
        motion=new();
        for(int at=0;at<280;at+=40)motion.Push(at,motion.At(at,1000),1000,48,false);
        double previous=motion.At(279,1000),last=motion.At(280,1000);
        motion.Push(280,last,1000,48,false);
        double before=last-previous,after=motion.At(281,1000)-last;
        Require(before>0 && after>0 && Math.Abs(after-before)<.12 && motion.At(460,1000)==8*48,
            "连续滚动速度和落点");
        motion=new(report:true);
        motion.Push(0,0,182.4,48,false);
        var start=motion.At(6,182.4);
        Require(start>0 && start<4,"概览首帧响应且不跳格");
        for(int i=1;i<=6;i++)motion.Push(i*12,motion.At(i*12,182.4),182.4,48,false);
        Require(motion.At(300,182.4)==182.4 && !motion.Moving,"统计页连续滚动停在小数边界");
        motion.Push(301,182.4,182.4,-6,true);
        double midway=motion.At(312,182.4);
        motion.Push(312,midway,182.4,1,true);
        Require(motion.At(318,182.4)>midway && motion.At(351,182.4)==midway+1 && !motion.Moving,
            "高精度输入反向时不残留前一段惯性");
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
        var bin=Buckets(s.Calls,1,at.LocalDateTime)[^1];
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
        // 跨越读取缓冲区的多字节字符、BOM、CRLF 和末尾半行。
        var unicode=new Ledger(new("utf8","","","","",""));
        var line=Line("token_usage_record",new{turn_id="c",model="MODEL",usage,response_id="utf8"}).Replace("MODEL","中文模型");
        string raw="\uFEFF"+line.Insert(1,new string(' ',65535-3-line.IndexOf('中'))).TrimEnd()+"\r\n";
        var bytes=System.Text.Encoding.UTF8.GetBytes(raw+"{");
        using var split=new MemoryStream(bytes);
        unicode.Read(split);
        Require(unicode.Offset==bytes.Length-1 && unicode.Freeze().Calls is [{Model:"中文模型",Response:"utf8"}],
            "UTF-8 模型名跨块读取和半行保留");
        var initial=child.Freeze();
        child.Consume(Line("response_item",new{type="message"}));
        Require(ReferenceEquals(initial,child.Freeze()),"无展示变化时保留快照");
        void Tool(int start,int end)=>child.Consume(Line("event_msg",new{type="item_completed",
            item=new{type="CommandExecution"},started_at_ms=start,completed_at_ms=end}));
        Tool(100,300);
        var busy=child.Freeze();
        Tool(250,420);
        Require(busy.Tools==200 && child.Freeze().Tools==320 && ReferenceEquals(busy.Calls,initial.Calls) &&
            ReferenceEquals(busy.Turns,initial.Turns),"工具进度只更新区间并集，不复制调用和轮次");
        child.Consume(Line("event_msg",new{type="task_started",turn_id="c"}));
        child.Consume(Line("compacted",new{}));
        var compact=child.Freeze();
        child.Consume(Line("token_usage_record",new{turn_id="c",thread_id="child",model,usage,response_id="after"}));
        Require(compact.Tools==0 && compact.Compacts[0] is {Waiting:true,After:null} && child.Freeze().Compacts[0].After==120 &&
            initial.Calls.Length==1,"新轮清零，压缩后补写不污染先前快照");
    }

    static void RefreshRegression()
    {
        var at=new DateTimeOffset(2026,1,6,12,0,0,TimeSpan.Zero);
        string Line(string type,object payload)=>JsonSerializer.Serialize(new{timestamp=at,type,payload})+"\r\n";
        string Step(string id,int n,string turn="t")=>Line("token_usage_record",new{thread_id="s",turn_id=turn,response_id=id,
            model="gpt-6.3-astra",usage=new{input_tokens=n,cached_input_tokens=10,output_tokens=5,total_tokens=n+5}});
        string a=Step("one",100),b=Step("two",200),c=Step("add",300);
        var ledger=new Ledger(new("s","","测试","项目","",""));
        using var padded=new MemoryStream(System.Text.Encoding.UTF8.GetBytes("\uFEFF  \t"+a));
        ledger.Read(padded);
        Require(ledger.Freeze().Calls is [{Response:"one"}],"带 BOM 或行首空白的记录不能漏读");

        ledger=new(ledger.Info);
        var stamp=at.UtcDateTime;
        Snapshot Read(string text,int seconds,int created=0){
            using var stream=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
            ledger=ledger.Refresh(stream,new(stream.Length,stamp.AddSeconds(created),stamp.AddSeconds(seconds)));
            return ledger.Freeze();
        }
        var partial=Read(a+b[..^1],0);
        long end=ledger.Offset;
        Require(partial.Calls is [{Response:"one"}] && end==a.Length &&
            ReferenceEquals(partial,Read(a+b[..^1],0)) && ledger.Offset==end,
            "半行不能提前消费，相同内容不替换已发布快照");
        var appended=Read(a+b,1);
        Require(appended.Calls is [{Response:"one"},{Response:"two"}] &&
            appended.Calls[0]==partial.Calls[0] && appended.Total.Total==310 && partial.Total.Total==105,
            "只补换行即可接续完整记录，旧快照不变");
        var replaced=Read(b+c,2);
        Require(replaced.Calls is [{Response:"two"},{Response:"add"}] && replaced.Total.Total==510,
            "原路径等长覆盖重新统计");
        Require(Read(a+c,2).Calls is [{Response:"one"},{Response:"add"}],
            "检查点改变时，即使时间戳和长度未变也不能复用旧用量");
        string pad=Line("world_state",new{data=new string('a',70000)});
        var large=Read(pad+a+pad,3);
        Require(large.Calls is [{Response:"one"}] && large.Total.Total==105,"替换为更大的文件时从头读取");
        var larger=Read(pad+b+pad+c,4);
        Require(larger.Calls is [{Response:"two"},{Response:"add"}] && larger.Total.Total==510,
            "重写文件中部后继续追加，不能拼接两份历史");
        Require(Read(pad+a+pad+c,4,1).Total.Total==410 && Read("",5,1).Calls.Length==0 &&
            Read(a,6,1).Calls is [{Response:"one"}],"创建时间改变、清空和重新写入都能恢复");
        var prefix=a+Line("response_item",new{type="message",content=new string('x',170000)});
        var before=Read(prefix[..^1],7,1);
        var after=Read(prefix+c,8,1);
        Require(before.Calls.Length==1 && after.Calls.Length==2 && after.Total.Total==410 &&
            ledger.Offset==prefix.Length+c.Length,"超长正文写完后按行继续读，不改变步号");
        ledger=new(ledger.Info);
        Require(Read(a+b[..^1]+" ",9).Calls.Length==1 && Read(a+b,9).Total.Total==310,
            "长度与时间戳不变时也能核对原地补齐的换行");

        ledger=new(ledger.Info);
        var ctx=new ContextIndex(ledger.Info);
        string text="";
        string Body(string message)=>Line("response_item",new{type="message",role="assistant",content=message});
        Composition? Append(string part){
            text+=part;
            using var file=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
            ledger=ledger.Refresh(file,new(file.Length,stamp,stamp),ctx);
            var snapshot=ledger.Freeze();
            var result=ctx.Offset==ledger.Offset?ctx.Match(snapshot):ctx.Read(file,snapshot,ledger.Offset);
            var fresh=new Ledger(ledger.Info);
            file.Position=0;fresh.Read(file);
            var reference=fresh.Freeze();
            var rebuilt=new ContextIndex(ledger.Info).Read(file,reference,fresh.Offset);
            Require(ctx.Offset==ledger.Offset && ledger.Offset==fresh.Offset && snapshot.Calls.SequenceEqual(reference.Calls) &&
                snapshot.Total==reference.Total && snapshot.Skipped==reference.Skipped && result?.Response==rebuilt?.Response &&
                (result?.Counts??[]).SequenceEqual(rebuilt?.Counts??[]),"增量分类与用量必须和完整读取一致");
            return result;
        }
        var old=Append(Body("hello")+a);
        Require(old?.Counts[1]==1 && Append(Body("hello world")+a)?.Counts[1]==1,
            "共享解析不能把下一步正文计入重放的旧响应");
        var second=Append(Step("two",200,"next"));
        Require(second?.Counts[1]==3 && Append(Body("hello")+c)?.Response=="two" && old!.Counts[1]==1,
            "增量读取时旧轮补写不覆盖最新分类，也不改写先前快照");
        string compact=Line("compacted",new{message="hello world"});
        Require(Append(compact)==null,"压缩后等待下一条用量时不沿用旧分类");
        string noId=Step("",400,"next");
        Require(Append(Body("hello")+"\r\n"+noId[..^1])==null && Append("\n") is {} last &&
            last.Counts[7]==2 && last.Counts[1]==1 && last.Response==ledger.Freeze().Latest?.Response,
            "压缩摘要、空行和分段写入的匿名响应按原始行号对齐");
    }

    static void LedgerRegression()
    {
        var at=new DateTimeOffset(new DateTime(2026,1,6,10,0,0,DateTimeKind.Local));
        const string model="gpt-6.3-astra";
        var ledger=new Ledger(new("s","","测试","项目","",""));
        static object Tokens(int input=100)=>new{input_tokens=input,cached_input_tokens=60,
            output_tokens=20,reasoning_output_tokens=4,total_tokens=input+20};
        string Line(int sec,string type,object payload)=>JsonSerializer.Serialize(new{timestamp=at.AddSeconds(sec),type,payload});
        void Event(int sec,object payload)=>ledger.Consume(Line(sec,"event_msg",payload));
        void Start(int sec,string id)=>Event(sec,new{type="task_started",turn_id=id,model_context_window=1000});
        void End(int sec,string id)=>Event(sec,new{type="task_complete",turn_id=id,duration_ms=2000});
        void Count(int sec,int total=120,string source="s")=>Event(sec,new{type="token_count",thread_id=source,
            info=new{last_token_usage=Tokens(),total_token_usage=new{total_tokens=total}}});
        void Add(int sec,string id,string response,int input,int total)=>ledger.Consume(Line(sec,"token_usage_record",
            new{thread_id="s",turn_id=id,response_id=response,model,usage=Tokens(input),thread_token_usage=new{total_tokens=total}}));

        // 旧式计数先落盘，下一次刷新才读到同一请求的响应 ID 和计时。
        Start(0,"a");Count(1);Count(1);End(2,"a");
        var before=ledger.Freeze();
        Add(3,"a","real",100,120);Add(3,"a","real",100,120);Count(4);
        var current=ledger.Freeze();
        var frame=new Frame("s",[current],1,""){Timings=new Dictionary<string,RequestSample>{
            ["real"]=new("s","",model,100,20,1000,200)}};
        var report=new UsageReport(frame,1,at.AddHours(1).LocalDateTime);
        Require(before.Calls is [{Response:"legacy-120"}] && current.Calls is [{Response:"real"}] &&
            !ReferenceEquals(before.Calls,current.Calls) && current.Turns is [{Count:1,Output:20}] &&
            StablePrefix(before.Calls,current.Calls) && !StablePrefix(current.Calls,before.Calls) &&
            !StablePrefix(before.Calls,[current.Calls[0] with{Turn="other"}]) &&
            new CallIndex(current,frame).Steps is [{Number:1,Speed:20}] && report.Count==1 &&
            report.Tokens.Total==120 && report.Cost==UsageCost.ForCall(current.Calls[0]),
            "旧版快照先到时按轮次、累计和分项核对，同一步补齐响应和计时，不重计");
        foreach(var (turn,input,total) in new[]{("b",100,120),("a",101,120),("a",100,240)}){
            ledger=new(before.Info);Start(0,"a");Count(1);Add(2,turn,"different",input,total);
            Require(ledger.Freeze().Calls.Length==2,"轮次、分项或累计不同的请求保留独立步骤");
        }
        ledger=new(before.Info);
        Start(0,"a");Count(1,source:"other");End(2,"a");
        Require(ledger.Freeze().Calls.Length==0,"其他会话的事件不能污染当前会话计数");
        Snapshot Owned(string id,string parent){
            var source=new Ledger(new(id,"",id,"项目",parent,""));
            source.Consume(Line(1,"token_usage_record",new{thread_id=id,turn_id="t",model,
                response_id="shared",usage=Tokens()}));
            return source.Freeze();
        }
        var owned=Owned("root","");
        var agent=Owned("agent","root");
        var independent=new Frame("root",[agent,owned],2,"");
        var distinct=new UsageReport(independent,1,at.AddHours(1).LocalDateTime);
        var timing=new RequestSample("","",model,100,20,2000,1000);
        CallStep[] WithTiming(RequestSample sample)=>new CallIndex(owned,independent with{
            Timings=new Dictionary<string,RequestSample>{{"shared",sample}}}).Steps;
        Require(distinct.Count==2 && distinct.Tokens.Total==240 &&
            WithTiming(timing) is [{Timing:null},{Timing:null}] &&
            WithTiming(timing with{Session="agent"}) is [{Timing:null},{Source.Id:"agent",Speed:16}],
            "明确属于不同会话的同名响应都要保留，计时必须能核对归属");
        Require(new CallIndex(agent,independent with{Timings=new Dictionary<string,RequestSample>{{"shared",timing}}})
            .Steps is [{Source.Id:"agent",Timing:null}],"单独选择子代理也不能借用冲突的无归属计时");
        foreach(bool legacy in new[]{true,false}){
            Snapshot Sample(string id,string parent){
                ledger=new(new(id,"",id,"项目",parent,""));
                Start(0,"a");
                if(legacy)Count(1,source:id);
                else ledger.Consume(Line(1,"token_usage_record",new{thread_id=id,turn_id="a",model,usage=Tokens()}));
                return ledger.Freeze();
            }
            var root=Sample("parent","");
            var child=Sample("child","parent");
            var family=new Frame("parent",[child,root],2,"");
            var totals=new UsageReport(family,1,at.AddHours(1).LocalDateTime);
            Require(totals.Count==2 && totals.Tokens.Total==240 && totals.Ranks[3].Length==2 &&
                new CallTotals(new CallIndex(root,family).Steps).Cost==totals.Cost,
                "同刻同用量但没有响应 ID 的两次独立调用不可跨会话去重");
        }

        ledger=new(before.Info);
        Start(0,"a");Add(1,"a","first",100,120);End(2,"a");
        Start(3,"b");Add(4,"b","current",200,340);End(5,"b");
        var original=ledger.Freeze();
        Add(6,"a","late",70,430);
        var late=ledger.Freeze();
        Require(late.Latest?.Response=="current" && late.Context==22 && late.Total.Total==430 &&
            late.Calls.Length==3 && late.Turns is [{Count:2,Output:40},{Count:1,Output:20}] &&
            original.Turns[0].Output==20 && original.Calls.Length==2 && UI.Model(late)==UI.Model(original),
            "早先轮次迟到时保留当前上下文、原步号和已发布快照");
        Add(7,"b","new",300,750);Add(3,"b","old",110,250);
        var reordered=ledger.Freeze();
        Require(reordered.Latest?.Response=="new" && reordered.Context==32 && reordered.Total.Total==750 &&
            reordered.Last==at.AddSeconds(7).LocalDateTime && reordered.Calls.Length==5,
            "同轮乱序不回退上下文、累计用量或最近活动");
        ledger=new(before.Info);
        Add(0,"a","first",100,120);Add(0,"b","second",200,340);Add(1,"a","late",70,430);
        Require(ledger.Freeze().Latest?.Response=="second","缺少生命周期事件且时间相同时按轮次首次出现顺序判断");

        var index=new ContextIndex(before.Info);
        string Item(string text)=>Line(0,"response_item",new{type="message",role="assistant",content=text})+"\n";
        string Mark(string id)=>Line(1,"token_usage_record",new{thread_id="s",response_id=id})+"\n";
        string first=Item("hello world")+Mark("second")+Item("hello")+Mark("late");
        string rest=Mark("second")+Item("hello")+Mark("next");
        using var stream=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(first+rest));
        long boundary=System.Text.Encoding.UTF8.GetByteCount(first);
        var reading=index.Read(stream,ledger.Freeze(),boundary);
        Require(reading is {Response:"second"} && reading.Counts[1]==2 && index.Offset==boundary,
            "分类只取当前响应的边界，忽略文件尾部的旧轮记录和下一帧内容");
        Add(2,"b","next",300,750);
        Require(index.Read(stream,ledger.Freeze(),stream.Length) is {Response:"next"} next &&
            next.Counts[1]==4 && reading!.Counts[1]==2,"分类续读与用量同步，不改写旧快照");

        ledger=new(before.Info);
        index=new(before.Info);
        string anonymous=Line(1,"token_usage_record",new{thread_id="s",turn_id="same",model,usage=Tokens()})+"\n";
        string tied=Item("hello")+anonymous+Item("hello world")+anonymous;
        using var tiedStream=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(tied));
        ledger.Read(tiedStream);
        var tiedCalls=ledger.Freeze();
        Require(tiedCalls.Calls is [{HasResponse:false},{HasResponse:false}] &&
            tiedCalls.Calls[0].Response!=tiedCalls.Calls[1].Response && tiedCalls.Total.Total==240 &&
            index.Read(tiedStream,tiedCalls,ledger.Offset)?.Counts[1]==3,
            "同一毫秒内两条无响应 ID 的记录按原始行号区分，分类对齐到第二步");
        ledger=new(before.Info);
        index=new(before.Info);
        string history=Line(0,"session_meta",new{id="s",subagent_history_start_ordinal=3})+"\n"+
            Item("hello")+Line(0,"token_usage_record",new{response_id="copy",usage=Tokens()})+"\n";
        string fresh=Item("hello world")+Mark("copy")+Item("hello")+Mark("copy");
        using var inheritedStream=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(history+fresh));
        ledger.Read(inheritedStream);
        Require(ledger.Freeze().Calls.Length==1 &&
            index.Read(inheritedStream,ledger.Freeze(),ledger.Offset)?.Counts[1]==3,
            "继承的正文保留在上下文，继承记录中的同名响应和后续重放均不能截错分类边界");

        at=DateTimeOffset.Now.AddSeconds(-12);
        ledger=new(before.Info);
        Start(0,"a");Add(1,"a","early",100,120);
        Start(3,"b");Add(4,"b","running",200,340);Add(5,"a","delayed",70,430);
        var busy=ledger.Freeze();
        var active=new CallIndex(busy,null).Steps.Where(x=>x.Running).ToArray();
        Require(active is [{Call.Response:"running"}] && busy.Pace>0,
            "上轮未收到完成事件时，迟到的步骤仍不能标成正在进行");
        Event(2,new{type="token_count",turn_id="a",info=new{model_context_window=500}});
        Event(6,new{type="item_completed",turn_id="a",item=new{type="CommandExecution"},started_at_ms=1,completed_at_ms=500});
        Event(0,new{type="task_started",turn_id="a",model_context_window=400});
        Require(ledger.Freeze().ActiveTurn=="b","旧轮的开始事件不能重开已被替代的轮次");
        Require(ledger.Freeze() is {Window:1000,Tools:0},"上轮事件不覆盖本轮上下文窗口和工具耗时");
        ledger.Consume(Line(7,"token_usage_record",new{thread_id="s",turn_id="b",response_id="unknown",
            model,usage=new{input_tokens=110,cached_input_tokens=90}}));
        var missing=ledger.Freeze();
        Require(missing.Pace<0 && missing.Context<0 && missing.Latest?.Response=="unknown",
            "本轮输出不全时暂停估速，未知总量不生成上下文百分比");
        End(8,"b");
        Require(ledger.Freeze().Turns is [{Count:2,Output:null,Speed:<0}],
            "缺少一步输出时整轮速度保持未知");
        Start(9,"c");End(10,"c");
        var noData=ledger.Freeze();
        Add(11,"c","after-end",90,540);
        Require(noData.Turns[^1] is {Count:0,Output:null,Speed:<0} &&
            ledger.Freeze().Turns[^1] is {Count:1,Output:20,Speed:10},
            "空轮等待补写，第一条迟到的输出可恢复整轮速度");
        ledger.Consume(Line(12,"compacted",new{}));
        Start(13,"d");
        ledger.Consume(Line(14,"token_usage_record",new{thread_id="s",turn_id="d",response_id="zero",
            model,usage=new{input_tokens=0,cached_input_tokens=0,output_tokens=0,total_tokens=0}}));
        Add(15,"d","more",20,580);
        Require(ledger.Freeze().Compacts is [{Before:110,After:0}],"实测零用量是有效的压缩后读数，不能再被覆盖");

        ledger=new(before.Info);
        ledger.Consume(Line(0,"turn_context",new{turn_id="no-start",model,effort="high"}));
        Event(1,new{type="token_count",turn_id="no-start",info=new{model_context_window=600,
            last_token_usage=Tokens(),total_token_usage=Tokens()}});
        Require(ledger.Freeze() is {Window:600,Context:20,Latest.Profile:{Model:model,Effort:"high"}},
            "缺少开轮事件时，明确标注轮次的计数仍能取得窗口、模型和档位");
        ledger=new(before.Info);
        Event(0,new{type="token_count",turn_id="only",info=new{model_context_window=600,
            last_token_usage=Tokens(),total_token_usage=Tokens()}});
        Require(ledger.Freeze() is {Window:600,Context:20},"首条计数可以独立提供窗口");
        ledger=new(before.Info);
        Start(0,"a");Add(6,"a","old",100,120);Start(2,"b");Add(3,"b","new",200,340);
        Event(4,new{type="item_completed",turn_id="b",item=new{type="CommandExecution"},started_at_ms=100,completed_at_ms=500});
        Start(5,"b");
        Require(ledger.Freeze() is {Latest.Response:"new",Tools:400} && ledger.Freeze().Started==at.AddSeconds(2).LocalDateTime,
            "按开轮顺序取最新用量，重复开轮不能重置工具耗时和起点");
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

    static void StripGestureRegression()
    {
        foreach(double dpi in new[]{1d,1.25,1.5,2}){
            int Px(double x)=>(int)Math.Round(x*dpi);
            var slot=new Slot(Px(80),Px(480),Px(600),Px(800),Px(640),1000,dpi);
            Child.NativePoint PointAt(double dx,double dy=0)=>new(){X=-800+Px(dx),Y=700+Px(dy)};
            StripGesture Press(int offset=0)=>new(slot,slot.Right-Px(140)-Px(offset),Px(140),PointAt(0),1000);
            var tap=Press();
            tap.Move(PointAt(-4,4),1030);
            Require(tap.Click(PointAt(-4,4)) && tap.Preview==null && tap.Drop(PointAt(-4,4))==null,
                $"轻微抖动仍是单击 {dpi}");
            foreach(var (dx,dy,ms) in new[]{(-55,0,60),(-2,15,350),(-20,20,400)}){
                var swipe=Press();
                swipe.Move(PointAt(dx,dy),1000+ms);
                swipe.Move(PointAt(-55),1600);
                Require(swipe.Preview==null && !swipe.Click(PointAt(0)) && swipe.Drop(PointAt(-55))==null,
                    $"快划、纵移或斜划不能变成拖动 {dpi}");
            }
            var drag=Press();
            drag.Move(PointAt(-55,2),1250);
            Require(drag.Preview==Px(55) && drag.Drop(PointAt(-55))==55 && !drag.Click(PointAt(0)) &&
                drag.Drop(PointAt(-1))==null && drag.Drop(PointAt(-55,90))==null && drag.Drop(PointAt(-180,90))==null,
                $"按住横拖，退回或移出则撤销 {dpi}");
            Require(drag.Matches(slot with{At=2000,HostHeight=slot.HostHeight+1},Px(140)) &&
                !drag.Matches(slot with{Scale=dpi+.25},Px(140)) && !drag.Matches(slot with{Right=slot.Right-10},Px(140)) &&
                !drag.Matches(slot,Px(120)),$"忽略采样时间，跨屏和尺寸变化取消拖动 {dpi}");
            var back=Press(55);
            back.Move(PointAt(90),1300);
            Require(back.Preview==0 && back.Drop(PointAt(90))==0,$"向右拖到默认位置 {dpi}");
            var edge=Press(260);
            edge.Move(PointAt(-50),1300);
            Require(edge.Preview==Px(260) && edge.Drop(PointAt(-50))==null && edge.Drop(PointAt(20))==240,
                $"从可见左边界回拖，不覆盖未移动的偏移 {dpi}");
        }
    }

    static void LoadedTextRegression(Frame sample)
    {
        var seen=new HashSet<string>();
        Demo.LoadedPages(sample,(name,paper,page)=>{
            Require(Elements(page).OfType<TextBlock>().Any(t=>t.IsLoaded && t.IsVisible && t.ActualWidth>0),
                name+" 正文已加载");
            var cached=Elements(paper).Prepend(paper).OfType<UIElement>().FirstOrDefault(e=>e.CacheMode is BitmapCache);
            Require(cached==null,$"{name} 静止时不保留位图缓存 · {cached?.GetType().Name}");
            seen.Add(name);
        });
        Require(seen.SetEquals(["overview","steps","rounds","usage","sessions","settings"]),"已加载五页及按步、按轮视图");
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
        LoadedTextRegression(sample);
        Require(sample.All.Length>3 && simulated.Labels.Count==3 && simulated.Steps.Length>30 &&
            simulated.Steps.All(x=>x.Speed>0) && simulated.Steps.GroupBy(x=>x.RoundKey)
                .Any(g=>g.Select(x=>x.Speed).Distinct().Count()>1),"独立演示包含子代理和单步计时");
        StartupRegression(sample);
        UsageRegression();
        RollupRegression();
        EffortRegression();
        RefreshRegression();
        LedgerRegression();
        TimingRegression();
        OverviewRegression();
        CallsRegression();
        SessionsRegression();
        SessionKeysRegression();
        SettingsRegression();
        EditorRegression();
        LayoutRegression(sample);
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
        StripGestureRegression();
        var bounds=new Rect(725,942,921,123);
        Rect[] row=[new(735,1020,36,35),new(770,1020,88,35),new(1380,1027,21,21),new(1405,1020,141,35),new(1555,1020,36,35),new(1600,1020,36,35)];
        var slot=Composer.Locate(bounds,row,1.25,1920,1084);
        Require(slot is {Left:870, Right:1372, Center:1038},"避开原生圆环与权限按钮");
        long measured=slot!.At;
        Require(slot.Fits(1920,1083,1.25,measured+200) && !slot.Fits(1920,1082,1.25,measured+200) &&
            !slot.Fits(1920,1083,1.5,measured+200),"只容忍同 DPI 下一个物理像素的客户区波动");
        Require(Embedded.StableAnchor(null,slot,1920,1084,1.25,measured+900)==slot &&
            Embedded.StableAnchor(null,slot,1920,1084,1.25,measured+1350)==slot &&
            Embedded.StableAnchor(null,slot,1920,1084,1.25,measured+1501)==null &&
            Embedded.StableAnchor(null,slot,1920,1084,1.5,measured+100)==null &&
            Embedded.StableAnchor(null,slot,1900,1084,1.25,measured+100)==null &&
            Embedded.StableAnchor(slot with{Left=900},slot,1920,1084,1.25,measured+200)?.Left==900,
            "短暂空读保留位置，超时、变更尺寸或 DPI 不复用，新坐标立即生效");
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
    // 仅最后一个旧式步骤可以补齐响应。普通步骤的换序、改量或消失仍须报告。
    static bool StablePrefix(Call[] before,Call[] after)
    {
        if(after.Length<before.Length)return false;
        for(int i=0;i<before.Length;i++){
            var a=before[i];var b=after[i];
            if(a==b)continue;
            if(i!=before.Length-1 || a.HasResponse || !a.Response.StartsWith("legacy-",StringComparison.Ordinal) ||
                a.Turn=="" || a.Turn!=b.Turn || a.U!=b.U)return false;
        }
        return true;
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
        bool stable=frame.All.All(before=>next.TryGetValue(before.Info.Id,out var after) &&
            StablePrefix(before.Calls,after.Calls)) &&
            next.Values.All(x=>x.Calls.DistinctBy(c=>(c.HasResponse,c.Response)).Count()==x.Calls.Length);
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
