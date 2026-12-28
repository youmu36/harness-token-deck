namespace Deck;

public sealed partial class Ledger
{
    // A second authorized device may have opened its own period first. Only its evidence
    // strictly after the shared cutoff belongs in that first partial account day.
    WalletDay SharedOpeningDay(WalletPeriod state,string day,long cutoff,WalletDay raw,CancellationToken cancel)
    {
        decimal credit=0,gift=0,refund=0,pending=0;
        var paid=new Dictionary<string,decimal>();
        foreach(var row in StreamRows("""
            SELECT r.data,c.v FROM wallet_entry e JOIN remote_reports r ON e.id=r.id
            LEFT JOIN config c ON c.k='mark:'||e.id
            WHERE e.period=$0 AND e.kind='report' AND e.day=$1 AND e.at>$2
            """,cancel,state.Id,day,cutoff))
        {
            var item=Unpack<Evidence>(row[0]);
            if(item.Kind!="远程到账" || item.Net is not decimal amount)continue;
            var mark=row[1]==null?null:Unpack<Marker>(row[1]);
            if(mark==null || item.From<cutoff && item.VerifiedAmount==null){pending+=amount;continue;}
            if(mark.Kind=="退款"){refund+=amount;continue;}
            if(mark.Kind is not ("充值" or "混合" or "赠送"))continue;
            credit+=mark.Credit;
            gift+=amount-mark.Credit;
            if(mark is {Unit:string unit,Paid:decimal value})paid[unit]=paid.GetValueOrDefault(unit)+value;
        }
        foreach(var row in StreamRows("""
            SELECT a.data FROM wallet_entry e JOIN actuals a ON e.id=a.id
            WHERE e.period=$0 AND e.kind='actual' AND e.day=$1 AND a.start>$2
            """,cancel,state.Id,day,cutoff))
            refund+=Unpack<Reconciliation>(row[0]).Refund;
        decimal estimate=0;
        long requests=0,missing=0;
        foreach(var row in StreamRows("""
            SELECT data FROM facts WHERE provider=$0 AND branch IS NOT NULL AND day=$1 AND at>$2
            """,cancel,state.Provider,day,cutoff))
        {
            var fact=Unpack<Fact>(row[0]);
            if(fact.Period!=state.Id)continue;
            requests++;
            if(fact.Amount is decimal value)estimate+=value;else missing++;
        }
        return raw with {Estimate=estimate,Requests=requests,Missing=missing,Credit=credit,Gift=gift,Paid=paid,Refund=refund,Unclassified=pending,IncomeComplete=false};
    }

    decimal SharedCoverage(WalletPeriod state,SyncLink link,string axis)
    {
        var cutoff=Math.Max(state.Start,link.Cutoff??state.Start);
        return StreamRows("""
            SELECT c.applied FROM wallet_coverage c JOIN wallet_supplement s ON s.id=c.supplement
            JOIN wallet_entry e ON e.id=c.evidence AND e.period=s.period AND e.kind=$2
            LEFT JOIN actuals a ON a.id=e.id AND e.kind='actual'
            WHERE s.period=$0 AND s.axis=$1 AND e.at>$3 AND (e.kind<>'actual' OR a.start>$3)
            """,default,state.Id,axis,axis=="credit"?"movement":"actual",cutoff).Sum(r=>AmountValue(r[0]));
    }
}
