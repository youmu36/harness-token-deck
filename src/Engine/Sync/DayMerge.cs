using static Deck.Rules;
namespace Deck;

public sealed record PublishedDay(string Device,string Lineage,CloudDay Value);
public sealed record DeviceSummary(long Tokens,long Requests,long Unknown,decimal? HitPercent,decimal? Tps,
    Dictionary<string,decimal> Cost,decimal? Balance,decimal? Actual,decimal? Estimate,decimal? Difference,
    decimal Pending,decimal PostedSpend,decimal Credit,decimal Gift,Dictionary<string,decimal> Paid,int PartialDays,
    int Conflicts,decimal? TotalCredit=null,decimal? TotalSpent=null,long? ObservedAt=null,bool EstimatedSpeed=false,
    decimal Refund=0,bool CreditConflict=false,bool SpendConflict=false,bool BalanceConflict=false,bool EstimatedCharge=false,
    decimal Recalculated=0,string? CalibrationDay=null,bool CreditPending=false,bool SpendPending=false);

public static class DayMerge
{
    public static PublishedDay[] Latest(IEnumerable<PublishedDay> versions)
    {
        var latest=new Dictionary<(string,string,string,string,string,string),PublishedDay>();
        foreach(var item in versions)
        {
            var d=item.Value;
            var key=(item.Device,item.Lineage,d.WalletId,d.PeriodId,d.Day,d.Stream);
            if(latest.TryGetValue(key,out var old))
            {
                if(d.Revision<old.Value.Revision)continue;
                if(d.Revision==old.Value.Revision)
                {
                    Require(Ledger.Pack(old.Value)==Ledger.Pack(d),"同一设备的同版日账不一致");
                    continue;
                }
            }
            latest[key]=item;
        }
        return latest.Values.Where(d=>!d.Value.Deleted).ToArray();
    }

    public static DeviceSummary Combine(IEnumerable<PublishedDay> raw,IReadOnlyList<CloudWallet> states)
    {
        var days=Latest(raw);
        var totals=new UsageAccumulator();
        foreach(var d in days.Where(x=>x.Value.Stream=="usage"))totals.Include(d.Value);
        return Aggregate(days,states,totals,true);
    }

    internal static DeviceSummary Aggregate(IReadOnlyList<PublishedDay> days,IReadOnlyList<CloudWallet> states,
        UsageAccumulator totals,bool whole)
    {
        decimal pending=0,spent=0,credit=0,gift=0,adjustment=0;
        decimal? actual=null,estimate=null,balance=null,allCredit=null,allSpent=null;
        long? observed=null;
        decimal refund=0,recalculated=0;
        string? calibrationDay=null;
        bool creditPending=false,spendPending=false;
        bool incomeConflict=false,spendConflict=false,balanceConflict=false,estimateOnly=false;
        var paid=new Dictionary<string,decimal>();
        var incomplete=new HashSet<string>();
        int conflicts=0;
        var wallet=states.FirstOrDefault();
        var local=wallet?.Mode=="local";
        var unit=wallet?.Unit;
        if(wallet!=null)
        {
            Require(states.All(w=>w.WalletId==wallet.WalletId && w.PeriodId==wallet.PeriodId && w.AccountRef==wallet.AccountRef &&
                w.Mode==wallet.Mode && w.Unit==unit && w.Offset==wallet.Offset && w.Cutoff==wallet.Cutoff),"钱包期间、账户或币种不同");
            Require(days.All(x=>x.Value.WalletId==wallet.WalletId && x.Value.Offset==wallet.Offset &&
                (x.Value.Stream=="usage" || x.Value.PeriodId==wallet.PeriodId && x.Value.Money?.Unit==unit)),"共享范围不一致");
        }
        void AddMoney(DayMoney d)
        {
            credit+=d.Credit;gift+=d.Gift;
            pending+=d.Pending;spent+=d.Spent+d.Correction;
            adjustment+=d.Adjustment-d.Spent;
            foreach(var (c,amount) in d.Paid)paid[c]=paid.GetValueOrDefault(c)+amount;
        }
        foreach(var row in days.Where(x=>x.Value.Stream=="localDay"))AddMoney(row.Value.Money!);

        // Remote totals are an account observation, never the sum of two devices' copies.
        var covered=new HashSet<string>();
        foreach(var group in days.Where(x=>x.Value.Stream=="remoteDay").GroupBy(x=>x.Value.Day))
        {
            var selection=RemoteDays.Select(group);
            if(selection.Partial)incomplete.Add(group.Key);
            conflicts+=selection.Conflicts;
            incomeConflict|=selection.IncomeConflict;
            spendConflict|=selection.SpendConflict;
            refund+=selection.Refund??0;
            if(selection.Income!=null)AddMoney(selection.Income);
            if(selection.Expense!=null)
            {
                actual=(actual??0)+selection.Expense.Value;
                covered.Add(group.Key);
                estimateOnly|=group.All(x=>x.Value.Money!.Basis=="含余额推算" || x.Value.Money.Actual==null);
            }
        }
        if(wallet!=null)
        {
            var fields=states.SelectMany(x=>x.Values).ToArray();
            decimal Field(string key)
            {
                var value=SharedMerge.Resolve(wallet.WalletId,key,fields);
                if(value.Conflict!=null)conflicts++;
                return value.Value?.Amount??0;
            }
            if(local)
            {
                var opening=Field("opening");
                var shared=Field("adjustment");
                var calibration=SharedMerge.Resolve(wallet.WalletId,"adjustment",fields).Value;
                if(whole && calibration is {Target:decimal target,Through:string through})
                {
                    calibrationDay=through;
                    var baseCash=days.Where(d=>d.Value.Stream=="localDay" && string.CompareOrdinal(d.Value.Day,through)<=0)
                        .Select(d=>d.Value.Money!).Sum(m=>m.Credit+m.Gift+m.Adjustment-m.Spent);
                    recalculated=target-opening-baseCash-shared;
                }
                balance=opening+credit+gift+adjustment+shared+recalculated;
                spent+=Field("correction");
            }
            else
            {
                var latest=RemoteDays.Latest(states);
                balance=latest.Reading?.Balance;
                observed=latest.Reading?.ObservedAt;
                if(latest.Conflict){balanceConflict=true;conflicts++;}
                creditPending=latest.CreditPending;
                spendPending=latest.SpendPending;
            }
            var coveredCredit=whole?states.Max(x=>x.CoveredCredit):0;
            var coveredSpend=whole?states.Max(x=>x.CoveredSpend):0;
            if(coveredCredit>credit){conflicts++;incomeConflict=true;}
            if(coveredSpend>(actual??0)){conflicts++;spendConflict=true;}
            var pastCredit=Field("pastCredit");
            var pastSpent=Field("pastSpent");
            if(!incomeConflict)allCredit=pastCredit+credit-coveredCredit;
            if(!spendConflict)allSpent=pastSpent+(local?spent-pending:actual??0)-coveredSpend;
            if(totals.LiveCost.TryGetValue(wallet.Unit,out var cost))estimate=cost;
        }
        if(wallet?.Mode=="remote")
        {
            incomplete.UnionWith(totals.InterimDays);
            foreach(var day in totals.LiveDays)
                if(!covered.Contains(day))incomplete.Add(day);
        }
        var comparable=actual!=null && !estimateOnly && conflicts==0 && totals.LiveUnknown==0 && incomplete.Count==0 &&
            totals.LiveDays.SetEquals(covered);
        return new(totals.Tokens,totals.Requests,totals.Unknown,totals.Rate,totals.Tps,totals.Cost,balance,actual,
            estimate,comparable?actual-estimate:null,pending,spent-pending,credit,gift,paid,incomplete.Count,conflicts,
            whole?allCredit:null,whole?allSpent:null,observed,totals.Estimated,refund,incomeConflict,spendConflict,balanceConflict,estimateOnly,
            recalculated,calibrationDay,creditPending,spendPending);
    }
}
