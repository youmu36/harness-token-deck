using static Deck.Rules;

namespace Deck;

public sealed class PageCoverage(string kind)
{
    readonly List<ReceiptRow> rows=[];
    readonly HashSet<string> refs=[];
    readonly HashSet<string> pages=[];
    int? total,pageCount;
    int count;
    bool ended;
    string? issue;

    public bool Accept(ReceiptPage page)
    {
        if(issue!=null)return false;
        bool Fail(string reason){issue=reason;return false;}
        if(page.Kind!=kind || page.Number!=count+1 || ended || !page.FilterVerified)
            return Fail("筛选条件变化、页码跳跃或重复");
        if(page.Rows.Length>200 || count>=250 || rows.Count+page.Rows.Length>10000)
            return Fail("本次记录较多，请分段选择时间");
        if(page.Total is <0 || page.Total==null && page.PageCount==null || count>0 && (total!=page.Total || pageCount!=page.PageCount))
            return Fail("总条数或总页数未知或发生变化");
        if(page.PageCount is int last && (last is <1 or >250 || page.Number>last || page.More!=(page.Number<last)))
            return Fail("页数与翻页状态不一致");
        pageCount=page.PageCount;
        if(page.Rows.Length==0 && (page.More || page.Total!=0 || count!=0))return Fail("列表仍在加载或缺页");
        total=page.Total;
        if(page.Rows.Any(row=>row.Source!=kind || row.At<0))return Fail("记录类型或时间不一致");
        // A repeated page is not a second batch. Equal rows within a page retain multiplicity.
        var signature=Ledger.Pack(page.Rows.Select(r=>new {r.Reference,r.At,r.Amount,r.Paid,r.Kind}));
        if(!pages.Add(signature))return Fail("翻页后列表没有变化");
        foreach(var row in page.Rows)
            if(row.Reference!=null && !refs.Add(row.Reference))return Fail("订单编号重复");
        if(total!=null && (rows.Count+page.Rows.Length>total || page.More!=(rows.Count+page.Rows.Length<total)))
            return Fail("页尾与总条数不一致");
        rows.AddRange(page.Rows);
        count++;
        ended=!page.More;
        return true;
    }
    public ReceiptRange Finish()=>new(rows.ToArray(),ended && issue==null && (total!=null?rows.Count==total:pageCount==count),
        issue??(ended?null:"尚未到达末页"),count);
}

public static partial class PageEvidence
{
    // Time proximity is only a suggestion. Both directions must be unique and on the same billing day.
    public static ReceiptPairing Suggest(IEnumerable<ReceiptRow> rawOrders,IEnumerable<ReceiptRow> rawActivity,int offset)
    {
        var orders=rawOrders.Where(o=>o.Kind=="order" && o.Paid!=null).OrderBy(o=>o.At).ToArray();
        var activity=rawActivity.OrderBy(a=>a.At).ToArray();
        var counts=new int[orders.Length];
        var matches=new int[activity.Length];
        Array.Fill(matches,-1);
        int first=0;
        for(int i=0;i<activity.Length;i++)
        {
            var a=activity[i];
            if(a.Amount is not >0 || a.Source!="activity")continue;
            while(first<orders.Length && orders[first].At<a.At-120000)first++;
            int found=0;
            for(int j=first;j<orders.Length && orders[j].At<=a.At;j++)
            {
                if(Day(orders[j].At,offset)!=Day(a.At,offset))continue;
                counts[j]++;found++;
                matches[i]=found==1?j:-1;
            }
        }
        var paired=new HashSet<int>();
        for(int i=0;i<activity.Length;i++)
        {
            var j=matches[i];
            if(j<0 || counts[j]!=1)continue;
            var order=orders[j];
            activity[i]=activity[i] with {Paid=order.Paid,Unit=order.Unit,Order=order.Reference,
                Kind="suggestion",Review=true,Issue=order.Issue??"时间匹配，需确认到账性质",CurrencyShown=order.CurrencyShown};
            paired.Add(j);
        }
        return new(activity,orders.Where((_,i)=>!paired.Contains(i)).ToArray());
    }
}
