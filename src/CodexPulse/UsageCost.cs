namespace CodexPulse;

// https://developers.openai.com/api/docs/pricing，2026-12-18 的 Standard 文本费率。
// 先逐请求判断上下文档位，再合计未舍入的金额。历史记录不提供实际账单或服务档位。
readonly record struct UsageCost(decimal Usd, int Priced, int Missing)
{
    const decimal YuanPerDollar = 6.7051m; // 2026-12-17 的离线参考汇率
    readonly record struct Rates(decimal Input, decimal Cached, decimal Output);
    static readonly Dictionary<string, Rates> Prices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gpt-6.3-astra"] = new(8, .40m, 40),
        ["gpt-6.2-astra"] = new(8, .40m, 40),
        ["gpt-6.2-sol"] = new(2, .10m, 10),
        ["gpt-6.1-sol"] = new(2, .10m, 10),
        ["gpt-6.1-terra"] = new(1, .05m, 5),
        ["gpt-6-astra"] = new(10, 1, 50),
        ["gpt-6-sol"] = new(2, .20m, 10),
        ["gpt-6-luna"] = new(.10m, .01m, .50m),
        ["gpt-5.6-sol"] = new(5, .50m, 30),
        ["gpt-5.6-terra"] = new(2, .20m, 12),
        ["gpt-5.6-luna"] = new(.20m, .02m, 1.20m),
        ["gpt-5.5"] = new(5, .50m, 30),
        ["gpt-5.4"] = new(2.50m, .25m, 15)
    };

    public static UsageCost ForCall(Call call)
    {
        var u=call.U;
        if(!u.HasPricingData || !u.CacheKnown || !Prices.TryGetValue(call.Model,out var r) || u.Output<0)
            return new(0,0,1);
        // 这些模型超过阈值后整次请求按长上下文计价，阈值包含缓存。
        bool extended=u.Input>272_000;
        decimal input=(u.Input-u.Cached)*r.Input+u.Cached*r.Cached;
        decimal cost=input*(extended?2:1)+u.Output*r.Output*(extended?1.5m:1);
        return new(cost/1_000_000m,1,0);
    }

    public static UsageCost Sum(IEnumerable<Call> calls)
    {
        decimal amount = 0;
        int priced = 0, missing = 0;
        foreach (var call in calls)
        {
            var cost=ForCall(call);
            amount+=cost.Usd;
            priced+=cost.Priced;
            missing+=cost.Missing;
        }
        return new(amount, priced, missing);
    }

    public string CallDollars=>Priced==0?"未定价":Usd switch{
        >0 and <.001m=>"<$0.001",
        >0 and <1m=>$"${Usd:0.000}",
        _=>Dollars
    };
    public string CallTip=>Priced==0?"缺少模型费率或用量不完整，无法估算本次费用":
        $"预估 ${Usd:0.00######}   ≈ ¥{Usd*YuanPerDollar:0.00####}\n新输入、缓存和总输出分别计价，思考已含在总输出中。";
    public bool Partial => Priced > 0 && Missing > 0;
    public string Dollars => Priced == 0 ? (Missing > 0 ? "未定价" : "—") :
        Usd is > 0 and < .01m ? "<$0.01" : $"${Usd:0.00}";
    public string Yuan => Priced == 0 ? "" : Usd * YuanPerDollar is > 0 and < .01m ? "< ¥0.01" :
        Usd * YuanPerDollar < 100 ? $"≈ ¥{Usd * YuanPerDollar:0.00}" : $"≈ ¥{Usd * YuanPerDollar:0}";
    public string Explanation => "按 OpenAI API 标准文本价估算，实际扣费以账单为准。\n" +
        "新输入、缓存读取、输出分别计价。推理已含在输出内。\n" +
        "单次输入超过 272,000 Token 时按长上下文价计算。\n" +
        $"计价 {Priced:N0} 次，未计价 {Missing:N0} 次。\n" +
        $"参考汇率（2026-12-17）  1 USD ≈ {YuanPerDollar} CNY";
}
