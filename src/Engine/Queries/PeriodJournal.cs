using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    internal PeriodOption[] OptionsFor(string provider,CancellationToken cancel)=>
        StreamRows("""
            SELECT id,kind,startExclusive,endInclusive,data FROM wallet_period WHERE provider=$0
            ORDER BY startExclusive DESC,rowid DESC
            """,cancel,provider).Select(r=>
            {
                var data=Unpack<PeriodData>(r[4]);
                return new PeriodOption((string)r[0]!, (string)r[1]!, (long)r[2]!, (long?)r[3],
                    r[3]==null?null:data.Frozen?.Balance??data.Last?.Balance);
            }).ToArray();

    // The first, still local period can include a legacy copy which predates daily funding roles.
    bool LegacyJournal(WalletPeriod p)=>p.Start<0 && p.End==null;
    DiaryEntry? PeriodDay(WalletPeriod p,string day,CancellationToken cancel)
    {
        if(LegacyJournal(p))return LocalDay(Find<Provider>("providers",p.Provider),day,cancel);
        var d=DayOf(p.Id,day);
        decimal? estimate=d.Requests>d.Missing?d.Estimate:null;
        if(!p.Remote)
        {
            var moves=StreamRows("""
                SELECT m.data FROM wallet_entry e JOIN movements m ON e.id=m.id
                WHERE e.period=$0 AND e.kind='movement' AND e.day=$1
                """,cancel,p.Id,day).Select(r=>Unpack<Movement>(r[0])).ToArray();
            if(d.Requests==0 && moves.Length==0)return null;
            var amount=d.Requests>d.Missing || d.Spent!=0?d.Spent+d.Correction:(decimal?)null;
            return new(day,estimate,new(amount,d.Missing>0?"本地小计":"本地消费"),d.Missing,
                moves.Sum(m=>m.Credit),moves.Sum(m=>m.Gift),moves.Sum(m=>m.Kind=="校准"?m.Amount:
                    m.Kind=="本地消费校准"?0:m.BalanceDelta??0),0,amount);
        }
        var midnight=Midnight(day,p.Offset);
        long start=Math.Max(p.Start+1,midnight);
        long end=Math.Min((p.End??Now)+1,midnight+86400000);
        if(start>=end)return null;
        var entry=RemoteDay(p.Provider,day,cancel,p.Id);
        var reported=PeriodCharge(p,start,end,cancel);
        if(reported.Amount==null && entry==null && d.Requests==0)return null;
        var result=entry??new DiaryEntry(day,null,new(null,"暂无结算"),0,0,0,0,0,null);
        return result with {Expense=reported.Amount!=null?reported:result.Expense,Missing=d.Missing,Estimate=estimate,
            Refund=d.Refund};
    }

    Charge PeriodCharge(WalletPeriod p,long start,long end,CancellationToken cancel)=>
        SpendWindow(p,start,end,cancel,true);

    Charge WalletCharge(WalletPeriod state,string start,string end,CancellationToken cancel)
    {
        var first=Math.Max(state.Start+1,Midnight(start));
        var until=Math.Min((state.End??Now)+1,Midnight(end)+86400000L);
        if(state.Remote)
        {
            var expense=PeriodCharge(state,first,until,cancel);
            if(expense.Amount!=null)return expense;
        }
        decimal? amount=null;
        long missing=0;
        foreach(var row in StreamRows("SELECT data FROM wallet_day WHERE period=$0 AND day BETWEEN $1 AND $2",
            cancel,state.Id,start,end))
        {
            var d=Unpack<WalletDay>(row[0]);
            if(state.Remote)
            {
                if(d.Inferred!=null)amount=(amount??0)+d.Inferred.Value;
            }
            else if(d.Requests>d.Missing || d.Spent!=0)amount=(amount??0)+d.Spent+d.Correction;
            missing+=d.Missing;
        }
        return new(amount,state.Remote?amount==null?"暂无结算":"余额推算":missing>0?"本地小计":"本地消费");
    }
}
