using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    // One projection per linked period. It never writes a downloaded reading to the site binding.
    sealed class RemoteProjection(WalletPeriod period,SyncLink link)
    {
        public readonly bool Replica=period.Replica;
        public readonly long Revision=period.Revision;
        public long ReadingRevision=period.ReadingRevision;
        public bool RefreshReading(WalletPeriod current)
        {
            if(ReadingRevision==current.ReadingRevision)return true;
            // A quiet poll can supersede a peer's sample without changing any day.
            if(Replica || Total.BalanceConflict || current.Data.CounterInterrupted!=period.Data.CounterInterrupted ||
                current.Data.Last is not {} last || Total.ObservedAt==null || last.At<=Total.ObservedAt)return false;
            ReadingRevision=current.ReadingRevision;
            Total=Total with {Balance=last.Balance,ObservedAt=last.At};
            Origin="本机";
            return true;
        }
        public readonly string CutoffDay=Day(link.Cutoff!.Value,link.Offset);
        readonly Dictionary<string,List<PublishedDay>> Days=[];
        readonly HashSet<(string Device,string Lineage,string Day)> omitted=[];
        public void Exclude(string device,string lineage,string day)=>omitted.Add((device,lineage,day));
        readonly Dictionary<string,UsageAccumulator> Usage=[];
        public readonly Dictionary<string,DeviceSummary> Summaries=[];
        readonly List<(CloudWallet Wallet,string Alias)> readings=[];
        public DeviceSummary Total=null!;
        public string? Origin;
        public void Observe(CloudWallet wallet,string alias)=>readings.Add((wallet,alias));
        public bool Include(string device,string lineage,CloudDay day)
        {
            if(string.CompareOrdinal(day.Day,CutoffDay)<0)return false;
            if(day.Stream=="usage")
            {
                // The ordinary usage stream is provider-wide. Never count a partial opening day
                // from that stream as comparable evidence for this particular wallet period.
                if(day.Day==CutoffDay)return false;
                if(!Usage.TryGetValue(day.Day,out var totals))Usage[day.Day]=totals=new();
                totals.Include(day);
                return true;
            }
            if(!Days.TryGetValue(day.Day,out var list))Days[day.Day]=list=[];
            list.Add(new(device,lineage,day));
            return true;
        }
        public void Finish(DeviceSummary result)
        {
            // A disputed account day withholds the corresponding total, not the agreed
            // opening. Preserve it for the history row independently of daily evidence.
            if(result.CreditConflict || result.SpendConflict)
            {
                var values=readings.SelectMany(r=>r.Wallet.Values).ToArray();
                decimal History(string field)=>SharedMerge.Resolve(link.WalletId,field,values).Value?.Amount??0;
                result=result with {TotalCredit=result.TotalCredit??History("pastCredit")+result.Credit,
                    TotalSpent=result.TotalSpent??History("pastSpent")+(result.Actual??0)};
            }
            Origin=readings.FirstOrDefault(x=>x.Wallet.ObservedAt==result.ObservedAt &&
                x.Wallet.Balance==result.Balance).Alias;
            decimal? estimate=null;
            long missing=0;
            foreach(var day in Days.Keys.Union(Usage.Keys))
            {
                var rows=Days.GetValueOrDefault(day)??[];
                var use=Usage.GetValueOrDefault(day)??new();
                var view=DayMerge.Aggregate(rows,[],use,false);
                decimal? value=use.LiveCost.TryGetValue(link.Unit,out var cost)?cost:null;
                var unknown=use.LiveUnknown;
                if(day==CutoffDay || rows.Count>0 && !rows.Any(x=>omitted.Contains((x.Device,x.Lineage,day))))
                {
                    // The wallet carries current-period estimates even before the next statistics
                    // publication. An exclusion on a full day instead uses filtered source rows.
                    var money=rows.Where(x=>!omitted.Contains((x.Device,x.Lineage,day))).Select(x=>x.Value.Money!).ToArray();
                    value=money.Any(x=>x.Estimate!=0) || day!=CutoffDay && value==0?money.Sum(x=>x.Estimate):null;
                    unknown=money.Sum(x=>x.Missing);
                }
                if(value!=null)estimate=(estimate??0)+value;
                missing+=unknown;
                Summaries[day]=view with {Estimate=value,Unknown=unknown};
            }
            Total=result with {Estimate=estimate,Unknown=missing,
                Difference=Days.ContainsKey(CutoffDay) || estimate!=result.Estimate || missing!=0 || period.Data.CounterInterrupted?null:result.Difference};
            Days.Clear();Usage.Clear();omitted.Clear();readings.Clear();
            Days.TrimExcess();Usage.TrimExcess();omitted.TrimExcess();readings.TrimExcess();
        }
    }
    readonly Dictionary<string,RemoteProjection> remoteViews=[];
    internal long RemoteProjectionReads {get;private set;}
    SyncLink? ActiveLink(WalletPeriod p)=>p.End==null && syncSpace!=null &&
        One("SELECT data FROM sync_link WHERE space=$0 AND localPeriod=$1",syncSpace,p.Id) is string json
        ?Unpack<SyncLink>(json):null;
    RemoteProjection? SharedRemote(WalletPeriod p,CancellationToken cancel=default)
    {
        if(!p.Remote || p.End!=null || syncSpace==null)return null;
        cancel.ThrowIfCancellationRequested();
        if(remoteViews.TryGetValue(p.Id,out var hit) && hit.Revision==p.Revision &&
            hit.RefreshReading(p))return hit;
        if(ActiveLink(p) is not {Modern:false} link)return null;
        var view=new RemoteProjection(p,link);
        view.Finish(ReadDevices(p.Provider,null,null,null,cancel,view));
        RemoteProjectionReads++;
        if(remoteViews.Count>=24)remoteViews.Remove(remoteViews.Keys.First());
        return remoteViews[p.Id]=view;
    }

    static Wallet SharedWallet(DeviceSummary view,decimal balance)
    {
        var credit=view.TotalCredit??view.Credit;
        var spent=view.TotalSpent??view.Actual??0;
        return new(0,credit-view.Credit,spent-(view.Actual??0),view.Credit,view.Gift,view.Actual??0,
            Missing:view.Unknown,ObservedBalance:balance);
    }
}
