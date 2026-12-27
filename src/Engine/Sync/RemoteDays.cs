namespace Deck;

internal readonly record struct RemoteSelection(DayMoney? Income,decimal? Expense,bool Partial,int Conflicts,
    bool IncomeConflict,bool SpendConflict,decimal? Refund);

internal static class RemoteDays
{
    internal static (CloudWallet? Reading,bool Conflict,bool CreditPending,bool SpendPending) Latest(IEnumerable<CloudWallet> states)
    {
        static decimal? Scale(CloudWallet w)=>w.Scale==null?null:
            decimal.Parse(w.Scale,System.Globalization.CultureInfo.InvariantCulture);
        var readings=states.Where(w=>w.Balance!=null).OrderByDescending(w=>w.ObservedAt).ToArray();
        if(readings.Length==0)return (null,false,true,true);
        var latest=readings[0];
        var scale=Scale(latest);
        bool credit=readings.All(w=>w.CreditPending),spend=readings.All(w=>w.SpendPending);
        if(readings.Any(w=>Scale(w)!=scale))return (null,true,credit,spend);
        foreach(var group in readings.GroupBy(w=>w.ObservedAt))
        {
            var first=group.First();
            if(group.All(w=>w.Balance==first.Balance))return (first,first.ObservedAt!=latest.ObservedAt,credit,spend);
        }
        return (null,true,credit,spend);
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
        var income=options.Where(x=>x.Credit!=0 || x.Gift!=0 || x.Paid.Count!=0 || x.IncomeComplete)
            .OrderByDescending(x=>x.IncomeComplete).ThenBy(x=>x.Unclassified>0).ThenByDescending(x=>x.Paid.Count).ToArray();
        var chosen=income.FirstOrDefault();
        var same=income.Where(x=>x.IncomeComplete==chosen!.IncomeComplete).ToArray();
        var incomeConflict=chosen!=null && same.Any(x=>x.Credit!=chosen.Credit || x.Gift!=chosen.Gift ||
            (x.IncomeComplete || x.Paid.Count>0 && chosen.Paid.Count>0) && !x.Paid.OrderBy(p=>p.Key).SequenceEqual(chosen.Paid.OrderBy(p=>p.Key)));
        var refunds=options.Select(x=>x.Refund).Where(x=>x>0).Distinct().ToArray();
        var issues=(spendConflict?1:0)+(incomeConflict?1:0)+(refunds.Length>1?1:0);
        var partial=best?.Complete!=true || chosen is {IncomeComplete:false} || options.Any(x=>x.Unclassified>0) && chosen?.IncomeComplete!=true;
        return new(incomeConflict?null:chosen,spendConflict?null:best?.Actual,partial,issues,incomeConflict,
            spendConflict,refunds.Length==1?refunds[0]:null);
    }
    static int Confidence(string basis)=>basis switch {"实扣"=>4,"部分实扣"=>3,"已结区间"=>2,"含余额推算"=>1,_=>0};
}
