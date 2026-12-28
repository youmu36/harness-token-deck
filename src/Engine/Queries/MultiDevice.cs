using static Deck.Rules;
using System.Globalization;

namespace Deck;

public sealed partial class Ledger
{
    public DeviceSummary DeviceView(string provider,string? device=null,string? first=null,string? last=null,CancellationToken cancel=default)=>
        ReadDevices(provider,device,first,last,cancel,null);

    DeviceSummary ReadDevices(string provider,string? device,string? first,string? last,CancellationToken cancel,RemoteProjection? projection)
    {
        lock(gate)
        {
            var owner=SyncOwner();
            var link=provider.Length==0 && owner.Settings.Unassigned?UnassignedLink():SyncLinks().SingleOrDefault(l=>l.Provider==provider)??throw new InvalidDataException("请先关联钱包");
            var wallet=link.WalletId;
            var start=first??"0001-01-01";var end=last??"9999-12-31";
            Require(DateOnly.TryParseExact(start,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _) &&
                DateOnly.TryParseExact(end,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _) &&
                string.CompareOrdinal(start,end)<=0,"请检查日期范围");
            var states=new List<CloudWallet>();
            var records=new List<PublishedDay>();
            var totals=new UsageAccumulator();
            void Include(string source,string lineage,CloudDay day)
            {
                if(day.Deleted)return;
                if(projection!=null && !projection.Include(source,lineage,day))return;
                if(day.Stream!="usage"){records.Add(new(source,lineage,day));return;}
                Require(day.Offset==link.Offset,"账务偏移不同，请分别核对日汇总");
                totals.Include(day);
            }
            if(device==null || device==owner.Device)
            {
                if(provider.Length!=0)
                {
                    var local=ExportWallet(link);
                    states.Add(local);
                    projection?.Observe(local,"本机");
                }
                var months=projection?.Replica==true?[]:Rows("""
                    SELECT DISTINCT substr(day,1,7) FROM published WHERE provider=$0 AND hour=-1 AND day BETWEEN $2 AND $3
                    UNION SELECT DISTINCT substr(day,1,7) FROM wallet_day WHERE period=$1 AND day BETWEEN $2 AND $3
                    """,provider,link.LocalPeriod,start,end);
                foreach(var row in months)
                    foreach(var d in ExportMonth(wallet,(string)row[0]!,cancel).Days)
                        if(string.CompareOrdinal(d.Day,start)>=0 && string.CompareOrdinal(d.Day,end)<=0)
                            Include(owner.Device,owner.Lineage,d);
            }
            foreach(var row in StreamRows("""
                SELECT p.device,p.lineage,p.data,json_extract(h.manifest,'$.alias') FROM sync_peer_state p JOIN sync_heads h USING(space,device,lineage)
                WHERE p.space=$0 AND p.wallet=$1 AND p.device<>$2 AND ($3 IS NULL OR p.device=$3)
                AND NOT EXISTS(SELECT 1 FROM sync_retired t WHERE t.space=p.space AND t.device=p.device AND t.lineage=p.lineage)
                """,cancel,owner.Space,wallet,owner.Device,device))
            {
                var remote=Unpack<CloudWallet>(row[2]);
                if(remote.PeriodId!=link.PeriodId)continue;
                states.Add(remote);
                projection?.Observe(remote,(string)row[3]!);
            }
            var excluded=Rows("SELECT device,lineage,source,first,last FROM sync_exclusion WHERE space=$0",owner.Space);
            foreach(var row in StreamRows("""
                SELECT p.device,p.lineage,p.data FROM sync_peer_day p
                WHERE p.space=$0 AND p.wallet=$1 AND p.device<>$2 AND ($3 IS NULL OR p.device=$3)
                AND p.day BETWEEN $4 AND $5 AND (p.period=$6 OR p.period='all')
                AND NOT EXISTS(SELECT 1 FROM sync_retired t WHERE t.space=p.space AND t.device=p.device AND t.lineage=p.lineage AND p.day>t.through)
                """,cancel,owner.Space,wallet,owner.Device,device,start,end,link.PeriodId))
            {
                var day=Unpack<CloudDay>(row[2]);
                if(day.Stream=="remoteDay" && excluded.Any(r=>Equals(r[0],row[0]) && Equals(r[1],row[1]) &&
                    string.CompareOrdinal(day.Day,(string)r[3]!)>=0 && string.CompareOrdinal(day.Day,(string)r[4]!)<=0))
                    projection?.Exclude((string)row[0]!, (string)row[1]!,day.Day);
                if(excluded.Count>0)day=day with {Rows=[..day.Rows.Where(u=>!excluded.Any(r=>
                    Equals(r[0],row[0]) && Equals(r[1],row[1]) && Equals(r[2],u.Source) &&
                    string.CompareOrdinal(day.Day,(string)r[3]!)>=0 && string.CompareOrdinal(day.Day,(string)r[4]!)<=0))]};
                Include((string)row[0]!, (string)row[1]!,day);
            }
            var summary=DayMerge.Aggregate(records,states,totals,device==null && first==null && last==null);
            return first!=null || last!=null?summary with {Balance=null,TotalCredit=null,TotalSpent=null}:summary;
        }
    }

    public void ExcludeUsage(string device,string lineage,string source,string first,string last,bool exclude)=>Write(()=>
    {
        var owner=SyncOwner();
        Require(device!=owner.Device && SyncStatus().Devices.Any(x=>x.Device==device && x.Lineage==lineage) &&
            SourcesContains(source) && DateOnly.TryParseExact(first,"yyyy-MM-dd",out _) &&
            DateOnly.TryParseExact(last,"yyyy-MM-dd",out _) && string.CompareOrdinal(first,last)<=0);
        remoteViews.Clear();
        Run(exclude?"INSERT OR IGNORE INTO sync_exclusion VALUES($0,$1,$2,$3,$4,$5)":
            "DELETE FROM sync_exclusion WHERE space=$0 AND device=$1 AND lineage=$2 AND source=$3 AND first=$4 AND last=$5",
            owner.Space,device,lineage,source,first,last);
    });
    static bool SourcesContains(string source)=>Rules.Sources.Contains(source);

    public void RetireDevice(string device,string lineage,string through)=>Write(()=>
    {
        var owner=SyncOwner();
        Require(device!=owner.Device && SyncStatus().Devices.Any(d=>d.Device==device && d.Lineage==lineage) &&
            DateOnly.TryParseExact(through,"yyyy-MM-dd",out _),"请选择已核对的旧设备与保留日期");
        remoteViews.Clear();
        Run("INSERT OR REPLACE INTO sync_retired VALUES($0,$1,$2,$3)",owner.Space,device,lineage,through);
        foreach(var link in SyncLinks())RefreshWalletCopy(link);
        // This is a local viewing preference. Other devices retain their own coverage choices.
    });
}
