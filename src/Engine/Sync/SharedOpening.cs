namespace Deck;

public sealed partial class Ledger
{
    // Only fill a skipped axis. A confirmed zero is a decision too. If this device
    // opened later, its lifetime figure can already include days in the backup.
    decimal? MissingOpening(WalletPeriod state,CloudWallet shared,string field)
    {
        if(!state.Remote || state.Replica || field is not ("pastCredit" or "pastSpent"))return null;
        var credit=field=="pastCredit";
        if(!(credit?shared.CreditPending:shared.SpendPending))return null;
        var baseline=Unpack<Baseline>(One("SELECT data FROM wallet_baseline WHERE period=$0",state.Id));
        if(credit?baseline.Credit.Choice=="skip" && !state.Data.CreditChecked:
            baseline.Spend.Choice=="skip" && !state.Data.SpendChecked)return null;
        var axis=credit?"credit":"spend";
        if(state.Start<=shared.Cutoff)return AxisTotal(state,axis,shared.Cutoff);
        var amount=PastAmount(state,axis);
        var end=Rules.Day(state.Start,state.Offset);
        var group=new List<PublishedDay>();
        bool DeductDay()
        {
            var row=RemoteDays.Select(group);
            if(credit?row.IncomeConflict:row.SpendConflict)return false;
            amount-=credit?row.Income?.Credit??0:row.Expense??0;
            group.Clear();
            return amount>=0;
        }
        foreach(var r in StreamRows("""
            SELECT d.device,d.lineage,d.data FROM sync_peer_day d LEFT JOIN sync_retired t USING(space,device,lineage)
            WHERE d.space=$0 AND d.wallet=$1 AND d.period=$2 AND d.stream='remoteDay' AND d.day<=$3
                AND (t.through IS NULL OR d.day<=t.through) ORDER BY d.day
            """,default,syncSpace,shared.WalletId,shared.PeriodId,end))
        {
            var day=Unpack<CloudDay>(r[2]);
            if(day.Deleted)continue;
            if(group.Count>0 && day.Day!=group[0].Value.Day && !DeductDay())return null;
            // A daily aggregate cannot be split at an arbitrary time.
            if(day.Day==end && day.Through>state.Start && (credit?day.Money!.Credit>0:day.Money!.Actual>0))return null;
            group.Add(new((string)r[0]!, (string)r[1]!,day));
        }
        return group.Count==0 || DeductDay()?amount:null;
    }

    void FillMissingOpening(SyncLink link,WalletPeriod state,CloudWallet shared)
    {
        if(!state.Remote || state.Replica || !shared.CreditPending && !shared.SpendPending)return;
        var values=SharedValues(link.WalletId);
        foreach(var field in new[]{"pastCredit","pastSpent"})
        {
            if((field=="pastCredit"?link.CreditPendingAtLink:link.SpendPendingAtLink)==false)continue;
            var nodes=values.Where(v=>v.Field==field).ToArray();
            if(nodes is not [{Amount:0}] || MissingOpening(state,shared,field) is not decimal amount)continue;
            StoreShared(link.WalletId,new(Id(),field,amount,[nodes[0].Id]));
            MarkSync("","state");
        }
    }

    // Older clients could mark a joining device's known values as already exported
    // while the sole shared node was still a skipped zero. Repair after a full pull.
    internal void RepairOpenings(SyncIdentity owner)
    {
        Write(()=>
        {
            RequireScope(owner);
            foreach(var link in SyncLinks().Where(l=>!l.Modern && l.Mode=="remote"))
            {
                if(One("""
                    SELECT 1 FROM sync_shared WHERE space=$0 AND wallet=$1 GROUP BY field
                    HAVING count(*)=1 AND json_extract(data,'$.amount')=0 LIMIT 1
                    """,owner.Space,link.WalletId)==null)continue;
                var peers=Rows("""
                    SELECT p.data FROM sync_peer_state p LEFT JOIN sync_retired t USING(space,device,lineage)
                    WHERE p.space=$0 AND p.wallet=$1 AND t.through IS NULL
                    """,owner.Space,link.WalletId)
                    .Select(r=>Unpack<CloudWallet>(r[0])).ToArray();
                if(peers.Length==0)continue;
                var latest=RemoteDays.Latest(peers);
                if(!latest.CreditPending && !latest.SpendPending)continue;
                var state=Period(link.Provider);
                if(state.Replica)continue;
                if(state.Start!=link.Cutoff && link.CreditPendingAtLink==null && link.SpendPendingAtLink==null)
                {
                    var upgraded=link with {CreditPendingAtLink=latest.CreditPending,SpendPendingAtLink=latest.SpendPending};
                    Run("UPDATE sync_link SET data=$0 WHERE space=$1 AND wallet=$2",Pack(upgraded),owner.Space,link.WalletId);
                    MarkSync("","state");
                    remoteViews.Remove(state.Id);
                }
                FillMissingOpening(link,state,peers[0] with
                    {CreditPending=latest.CreditPending,SpendPending=latest.SpendPending});
            }
        });
    }

    // A second authorized device may have opened its own period first. Only its evidence
    // strictly after the shared cutoff belongs in that first partial account day.
    WalletDay SharedOpeningDay(WalletPeriod state,string day,long cutoff,WalletDay raw,CancellationToken cancel)
    {
        decimal credit=0,gift=0,refund=0,pending=0,defaultCredit=0;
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
            if(item.PaymentUnknown && mark.Paid!=null)defaultCredit+=mark.Credit;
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
        return raw with {Estimate=estimate,Requests=requests,Missing=missing,Credit=credit,Gift=gift,Paid=paid,Refund=refund,
            Unclassified=pending,IncomeComplete=false,DefaultCredit=defaultCredit};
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
