namespace Deck;

internal readonly record struct RemoteSelection(DayMoney? Income,decimal? Expense,bool Partial,int Conflicts,
    bool IncomeConflict,bool SpendConflict,decimal? Refund);

internal static class RemoteDays
{
    internal static (CloudWallet? Reading,bool Conflict,bool CreditPending,bool SpendPending) Latest(IEnumerable<CloudWallet> states)
    {
        static decimal? Scale(CloudWallet w)=>w.Scale==null?null:
            decimal.Parse(w.Scale,System.Globalization.CultureInfo.InvariantCulture);
        // Balance is a sample, not a shared edit. A stale sample (even one from before
        // a change in quota units) cannot veto a newer reading. Break equal-time ties
        // identically on every device, never by the order of the local and peer lists.
        var wallets=states as IReadOnlyCollection<CloudWallet>??states.ToArray();
        bool Pending(bool credit)=>wallets.All(w=>(credit?w.CreditPending:w.SpendPending) &&
            !w.Values.Any(v=>v.Field==(credit?"pastCredit":"pastSpent") && (v.Amount>0 || v.Parents.Length>0)));
        var latest=wallets.Where(w=>w.Balance!=null).OrderByDescending(w=>w.ObservedAt)
            .ThenBy(w=>w.Alias,StringComparer.Ordinal).ThenBy(w=>w.Balance).FirstOrDefault();
        var conflict=latest!=null && wallets.Any(w=>w.Balance!=null && w.ObservedAt==latest.ObservedAt && Scale(w)!=Scale(latest));
        return (conflict?null:latest,conflict,Pending(true),Pending(false));
    }

    internal static RemoteSelection Select(IEnumerable<PublishedDay> group)
    {
        var options=group.OrderByDescending(x=>x.Value.Through).ThenBy(x=>x.Device,StringComparer.Ordinal)
            .ThenBy(x=>x.Lineage,StringComparer.Ordinal).Select(x=>x.Value.Money!).ToArray();
        var spend=options.Where(x=>x.Actual!=null).OrderByDescending(x=>x.Complete)
            .ThenByDescending(x=>Confidence(x.Basis)).ToArray();
        var best=spend.FirstOrDefault();
        var spendConflict=best?.Complete==true && spend.Any(x=>x.Complete && x.Actual!=best.Actual);
        // Verified payment, principal and gift must describe a single account-day. Missing is not zero.
        var income=options.Where(x=>x.Credit!=0 || x.Gift!=0 || x.Paid.Count!=0 || x.IncomeComplete ||
                x.Refund>0 && options.Any(m=>m.DefaultCredit>0 && m.Credit+m.Gift==x.Refund))
            .OrderByDescending(x=>x.IncomeComplete).ThenBy(x=>x.DefaultCredit).ThenBy(x=>x.Unclassified>0)
            .ThenByDescending(x=>x.Paid.Count).ToArray();
        var chosen=income.FirstOrDefault();
        // A corroborated order or manual split outranks a default allocation of the
        // same gross amount. Distinct gross amounts still need full-day evidence.
        var incomeConflict=chosen!=null && income.Any(x=>x.IncomeComplete==chosen.IncomeComplete && Disagrees(chosen,x));
        var refunds=options.Select(x=>x.Refund).Where(x=>x>0).Distinct().ToArray();
        var issues=(spendConflict?1:0)+(incomeConflict?1:0)+(refunds.Length>1?1:0);
        var partial=best?.Complete!=true || chosen is {IncomeComplete:false} || options.Any(x=>x.Unclassified>0) && chosen?.IncomeComplete!=true;
        return new(incomeConflict?null:chosen,spendConflict?null:best?.Actual,partial,issues,incomeConflict,
            spendConflict,refunds.Length==1?refunds[0]:null);
    }
    static bool Disagrees(DayMoney chosen,DayMoney other)
    {
        if(ReferenceEquals(chosen,other))return false;
        if(other.DefaultCredit>0 && other.Credit+other.Gift+other.Refund==chosen.Credit+chosen.Gift+chosen.Refund &&
            (chosen.DefaultCredit==0 || chosen.Credit==other.Credit && chosen.Gift==other.Gift))return false;
        if(other.Credit!=chosen.Credit || other.Gift!=chosen.Gift)return true;
        return (other.IncomeComplete || other.Paid.Count>0 && chosen.Paid.Count>0) &&
            !other.Paid.OrderBy(p=>p.Key).SequenceEqual(chosen.Paid.OrderBy(p=>p.Key));
    }
    static int Confidence(string basis)=>basis switch {"实扣"=>4,"部分实扣"=>3,"已结区间"=>2,"含余额推算"=>1,_=>0};
}
