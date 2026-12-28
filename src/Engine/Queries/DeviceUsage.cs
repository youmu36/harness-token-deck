using System.Globalization;
using System.Text.Json.Serialization;
using static Deck.Rules;

namespace Deck;

public sealed record DeviceUsageFilter(string? Device=null,string? First=null,string? Last=null,string? Source=null,
    string? Model=null,bool? History=null,string Group="day",int Page=0);

[JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)]
public sealed record DeviceUsageRow(string Day,string Device,string Model,long Requests,long Tokens,long Input,long Output,
    long Read,long Written,long CacheSamples,long WriteSamples,long Unknown,long Compact,long Breaks,long LargeMisses,
    long Classified,decimal? HitPercent,decimal? Tps,bool Estimated,Dictionary<string,decimal> Cost,bool Interim);
public sealed record DeviceUsageReport(DeviceUsageRow Total,DeviceUsageRow[] Rows,string[] Models,int Count);

public sealed partial class Ledger
{
    public DeviceUsageReport DeviceUsage(DeviceUsageFilter filter,CancellationToken cancel=default)
    {
        lock(gate)
        {
            var owner=SyncOwner();
            var start=filter.First??"0001-01-01";
            var end=filter.Last??"9999-12-31";
            Require(filter.Group is "day" or "device" or "model" && filter.Page is >=0 and <=100000 &&
                DateOnly.TryParseExact(start,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _) &&
                DateOnly.TryParseExact(end,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _) &&
                string.CompareOrdinal(start,end)<=0,"请核对设备用量的日期和分组");
            var grouped=new Dictionary<(string Day,string Device,string Model),UsageAccumulator>();
            var models=new SortedSet<string>(StringComparer.Ordinal);
            var total=new UsageAccumulator();
            void Include(string device,string day,bool official,UsageNumbers row)
            {
                if(filter.Source!=null && row.Source!=filter.Source || filter.History!=null && filter.History!=row.History)return;
                if(row.Model.Length>0)models.Add(row.Model);
                if(filter.Model!=null && filter.Model!=row.Model)return;
                var key=(filter.Group=="day"?day:"",filter.Group=="model"?"":device,filter.Group=="model"?row.Model:"");
                if(!grouped.TryGetValue(key,out var bucket))grouped[key]=bucket=new();
                total.Add(row);
                bucket.Add(row);
                if(!official){total.InterimDays.Add(day);bucket.InterimDays.Add(day);}
            }
            if(filter.Device==null || filter.Device==owner.Device)
                foreach(var row in StreamRows("""
                    SELECT day,official,source,model,history,data FROM published JOIN progress USING(day)
                    WHERE hour=-1 AND day BETWEEN $0 AND $1
                    """,cancel,start,end))
                    Include(owner.Device,(string)row[0]!, (long)row[1]! ==1,
                        UsageNumbers.From((string)row[2]!, (string)row[3]!, (long)row[4]! ==1,ReportRow(row[5])));

            var exclusions=Exclusions();
            var links=SyncLinks().Select(l=>l.WalletId).ToHashSet();
            foreach(var head in StreamRows("SELECT manifest FROM sync_heads WHERE space=$0 AND device<>$1 AND ($2 IS NULL OR device=$2)",
                cancel,owner.Space,owner.Device,filter.Device).Select(r=>Unpack<SyncManifest>(r[0])))
            {
                // A device-wide projection supersedes the same usage in its wallet projections.
                var permitted=head.Files.Select(f=>f.WalletId).ToHashSet();
                if(permitted.Contains("usage"))permitted.IntersectWith(["usage","unassigned"]);
                else permitted.RemoveWhere(w=>w!="unassigned" && !links.Contains(w));
                var omit=exclusions.Where(e=>e.Device==head.Device && e.Lineage==head.Lineage).ToArray();
                foreach(var r in StreamRows("""
                    SELECT d.wallet,d.data FROM sync_peer_day d LEFT JOIN sync_retired t USING(space,device,lineage)
                    WHERE d.space=$0 AND d.device=$1 AND d.lineage=$2 AND d.stream='usage'
                    AND d.day BETWEEN $3 AND $4 AND (t.through IS NULL OR d.day<=t.through)
                    """,cancel,owner.Space,head.Device,head.Lineage,start,end))
                {
                    if(!permitted.Contains((string)r[0]!))continue;
                    var day=Unpack<CloudDay>(r[1]);
                    if(day.Deleted)continue;
                    foreach(var row in day.Rows)
                    {
                        if(omit.Any(e=>e.Source==row.Source && string.CompareOrdinal(day.Day,e.First)>=0 &&
                            string.CompareOrdinal(day.Day,e.Last)<=0))continue;
                        Include(head.Device,day.Day,day.Official,row);
                    }
                }
            }
            static DeviceUsageRow Result((string Day,string Device,string Model) key,UsageAccumulator a)=>
                new(key.Day,key.Device,key.Model,a.Requests,a.Tokens,a.Input,a.Output,a.Read,a.Written,a.CacheSamples,
                    a.WriteSamples,a.Unknown,a.Compact,a.Breaks,a.LargeMisses,a.Classified,a.Rate,a.Tps,a.Estimated,a.Cost,a.InterimDays.Count>0);
            var page=grouped.OrderByDescending(p=>p.Key.Day,StringComparer.Ordinal).ThenByDescending(p=>p.Value.Tokens)
                .ThenBy(p=>p.Key.Device,StringComparer.Ordinal).ThenBy(p=>p.Key.Model,StringComparer.Ordinal)
                .Skip(filter.Page*31).Take(31).Select(p=>Result(p.Key,p.Value)).ToArray();
            return new(Result(("","",""),total),page,models.ToArray(),grouped.Count);
        }
    }
}
