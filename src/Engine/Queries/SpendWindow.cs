namespace Deck;

public sealed partial class Ledger
{
    // Normalize imported [from,until) and observed (from,at] to the same millisecond range.
    readonly record struct ChargeSpan(long Start,long End,decimal Amount,int Rank);

    IEnumerable<ChargeSpan> ChargeSpans(WalletPeriod period,long start,long end,CancellationToken cancel,bool includeEstimates)
    {
        foreach(var row in StreamRows("""
            SELECT a.data FROM wallet_entry e JOIN actuals a ON a.id=e.id
            WHERE e.period=$0 AND e.kind='actual' AND a.start>=$1 AND a.finish<=$2 ORDER BY a.start
            """,cancel,period.Id,start,end))
        {
            var a=Unpack<Reconciliation>(row[0]);
            yield return new(a.From,a.Until,NetExpense(a),3);
        }
        foreach(var row in StreamRows("""
            SELECT c.data FROM wallet_entry e JOIN evidence c ON c.id=e.id
            WHERE e.period=$0 AND e.kind='counter' AND e.at>=$1 AND e.at<$2
            """,cancel,period.Id,start,end))
        {
            var e=Unpack<Evidence>(row[0]);
            if(e.From>=start-1 && e.At<end && e.Debit is decimal charge)
                yield return new(e.From+1,e.At+1,charge,2);
        }
        if(!includeEstimates)yield break;
        foreach(var row in StreamRows("""
            SELECT r.data FROM wallet_entry e JOIN remote_reports r ON r.id=e.id
            WHERE e.period=$0 AND e.kind='report' AND e.at>=$1 AND e.at<$2
            """,cancel,period.Id,start,end))
        {
            var e=Unpack<Evidence>(row[0]);
            if(e.Kind=="静默汇总" && e.From>=start-1 && e.Debit==null && e.Net<0)
                yield return new(e.From+1,e.At+1,-e.Net.Value,1);
        }
    }

    Charge SpendWindow(WalletPeriod period,long start,long end,CancellationToken cancel,bool includeEstimates)
    {
        decimal? total=null;
        long cursor=start;
        bool complete=true,estimated=false,imported=false;
        var group=new List<ChargeSpan>();
        long until=0;
        // Only compare evidence covering the same connected interval. Never prorate a counter.
        void AddGroup()
        {
            if(group.Count==0)return;
            var first=group[0].Start;
            var best=group.Max(x=>x.Rank);
            var chosen=group.Where(x=>x.Rank==best).ToArray();
            bool full=chosen[0].Start==first && chosen[^1].End==until;
            for(int i=1;full && i<chosen.Length;i++)full=chosen[i].Start==chosen[i-1].End;
            if(!full && best==3)
            {
                // A complete trusted counter is stronger than a partial imported interval.
                var counters=group.Where(x=>x.Rank==2).ToArray();
                if(counters.Length>0 && counters[0].Start==first && counters[^1].End==until &&
                    counters.Zip(counters.Skip(1)).All(p=>p.First.End==p.Second.Start))
                {
                    chosen=counters;full=true;
                }
            }
            complete&=full && first==cursor;
            cursor=chosen[^1].End;
            foreach(var item in chosen)
            {
                total=(total??0)+item.Amount;
                estimated|=item.Rank==1;
                imported|=item.Rank==3;
            }
            group.Clear();
        }
        foreach(var span in ChargeSpans(period,start,end,cancel,includeEstimates).OrderBy(x=>x.Start))
        {
            if(span.Start>=until)AddGroup();
            group.Add(span);
            until=Math.Max(until,span.End);
        }
        AddGroup();
        if(total==null)return new(null,"暂无结算");
        var basis=estimated?"含余额推算":complete && cursor>=end?"实扣":imported?"部分实扣":"已结区间";
        return new(total,basis,cursor);
    }
}
