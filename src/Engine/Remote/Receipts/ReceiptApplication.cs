using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    string? ApplyReceiptBatch(ReceiptRun run,ReceiptBatch batch)
    {
        var state=Period(run.Binding.Provider);
        var user=run.Binding.User??run.Through.AccountId?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Require(state.Remote && state.Id==run.Period && user!=null && batch.Account==user,"核对账户不符");
        var items=batch.Items;
        Require(items.Length<=500 && items.All(x=>x.At>run.From && x.At<=run.Through.At && x.Amount>0 &&
            x.Reference.Length is >0 and <512 && x.Paid is not <0 && x.Bonus>=0 && x.Bonus<=x.Amount));
        var refs=items.SelectMany(i=>i.References()).ToArray();
        Require(refs.Distinct().Count()==refs.Length,"订单凭据重复");
        var fresh=new List<Deposit>();
        foreach(var item in items.OrderBy(i=>i.At))
        {
            if(!ReceiptSeen(state,item)){fresh.Add(item);continue;}
            EnrichAutomaticReceipt(state,item);
        }
        // A balance-only observation may cover several successful orders. Each order
        // keeps its own stable identity, even if their sum differs from the net delta.
        if(ActiveLink(state) is {Split:true} || One("""
            SELECT 1 FROM book_credit WHERE period=$0 AND at>$1 AND at<=$2
            AND json_extract(data,'$.kind')='pending' LIMIT 1
            """,state.Id,run.From,run.Through.At)!=null)
        {
            var skipped=false;
            foreach(var item in fresh)
            {
                if(item.Review || item.At<=state.Start || OverlappingReceipt(state,item) ||
                    item.Reference.StartsWith("log:",StringComparison.Ordinal) ||
                    item.Reference.StartsWith("redeem:",StringComparison.Ordinal) && item.OtherReference==null)
                {skipped=true;continue;}
                var observation=new Evidence(Id(),state.Provider,run.Binding.Id,run.From,item.At,
                    Day(item.At,state.Offset),run.Through.Balance,null,item.Amount);
                PostVerified(state,observation,item);
            }
            return skipped || items.Length==0?"部分到账缺少独立订单，请在待核对中确认":null;
        }
        var reports=ReplaceableReports(state,run.From,run.Through.At);
        var used=new HashSet<string>();
        int completed=0;
        string? issue=null;
        foreach(var report in reports)
        {
            var matching=fresh.Where(x=>x.At>report.From && x.At<=report.At).ToArray();
            // An isolated redemption can corroborate a new Vankit signal without proving its payment.
            var provisional=run.Mode=="recent" && run.Binding.Address=="https://sub.vankit.top" &&
                matching is [{Review:false,Paid:null,OtherReference:null}] &&
                matching[0].Reference.StartsWith("redeem:",StringComparison.Ordinal) &&
                One("SELECT 1 FROM receipt_signal WHERE attempt=$0 AND report=$1",run.Id,report.Id)!=null;
            var reason=matching.Length==0?"未找到同期成功订单":
                matching.Any(x=>x.Review)?"渠道、退款或交易状态待复核":
                matching.Any(x=>x.At/1000==state.Start/1000 || used.Contains(x.Reference) || OverlappingReceipt(state,x))
                    ?"凭据重叠或处在开账边界":
                matching.Any(x=>x.Reference.StartsWith("log:",StringComparison.Ordinal) && report.Debit==null)?"仅有充值日志，缺少可比扣费":
                !provisional && matching.Any(x=>x.Reference.StartsWith("redeem:",StringComparison.Ordinal))?"仅有兑换，需核对充值或赠送":
                matching.Sum(x=>x.Amount)!=report.Net?"订单额度与到账不符，请核对同期消费":null;
            if(reason!=null){issue??=reason;continue;}
            RemoveCandidate(state,report);
            foreach(var item in matching)PostVerified(state,report,provisional?
                item with {Proof="默认充值 · 兑换到账，可在流水更正"}:item);
            completed++;
            foreach(var item in matching)used.Add(item.Reference);
        }
        if(issue!=null)return issue;
        if(completed!=reports.Length || used.Count!=fresh.Count)return "存在未配对订单，已保留原账目";
        return completed>0 || items.Length>0?null:"未查到可核实的成功订单";
    }

    // Both pre-upgrade pending amounts and untouched inferred credits can be replaced.
    // Keep the signal for queue history, but never move or delete manually covered evidence.
    Evidence[] ReplaceableReports(WalletPeriod state,long from,long through)=>StreamRows("""
        SELECT r.data FROM wallet_entry e JOIN remote_reports r ON e.id=r.id
        WHERE e.period=$0 AND e.kind='report' AND e.at>$1 AND e.at<=$2
          AND (EXISTS(SELECT 1 FROM config WHERE k='pending:'||e.id) OR
               EXISTS(SELECT 1 FROM receipt_signal WHERE report=e.id AND period=e.period))
          AND NOT EXISTS(SELECT 1 FROM wallet_coverage WHERE evidence='remote:'||e.id)
        ORDER BY e.at
        """,default,state.Id,from,through).Select(r=>Unpack<Evidence>(r[0]))
        .Where(e=>e is {Kind:"远程到账",Revision:0,VerifiedAmount:null}).ToArray();

    void RemoveCandidate(WalletPeriod state,Evidence report)
    {
        Require(report.Revision==0 && report.VerifiedAmount==null);
        if(MarkOf(report.Id)!=null)
        {
            var key="remote:"+report.Id;
            RemoveReceipt(Find<Movement>("movements",key));
            Run("DELETE FROM movements WHERE id=$0",key);
            Run("DELETE FROM wallet_entry WHERE kind='movement' AND id=$0",key);
        }
        else
        {
            var day=DayOf(state.Id,report.Day);
            SaveDay(state.Id,report.Day,day with {Unclassified=day.Unclassified-report.Net!.Value});
        }
        Run("DELETE FROM config WHERE k IN ($0,$1)","pending:"+report.Id,"mark:"+report.Id);
        Run("DELETE FROM remote_reports WHERE id=$0",report.Id);
        Run("DELETE FROM wallet_entry WHERE kind='report' AND id=$0",report.Id);
    }
    void PostVerified(WalletPeriod state,Evidence observed,Deposit item)
    {
        var e=observed with {Id=Id(),Day=Day(item.At,state.Offset),At=item.At,ObservedAt=observed.At,
            Net=item.Amount,Candidate=null,Debit=null,LocalEstimate=null,Proof=item.Proof,
            VerifiedAmount=item.Amount,PaymentUnknown=item.Paid==null,Payment=null,Original=null,Revision=0};
        ReportObservation(e,"远程到账");
        ClassifyCurrent(e.Id,WithPaymentDefault(state,DepositMark(item),observed.Payment),null,0,automatic:true,deposit:item);
        RememberReceipt(state,item,e.Id);
    }
    bool ReceiptSeen(WalletPeriod state,Deposit item)=>One("""
        SELECT 1 FROM receipt_evidence WHERE account=$0 AND source='deposit' AND reference IN ($1,$2,$3)
        """,state.Account,item.Reference,item.OtherReference,item.OrderNumber)!=null;

    // Enrich a payment only on the same stable order id. An explicit edit increments Revision,
    // permanently giving the local decision priority over subsequent order refreshes.
    void EnrichAutomaticReceipt(WalletPeriod state,Deposit item)
    {
        if(item.Review || item.Paid==null || item.Unit is not ("CNY" or "USD"))return;
        if(One("""
            SELECT r.data FROM receipt_evidence e JOIN remote_reports r ON r.id=e.report
            WHERE e.period=$0 AND e.source='deposit' AND e.reference=$1
            """,state.Id,item.Reference) is not string data)return;
        var report=Unpack<Evidence>(data);
        if(report is not {Revision:1,PaymentUnknown:true} || report.Net!=item.Amount ||
            report.At!=item.At || report.Proof=="网页核对" ||
            MarkOf(report.Id) is not {Kind:"充值" or "混合"} mark ||
            mark.Credit!=item.Amount-item.Bonus ||
            One("SELECT 1 FROM wallet_coverage WHERE evidence=$0","remote:"+report.Id)!=null)return;
        Run("UPDATE remote_reports SET data=$0 WHERE id=$1",Pack(report with {PaymentUnknown=false,Proof=item.Proof}),report.Id);
        ClassifyCurrent(report.Id,DepositMark(item),null,report.Revision);
    }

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
        foreach(var reference in item.References())
            Run("""
                INSERT INTO receipt_evidence VALUES($0,$1,$2,'deposit',$3,$4,$5,1,$6)
                """,Id(),state.Id,state.Account,reference,item.At,report,Pack(item));
    }
}
