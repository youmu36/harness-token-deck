using System.Collections.Immutable;
using static Deck.Rules;

namespace Deck;

// No local identifiers or timing slots are part of the wire format. Currency is a
// grouping key even when supplier names are private, so priced coverage stays exact.
public sealed record DayBreakdown(string Provider,string Group,string Unit,long? PricedTokens,decimal[] Components,
    decimal? HitPercent,decimal? Tps,decimal? TokensPerUnit)
{
    internal static bool Name(string s)=>s.Length<=256 && !s.Any(char.IsControl);
    internal void Validate(UsageNumbers row,string? unit)
    {
        var time=row.TimedMilliseconds+row.EstimatedMilliseconds+row.OccupiedMinutes*60000;
        var output=row.TimedOutput+row.EstimatedOutput+row.UntimedOutput;
        var amount=row.Cost.GetValueOrDefault(Unit);
        Require(Name(Provider) && Name(Group) && (Group.Length==0 || Provider.Length>0) &&
            (Unit is "" or "CNY" or "USD") && (unit==null || unit==Unit) && row.Cost.Keys.All(k=>k==Unit) &&
            Components.Length==4 && Components.All(c=>c>=0) && PricedTokens is not <0 &&
            !(PricedTokens>row.Input+row.Output) &&
            HitPercent==(row.Covered==0?null:100m*row.Read/row.Covered) &&
            Tps==(time==0?null:1000m*output/time) &&
            TokensPerUnit==(amount>0?PricedTokens/amount:null),"日用量报表指标不一致");
    }
}

public sealed record DayVelocity(string Source,string Model,string? Provider,string? Group,decimal? Tps,
    long Samples,long Missing,string Basis,bool IncludesUnassigned=false);

public sealed partial class Ledger
{
    internal static string ReportProvider(string name,string unit)=>name.Length==0?"" : $"{name} · {unit}";
    internal static string ReportGroup(string provider,string name)=>provider.Length==0?"":provider+" / "+(name.Length==0?"未归属组":name);

    ImmutableArray<UsageNumbers> ReportDay(string day,string wallet,SyncSettings settings,CancellationToken cancel)
    {
        bool assigned=wallet=="usage";
        var grouped=new Dictionary<(string Source,string Model,bool History,string Provider,string Group,string Unit),Totals>();
        foreach(var row in StreamRows("""
            SELECT u.source,u.model,u.history,u.data,json_extract(p.data,'$.currency'),
                json_extract(p.data,'$.name'),json_extract(g.data,'$.name')
            FROM published u LEFT JOIN providers p ON p.id=u.provider
            LEFT JOIN price_history h ON h.version=u.version LEFT JOIN price_groups g ON g.id=h.group_id
            WHERE u.day=$0 AND u.hour=-1 AND (u.provider<>'')=$1
            """,cancel,day,assigned))
        {
            var t=Unpack<Totals>(row[3]);
            var unit=t.Cost.Keys.FirstOrDefault()??row[4] as string??"";
            var supplier=settings.ReportGroups && assigned?row[5] as string??"":"";
            var group=string.IsNullOrEmpty(supplier)?"":row[6] as string??"";
            var key=((string)row[0]!,settings.Models?(string)row[1]!:"",(long)row[2]! ==1,supplier,group,unit);
            if(!grouped.TryGetValue(key,out var total))grouped[key]=total=new();
            total.Merge(t);
        }
        var result=ImmutableArray.CreateBuilder<UsageNumbers>();
        foreach(var (key,t) in grouped)
        {
            var amount=t.Cost.GetValueOrDefault(key.Unit);
            var tokens=t.Priced?.Count==t.Count-t.Unknown?t.Priced.Total:(long?)null;
            var report=new DayBreakdown(key.Provider,key.Group,key.Unit,tokens,t.Components,t.Rate,t.Tps,amount>0?tokens/amount:null);
            result.Add(UsageNumbers.From(key.Source,key.Model,key.History,t) with {Report=report});
        }
        return result.ToImmutable();
    }

    // Match the local comparison: group by session before averaging within the day.
    // Keep the model level distinct from supplier and group drill-downs. A session can
    // use several price groups, so combining their mean speeds would count it twice.
    DayVelocity[] ReportSpeeds(string day,bool assigned,SyncSettings settings,CancellationToken cancel)
    {
        var rows=new List<DayVelocity>();
        var levels=assigned && settings.ReportGroups?3:1;
        var both=assigned && settings.Unassigned && One("SELECT 1 FROM speed_daily WHERE day=$0 AND provider='' LIMIT 1",day)!=null;
        for(int level=0;level<levels;level++)
        {
            // A single session can move from an unassigned to an assigned request.
            // Only the model overview spans both authorized streams, and only while
            // both permissions are active. Details keep each group separate.
            var includeUnassigned=level==0 && both;
            foreach(var r in StreamRows("""
                WITH session_speeds AS (
                    SELECT source,CASE WHEN $2 THEN model ELSE '' END AS m,session,
                        CASE WHEN $3>0 THEN provider ELSE '' END AS p,
                        CASE WHEN $3>1 THEN group_id ELSE '' END AS g,
                        sum(output) AS tokens,sum(ms) AS elapsed,sum(estimated) AS estimates,sum(rough) AS minutes,sum(missing) AS gaps
                    FROM speed_daily WHERE day=$0 AND ($4 OR (provider<>'')=$1)
                    GROUP BY source,m,session,p,g)
                SELECT s.source,s.m,json_extract(p.data,'$.name'),json_extract(p.data,'$.currency'),json_extract(g.data,'$.name'),
                    avg(1000.0*tokens/nullif(elapsed,0)),sum(elapsed>0),sum(estimates),sum(minutes),sum(gaps)
                FROM session_speeds s LEFT JOIN providers p ON p.id=s.p LEFT JOIN price_groups g ON g.id=s.g
                GROUP BY s.source,s.m,s.p,s.g
                """,cancel,day,assigned,settings.Models,level,includeUnassigned))
            {
                var provider=level>0?ReportProvider(r[2] as string??"",r[3] as string??""):null;
                var group=level>1?ReportGroup(provider!,r[4] as string??""):null;
                rows.Add(new((string)r[0]!, (string)r[1]!,provider,group,r[5]==null?null:Convert.ToDecimal(r[5]),
                    (long)r[6]!, (long)r[9]!, (long)r[8]!>0?"分钟粗估":(long)r[7]!>0?"请求估算":"生成计时",includeUnassigned));
            }
        }
        return rows.ToArray();
    }
}
