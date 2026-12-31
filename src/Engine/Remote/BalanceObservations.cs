using static Deck.Rules;
using System.Globalization;
using System.Text.Json;

namespace Deck;

public sealed partial class Ledger
{
    public event Action? ReceiptsQueued;

    public void Observe(Binding binding,Reading next,ReceiptBatch? details=null,string? detailFailure=null)
    {
        bool queued=false;
        Write(()=>queued=ObserveCore(binding,next,details,detailFailure));
        if(queued)ReceiptsQueued?.Invoke();
    }

    bool ObserveCore(Binding binding,Reading next,ReceiptBatch? details,string? detailFailure)
    {
        if(Remote(binding.Provider) is not Binding current || current.Id!=binding.Id) return false;
        bool queued=false;
        var state=Period(current.Provider);
        var old=current.Last;
        if(old!=null && next.At<=old.At) return false;
        Require(next.Used is not <0);
        Require(old?.AccountId==null || next.AccountId==old.AccountId,"账户身份已改变，请重新绑定");
        var (comparable,debit,net)=BalanceDelta.Between(old,next);
        var day=Day(next.At,Settings.Offset);
        var e=new Evidence(Id(),current.Provider,current.Id,old?.At??next.At,next.At,day,next.Balance,debit,net);
        // Keep one continuous cumulative-debit interval per account and day, without balance jitter.
        if(debit!=null)
        {
            var prior=One("SELECT data FROM evidence WHERE provider=$0 AND binding=$1 AND day=$2 ORDER BY rowid DESC LIMIT 1",e.Provider,e.Binding,day);
            var previous=prior==null?null:Unpack<Evidence>(prior);
            var edge=e with {Net=null};
            if(previous?.At==e.From && previous.Debit!=null && Day(e.From,Settings.Offset)==day &&
                Day(previous.From,Settings.Offset)==day)
            {
                edge=edge with {From=previous.From,Id=previous.Id,Debit=previous.Debit+debit};
                Run("UPDATE evidence SET data=$0 WHERE id=$1",Pack(edge),edge.Id);
            }
            else Run("INSERT INTO evidence VALUES($0,$1,$2,$3,$4)",edge.Id,edge.Provider,edge.Binding,day,Pack(edge));
            if(state.Remote)TagEntry("counter",edge.Id,edge.Provider,day,edge.At,state.Id);
        }
        RemotePeriod? period=current.Period;
        if(!comparable)
        {
            ReportObservation(e,old==null?"初始基线":"计量口径变化，重新建立基线");
            period=null;
        }
        else if(state.Remote && (startingAccounts.GetValueOrDefault(current.Id)==old!.At ||
            ActiveLink(state) is {Split:true}))
        {
            // The first successful read may follow hours of unobserved activity.
            // Never query orders just because the app started, even on a balance delta.
            var cold=startingAccounts.GetValueOrDefault(current.Id)==old.At;
            var change=next.Balance-old.Balance;
            // A real counter is authoritative. On balance-only sites a priced local
            // request may explain a net decrease; never count an estimate as an order.
            var estimate=debit==null && !cold && change<0?IntervalSpend(e.Provider,old.At,next.At):null;
            var income=next.Recharged-old.Recharged??change+(debit??0);
            // Tiny differences in local estimates are not a reason to poll the order API.
            if(income<=0 && estimate!=null && change+estimate>=1)income=change+estimate.Value;
            var expense=debit??-change;
            if(income>0)
            {
                RememberCheck(state,"credit",old.At,next.At,income,next.Balance);
                if(!cold && (current.Kind=="New API" || current.Kind=="sub2api 账户" && old.AccountId!=null))
                    queued=SignalReceipt(state,current,e,income);
            }
            if(expense>0)RememberCheck(state,"spend",old.At,next.At,expense,next.Balance);
            period=null;
        }
        else
        {
            var changed=next.Balance!=old!.Balance || debit>0;
            var estimate=!state.Remote && debit==null?IntervalSpend(e.Provider,old.At,next.At):null;
            var increase=old.AccountId!=null?next.Recharged-old.Recharged:null;
            if(changed || period!=null || estimate>0 || increase>0 || details?.Items.Length>0)
            {
                period??=new(old.At,old.Balance,0);
                period=period with { Debit=period.Debit+debit };
                // A released hold can offset earlier negative residuals. Do not count it as new money.
                var residual=next.Balance-period.Opening+(period.Debit??0)-period.Receipts+period.Rounding;
                var candidate=net!.Value+(estimate??0);
                if(period.Debit!=null)candidate=Math.Min(candidate,residual);
                var verified=!state.Remote && details!=null && MergeDeposits(current,next,details,e,ref period);
                // The upstream counter covers all positive credits. Treat it as an interval total,
                // never a payment receipt or proof of the number of orders.
                if(!verified && (increase>0 || (state.Remote?increase==null && candidate>0:candidate>=1m)))
                {
                    var incoming=increase>0?increase.Value:state.Remote?candidate:decimal.Ceiling(candidate);
                    var receipt=e with {Id=Id(),Net=incoming,BalanceDelta=next.Balance-old.Balance,
                        LocalEstimate=estimate,PaymentUnknown=state.Remote,Candidate=increase>0?null:candidate,Proof=increase>0?"账户累计增加 · 区间合计":null,
                        Payment=state.Remote?new(state.Data.PaymentRate,state.Data.PaymentCurrency??state.Unit):null};
                    ReportObservation(receipt,"远程到账",booked:state.Remote);
                    if(state.Remote)
                    {
                        // Revision zero is replaceable until the user edits or covers the posting.
                        Classify(receipt,WithPaymentDefault(state,new("充值",incoming),receipt.Payment));
                        queued=SignalReceipt(state,current,receipt,incoming);
                    }
                    else if(Candidates(receipt).Length>0 || increase>0 && Math.Abs(candidate-incoming)>.000001m)
                        Put("pending:"+receipt.Id,e.Provider);
                    else Classify(receipt,new("充值"));
                    period=period with { Receipts=period.Receipts+incoming,Rounding=period.Rounding+(increase>0?0:incoming-candidate) };
                }
                // No posting on every poll. Close once after the last branch and a stable reading.
                if(!changed && !verified && !(increase>0) && !Active(e.Provider) && CaughtUp(e.Provider))
                {
                    var balanceChange=next.Balance-period.Opening-period.Receipts;
                    if(period.Debit>0 || period.Debit==null && balanceChange<0)
                    {
                        var summary=e with {From=period.From,Debit=period.Debit,
                            Net=period.Debit==null?balanceChange:null};
                        // Rounding an inferred credit up can create a residual without an actual drop.
                        if(period.Debit==null && balanceChange+period.Rounding>=0)
                            summary=summary with {SuspectedOtherDevice=false};
                        ReportObservation(summary,"静默汇总");
                    }
                    period=null;
                }
            }
        }
        Put("binding:"+current.Provider,current with {Last=next,State="已同步",Stale=false,Failures=0,LoginFailures=0,LastFailure=null,NeedsLogin=false,Paused=false,Period=period,
            DetailSince=!comparable?next.At:current.DetailSince??old!.At,
            DetailState=detailFailure??(details==null?current.DetailState:details.State+" · "+details.Items.Length+" 条候选")});
        if(state.Remote)
        {
            if(debit>0)
            {
                var d=DayOf(state.Id,day);
                if(Day(e.From,state.Offset)==day)
                    SaveDay(state.Id,day,d with {Actual=(d.Actual??0)+debit,Through=next.At});
                Revise(current.Provider);
            }
            var interrupted=old!=null && (!comparable || old.Used.HasValue!=next.Used.HasValue);
            Run("UPDATE wallet_period SET data=$0 WHERE id=$1",Pack(state.Data with
                {Last=next,Open=period,CounterInterrupted=state.Data.CounterInterrupted || interrupted,
                    Site=new(current.Kind,current.Address)}),state.Id);
            if(old?.Balance!=next.Balance || interrupted || old?.Used!=next.Used ||
                syncSpace!=null && ActiveLink(state)?.Cutoff is long cutoff && old?.At<cutoff && next.At>=cutoff)
                SyncWalletChanged(current.Provider);
            Run("UPDATE wallet_state SET readingRevision=readingRevision+1,status='connected' WHERE provider=$0",current.Provider);
        }
        return queued;
    }
    // Same boundaries as calibration. Only priced live facts from this provider are evidence.
    decimal? IntervalSpend(string provider,long from,long until)
    {
        decimal? total=null;
        foreach(var row in IntervalCharges(provider,from,until,default))
        {
            if(row.Amount==null)return null;
            total=(total??0)+row.Amount.Value;
        }
        return total;
    }
    void IndexReport(Evidence e)=>Run("INSERT INTO remote_days VALUES($0,$1,$2)",e.Id,e.Provider,e.Day);

    void ReportObservation(Evidence e,string kind,bool booked=false)
    {
        var report=e with {Kind=kind};
        if(kind=="静默汇总")report=WithDeviceHint(report);
        Run("INSERT INTO remote_reports VALUES($0,$1,$2)",e.Id,e.Provider,Pack(report));
        var version=(long)One("PRAGMA user_version")!;
        if(version>=108)IndexReport(e);
        if(version>=110)
        {
            TagEntry("report",e.Id,e.Provider,e.Day,e.At);
            if(kind is "远程到账" or "静默汇总" && Period(e.Provider) is {Remote:true} state)
            {
                Revise(e.Provider);
                var d=DayOf(state.Id,e.Day);
                if(kind=="远程到账")d=d with {IncomeComplete=false,Unclassified=d.Unclassified+(booked?0:e.Net??0)};
                else if(e.Debit==null && e.Net<0 && Day(e.From,state.Offset)==e.Day)
                    d=d with {Inferred=(d.Inferred??0)-e.Net};
                SaveDay(state.Id,e.Day,d with {Through=Math.Max(d.Through,e.At)});
            }
        }
    }
}

internal readonly record struct BalanceDelta(bool Comparable,decimal? Debit,decimal? Net)
{
    internal static BalanceDelta Between(Reading? old,Reading next)
    {
        if(old==null || old.Scale!=next.Scale || next.Used<old.Used || next.Recharged<old.Recharged)
            return default;
        var debit=next.Used-old.Used;
        return new(true,debit,next.Balance-old.Balance+(debit??0));
    }
}
