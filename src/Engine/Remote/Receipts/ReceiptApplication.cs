using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    bool ApplyReceiptBatch(ReceiptRun run,ReceiptBatch batch)
    {
        var state=Period(run.Binding.Provider);
        var user=run.Binding.User??run.Through.AccountId?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Require(state.Remote && state.Id==run.Period && user!=null && batch.Account==user,"核对账户不符");
        var items=batch.Items;
        Require(items.Length<=500 && items.All(x=>x.At>run.From && x.At<=run.Through.At && x.Amount>0 &&
            x.Reference.Length is >0 and <512 && x.Paid is not <0 && x.Bonus>=0 && x.Bonus<=x.Amount));
        var fresh=items.Where(i=>!ReceiptSeen(state,i)).OrderBy(x=>x.At).ToArray();
        var reports=StreamRows("""
            SELECT r.data FROM wallet_entry e JOIN remote_reports r ON e.id=r.id
            JOIN config c ON c.k='pending:'||e.id
            WHERE e.period=$0 AND e.kind='report' AND e.at>$1 AND e.at<=$2
            ORDER BY e.at
            """,default,state.Id,run.From,run.Through.At).Select(r=>Unpack<Evidence>(r[0])).ToArray();
        var used=new HashSet<string>();
        int completed=0;
        foreach(var report in reports)
        {
            if(report.Revision!=0 || MarkOf(report.Id)!=null)continue;
            var matching=fresh.Where(x=>x.At>report.From && x.At<=report.At).ToArray();
            if(matching.Length==0 || matching.Any(x=>x.Review || x.At/1000==state.Start/1000 || used.Contains(x.Reference)) ||
                matching.Sum(x=>x.Amount)!=report.Net || matching.Any(x=>x.Reference.StartsWith("redeem:",StringComparison.Ordinal)))continue;
            // A single receipt, like a batch, belongs to the actual occurrence day, not the observation day.
            if(matching.Any(i=>OverlappingReceipt(state,i)))continue;
            RemoveCandidate(state,report);
            foreach(var item in matching)PostVerified(state,report,item);
            completed++;
            foreach(var item in matching)used.Add(item.Reference);
        }
        return completed==reports.Length && used.Count==fresh.Length && (completed>0 || items.Length>0);
    }

    void RemoveCandidate(WalletPeriod state,Evidence report)
    {
        Require(report.Revision==0 && MarkOf(report.Id)==null);
        var day=DayOf(state.Id,report.Day);
        SaveDay(state.Id,report.Day,day with {Unclassified=day.Unclassified-report.Net!.Value});
        Run("DELETE FROM config WHERE k=$0","pending:"+report.Id);
        Run("DELETE FROM remote_reports WHERE id=$0",report.Id);
        Run("DELETE FROM wallet_entry WHERE kind='report' AND id=$0",report.Id);
    }
    void PostVerified(WalletPeriod state,Evidence observed,Deposit item)
    {
        var e=observed with {Id=Id(),Day=Day(item.At,state.Offset),At=item.At,ObservedAt=observed.At,
            Net=item.Amount,Candidate=null,Debit=null,LocalEstimate=null,Proof=item.Proof,
            VerifiedAmount=item.Amount,PaymentUnknown=item.Paid==null,Original=null,Revision=0};
        ReportObservation(e,"远程到账");
        ClassifyCurrent(e.Id,DepositMark(item),null,0);
        RememberReceipt(state,item,e.Id);
    }
    bool ReceiptSeen(WalletPeriod state,Deposit item)=>One("""
        SELECT 1 FROM receipt_evidence WHERE account=$0 AND source='deposit' AND reference IN ($1,$2)
        """,state.Account,item.Reference,item.OtherReference)!=null;

    bool OverlappingReceipt(WalletPeriod state,Deposit item)
    {
        // An order, a log and an activity may describe one deposit using different identifiers.
        // No identifiers are inferred solely from a nearby timestamp. Keep such a match for review.
        var web=item.Proof=="网页核对";
        return StreamRows("""
            SELECT data FROM receipt_evidence WHERE period=$0 AND source='deposit' AND at BETWEEN $1 AND $2
            """,default,state.Id,item.At-120000,item.At+120000)
            .Select(r=>Unpack<Deposit>(r[0])).Any(prior=>prior.Amount==item.Amount &&
                (prior.Proof=="网页核对")!=web);
    }

    void RememberReceipt(WalletPeriod state,Deposit item,string report)
    {
        foreach(var reference in new[]{item.Reference,item.OtherReference}.OfType<string>())
            Run("""
                INSERT INTO receipt_evidence VALUES($0,$1,$2,'deposit',$3,$4,$5,1,$6)
                """,Id(),state.Id,state.Account,reference,item.At,report,Pack(item));
    }
}
