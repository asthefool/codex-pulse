using static CodexPulse.UI;
namespace CodexPulse;

sealed class MetricTip : Border
{
    public readonly string Key;
    readonly bool dark=Dark;
    public bool Matches(string key)=>Key==key && dark==Dark;
    public static bool Supports(string? key)=>key is "速度" or "首字" or "上下文";
    readonly TextBlock title=T("",12,Ink),note=T("",11.5,Muted),value=T("",19),unit=T("",11,Muted);
    readonly SpeedTrace graph=new(){Mini=true,Height=26};
    readonly Grid track=new(){Height=6,Background=B(Hover)};
    readonly StackPanel rows=Stack();
    Composition? breakdown;
    static string MainInk=>Dark?"#F5F5F7":"#101114";
    static string LabelInk=>Dark?"#D5D5DB":"#41414B";
    readonly TextBlock estimate=T("估算",10.5,Muted);
    internal static System.Windows.Shapes.Path Layers()=>new(){
        Data=Geometry.Parse("M1,4 L6.5,1 12,4 6.5,7 Z M1,6.5 L6.5,9.5 12,6.5 M1,9 L6.5,12 12,9"),
        Stroke=B(MainInk),StrokeThickness=1.25,StrokeLineJoin=PenLineJoin.Round,
        StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
        Width=13,Height=13,VerticalAlignment=VerticalAlignment.Center
    };
    Call? last;
    Array? samples;
    double[] points=[];
    long window=-1;
    public MetricTip(string key,PanelLayout? layout=null){
        Key=key;
        bool context=key=="上下文";
        Width=context?328:228;
        Margin=new(12,10,12,15);Padding=new(12,9,12,10);
        Background=B(Surface);CornerRadius=new(12);Cursor=Cursors.Hand;
        Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=17,ShadowDepth=3,Direction=270,Opacity=Dark?.38:.14,Color=Color.FromRgb(13,22,37)};
        title.FontFamily=new FontFamily("Microsoft YaHei UI");
        title.Text=context?"上下文窗口":key=="速度"?"输出速度":"首字延迟";
        note.MaxWidth=context?205:133;

        if(context){
            Padding=new(12,9,12,8);
            CornerRadius=new(10);
            title.FontSize=13.2;title.FontWeight=FontWeights.Bold;title.Foreground=B(MainInk);
            note.FontSize=13;note.Foreground=B(Dark?LabelInk:"#53535D");
            note.FontFamily=new FontFamily("Segoe UI");note.FontWeight=FontWeights.SemiBold;
            TextOptions.SetTextFormattingMode(note,TextFormattingMode.Ideal);
            estimate.Margin=new(6,0,0,0);
            var header=Pair(Row(Layers(),Gap(6),title,estimate),note);
            track.Height=6.4;track.Background=Brushes.Transparent;
            Child=layout?.Shows("tips","legend")==false
                ?Stack(header,Gap(8),track):Stack(header,Gap(8),track,Gap(7),rows);
        }else{
            CornerRadius=new(10);
            Padding=new(11.5,8,11.5,8);
            Height=82;
            title.Foreground=B(LabelInk);
            title.FontWeight=FontWeights.Normal;
            var face=new FontFamily("Segoe UI");
            foreach(var label in new[]{value,unit,note}){
                label.FontFamily=face;
                label.FontWeight=FontWeights.SemiBold;
                TextOptions.SetTextFormattingMode(label,TextFormattingMode.Ideal);
            }
            note.FontSize=11.6;note.Foreground=unit.Foreground=B(Dark?"#B8BBC6":"#747682");
            value.FontFamily=new FontFamily("Segoe UI Black, Segoe UI");
            value.FontSize=18;value.FontWeight=FontWeights.Black;
            unit.Text=key=="速度"?"tok/s":"s";
            unit.Margin=new(2.5,0,10,3.5);
            value.VerticalAlignment=unit.VerticalAlignment=VerticalAlignment.Bottom;
            var top=Pair(title,note);top.VerticalAlignment=VerticalAlignment.Top;
            var reading=new Viewbox{Child=Row(value,unit),MaxWidth=101,StretchDirection=StretchDirection.DownOnly,VerticalAlignment=VerticalAlignment.Bottom};
            var bottom=Cells((0,reading),(-1,graph));bottom.VerticalAlignment=VerticalAlignment.Bottom;
            if(layout?.Shows("tips",key=="速度"?"speed":"ttft")==false){
                graph.Visibility=Visibility.Collapsed;
                Height=68;
            }
            Child=new Grid{Children={top,bottom}};
        }
    }
    public void Refresh(Snapshot? s,Readout? live){
        if(Key=="上下文"){ContextUsage(s);return;}
        bool speed=Key=="速度";
        double? n=speed?live?.Rate??s?.Messages.LastOrDefault()?.Speed:s?.Turns.LastOrDefault()?.Ttft/1000d;
        Array? source=speed?(Array?)live?.History??s?.Messages:s?.Turns;
        if(source!=samples){
            samples=source;
            points=source switch{
                Decode[] messages=>Recent(messages,18,m=>m.Speed),
                Turn[] turns=>Recent(turns,18,t=>t.Ttft/1000d),
                double[] rates=>Recent(rates,18,r=>r),
                _=>[]
            };
        }
        title.Text=speed?(live==null?"输出速度":"实时速度 ≈"):"首字延迟";
        note.Text=speed?Model(s,true):points.Length>0?$"均值 {points.Average():0.0}s":"等待首字记录";
        note.ToolTip=speed?Model(s):points.Length>0?$"最近 {points.Length} 轮有效首字延迟的平均值":null;
        value.Text=Rate(n);
        unit.Visibility=n>=0?Visibility.Visible:Visibility.Collapsed;
        var tone=StatusStrip.Stage(Key,n);
        if(!speed && tone==StatusStrip.Tone.Normal){value.Foreground=B(MainInk);value.Tag=null;}
        else StatusStrip.Tint(value,tone);
        graph.Update(points,speed?(SolidColorBrush)value.Foreground:B(Dark?"#76B6FF":"#2779DE"),speed && live!=null);
    }
    // 输入与输出各拆成互斥项，缓存和推理不会在总量中重复计入。
    internal static (string name,long count,string tint)[] Segments(Usage u,long capacity){
        long used=Math.Max(0,u.Total);
        long input=Math.Clamp(u.Input,0,used),cached=Math.Clamp(u.Cached,0,input);
        long output=Math.Clamp(u.Output,0,used-input),thought=Math.Clamp(u.Thought,0,output);
        var items=new List<(string,long,string)>();
        if(u.CacheKnown){
            items.Add(("已缓存输入",cached,"#20AA99"));
            items.Add(("未缓存输入",input-cached,"#417FDC"));
        }else if(u.HasInput)items.Add(("输入合计",input,"#417FDC"));
        if(u.Reasoning.HasValue){
            items.Add(("非推理输出",output-thought,"#F08B42"));
            items.Add(("推理输出",thought,"#A561DC"));
        }else if(u.HasOutput)items.Add(("输出合计",output,"#F08B42"));
        items.Add(("未分类",used-input-output,"#E65682"));
        items.Add(("剩余可用",Math.Max(0,capacity-used),Dark?"#515459":"#D2D4D8"));
        return [..items];
    }
    void ContextUsage(Snapshot? s){
        if(window==(s?.Window??0) && last==s?.Latest && breakdown==s?.Breakdown)return;
        breakdown=s?.Breakdown;
        estimate.Visibility=Visibility.Collapsed;
        last=s?.Latest;window=s?.Window??0;
        rows.Children.Clear();track.Children.Clear();track.ColumnDefinitions.Clear();
        if(last==null || last.U.MissingTotals>0 || window<=0){note.Text="等待用量记录";return;}
        if(breakdown!=null)estimate.Visibility=Visibility.Visible;
        note.Text=$"{K(last.U.Total)} / {K(window)}  ({s!.Context:0.#}%)";
        estimate.ToolTip=breakdown!=null && breakdown.Counts.Sum()>last.U.Total?"本地估算，分类已按记录总量等比折算。":"本地估算，图片、加密内容等差额计入其他。";
        Populate(track,rows,last.U,window,breakdown,false);
    }
    internal static void Populate(Grid track,StackPanel rows,Usage usage,long window,Composition? breakdown,bool columns){
        rows.Children.Clear();track.Children.Clear();track.ColumnDefinitions.Clear();
        var parts=breakdown?.Parts(usage.Total,window)??Segments(usage,window);
        var cells=new List<FrameworkElement>();
        foreach(var (name,count,tint) in parts){
            if(name=="未分类" && count==0)continue;
            if(count>0){
                track.ColumnDefinitions.Add(new(){Width=new(count,GridUnitType.Star)});
                var band=new Border{Background=B(name=="剩余可用"?(Dark?"#393A3F":"#F1F1F2"):tint),CornerRadius=new(2.4),Margin=new(track.Children.Count==0?0:.8,0,0,0)};
                Grid.SetColumn(band,track.ColumnDefinitions.Count-1);track.Children.Add(band);
            }
            var caption=T(name switch{"系统提示词（可见）"=>"系统提示词","其他 / 无法归类"=>"其他",_=>name},columns?12.5:12.4,LabelInk);
            TextOptions.SetTextFormattingMode(caption,TextFormattingMode.Ideal);
            var number=T(K(count),columns?13:13.4,MainInk);
            number.FontFamily=ReadingFace;
            number.FontWeight=columns?FontWeights.SemiBold:FontWeights.Bold;
            TextOptions.SetTextFormattingMode(number,TextFormattingMode.Ideal);
            var mark=new Border{Width=7.2,Height=7.2,CornerRadius=new(columns?3.6:1),Background=B(name=="剩余可用"&&!Dark?"#C8C8CC":tint)};
            var item=Pair(Row(mark,Gap(5.6),caption),number);
            item.Background=Brushes.Transparent;
            string help=name switch{"系统提示词（可见）"=>"仅统计可见的系统与开发者指令","其他 / 无法归类"=>"图片、加密内容及未归类差额",_=>name};
            item.ToolTip=help+"  "+(breakdown!=null && name!="剩余可用"?"约 ":"")+$"{count:N0} tokens";
            item.Height=columns?24:22.4;
            if(columns)cells.Add(item);else rows.Children.Add(item);
        }
        for(int i=0;i<cells.Count;i+=2)
            rows.Children.Add(Cells((-1,cells[i]),(27,Gap(1)),(-1,i+1<cells.Count?cells[i+1]:Gap(1))));
    }
}
