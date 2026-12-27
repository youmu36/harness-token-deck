using Deck;
using static WalletCases;

static class ReceiptParsingChecks
{
    public static void Run(Action<bool,string> check,Action<Action,string> reject)
    {
        var (newApi,n)=Case("R01");
        var details=newApi.GetProperty("details").GetString()!;
        var log=PageEvidence.Log(1,"充值",details,"CNY");
        check(log.Amount==n.Money("amount") && log.Paid==n.Money("paid") && log.Unit==n.GetProperty("paidUnit").GetString() &&
            !log.Review,"R01 exact full-width New API quota and payment");
        check(PageEvidence.Log(1,"充值",details,null) is {Review:true,Paid:68,Unit:null} &&
            PageEvidence.Log(1,"充值退款",details,"CNY").Kind=="refund" &&
            PageEvidence.Log(1,"充值",details+details,"CNY").Review &&
            PageEvidence.Log(1,"充值","费用 ¥23","CNY").Amount==null,"unknown units and ambiguous templates remain reviewable");
        var (sub,s)=Case("R02");
        var order=sub.GetProperty("order");
        ReceiptRow Order(long at)=>new("order","o"+at,at*1000,null,order.Money("paid"),"CNY","order");
        ReceiptRow Activity(long at,decimal amount=10)=>new("activity",null,at*1000,amount,null,null,"unmatched",true);
        var pairs=PageEvidence.Suggest([Order(order.Number("createdSecond"))],
            sub.GetProperty("activity").EnumerateArray().Select(x=>Activity(x.Number("second"),x.Money("amount"))),480);
        check(pairs.Activity.Count(a=>a.Order!=null)==s.Number("suggestedPairs") && pairs.Activity.Count(a=>a.Order==null)==s.Number("unmatchedBeforeReview") &&
            pairs.Activity.All(a=>a.Review) && pairs.Activity[0].Amount==s.Money("credit") && pairs.Activity[0].Paid==s.Money("paid") &&
            pairs.Activity[1].Amount==s.Money("gift") && pairs.Activity.Sum(a=>a.Amount)==s.Money("gross"),
            "R02 separate quota and paid, only an explicit decision can mark the second activity a gift");
        var (overlap,o)=Case("R03");
        var ambiguous=PageEvidence.Suggest(overlap.GetProperty("orderSeconds").EnumerateArray().Select(x=>Order(x.GetInt64())),
            overlap.GetProperty("activitySeconds").EnumerateArray().Select(x=>Activity(x.GetInt64())),480);
        check(ambiguous.Activity.Count(x=>x.Order!=null)==o.Number("uniquePairs") &&
            ambiguous.Activity.Count(x=>x.Review)==o.Number("reviewActivityCount") && ambiguous.Activity.Count(x=>x.Kind=="gift")==o.Number("autoGiftCount"),
            "R03 overlapping candidates cannot resolve to automatic payment or gift");
        var time="2026-12-26 12:30:00";
        check(PageEvidence.Parse(new(time,"余额充值（兑换）","+ $12.35"),"activity",480,null).Amount==12.35m &&
            PageEvidence.Parse(new(time,"商品","+$98"),"activity",480,null).Amount==null &&
            PageEvidence.Parse(new(time,"订阅","","42","¥39","已完成"),"order",480,"CNY").Kind=="excluded" &&
            PageEvidence.Parse(new(time,"余额","","42","¥39","已完成"),"order",480,"USD").Review,"orders exclude subscriptions, storefront prices and currency conflicts");
        var explicitOrder=PageEvidence.Parse(new(time,"余额","","42","¥39","已完成"),"order",480,"USD");
        var proposal=PageEvidence.Suggest([explicitOrder],[Activity(explicitOrder.At/1000+10)],480);
        check(proposal.Activity.Single() is {Review:true,CurrencyShown:true,Unit:"CNY",Paid:39,Kind:"suggestion"} &&
            proposal.UnmatchedOrders.Length==0,"the original currency stays visible for individual confirmation despite a different default");
        var range=new PageCoverage("log");
        check(range.Accept(new("log",1,2,false,[log,log])) && range.Finish() is {Complete:true,Rows.Length:2},
            "identical credits in one second retain multiplicity");
        var missing=new PageCoverage("log");
        check(missing.Accept(new("log",1,2,true,[log])) && !missing.Accept(new("log",3,2,false,[log])) &&
            !missing.Finish().Complete,"missing page never produces a complete history");
        var pages=new PageCoverage("order");
        check(pages.Accept(new("order",1,null,true,[Order(1)],true,2)) &&
            pages.Accept(new("order",2,null,false,[Order(2)],true,2)) && pages.Finish().Complete,
            "card layout with verified page count works without a separate item count");
        var cutoff=DateTimeOffset.Parse("2026-12-27T12:30:01.234+08:00").ToUnixTimeMilliseconds();
        var months=ReceiptInterval.Months("2026-11-02",cutoff,480);
        var parts=months.Select(m=>new ReceiptRange([log with {At=m.Start}],true,null,1,m.Start,m.End)).ToArray();
        check(months.Length==2 && months[0].Last=="2026-11-30 23:59:59" && months[1].First=="2026-12-01 00:00:00" &&
            months[1].End==cutoff && ReceiptInterval.Combine(months,parts,true) is {Complete:true,Rows.Length:2} &&
            !ReceiptInterval.Combine(months,parts,false).Complete,"monthly windows meet at a precise boundary, unconfirmed coverage is partial");
        reject(()=>ReceiptInterval.Combine(months,[parts[0],parts[0]],true),"repeated month does not satisfy the next interval");
        var b=new Binding("demo","p","New API","https://moyuu.cc","5","USD");
        check(PageEvidence.ValidateUrl(b,"https://long.moyuu.cc/logs?q=1").Contains("long.moyuu.cc"),"confirmed alternate origin allowed for separate sign-in");
        reject(()=>PageEvidence.ValidateUrl(b,"https://moyuu.cc.evil.invalid/"),"unapproved lookalike blocked");
        reject(()=>PageEvidence.ValidateUrl(b,"https://abc@moyuu.cc/"),"credentials in URL blocked");
    }
}
