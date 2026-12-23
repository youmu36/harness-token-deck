using static Deck.Rules;
using Deck.Sources;
using Microsoft.Data.Sqlite;

namespace Deck;

public sealed partial class Ledger
{
    // Hour aggregates are maintained at ingestion. Preserve unposted wallet evidence,
    // immutable identities, price versions and the independent correction audit.
    internal void Compact() => Write(() =>
    {
        if(ReadDraft() is {} draft && (draft.Info.Scope.From<Now-86400000 ||
            string.CompareOrdinal(draft.OldestDay,DayAgo(7))<0))
            ClearDraft();
        if(One("""
            SELECT 1 FROM dirty WHERE day<$0 UNION ALL SELECT 1 FROM staged WHERE day<$0
            UNION ALL SELECT 1 FROM speed_dirty WHERE day<$0 UNION ALL SELECT 1 FROM staged_sessions
            UNION ALL SELECT 1 FROM progress WHERE day<$0 AND official=0 LIMIT 1
            """,DayAgo(7))!=null)return;
        Run("DELETE FROM published WHERE day<$0 AND hour>=0",DayAgo(30));
        foreach(var row in Rows("""
                SELECT id,branch,data FROM facts WHERE day<$0 AND (provider IS NULL OR branch IS NULL OR settled=1 OR amount IS NULL) AND id NOT IN (SELECT id FROM reprice_members) AND NOT EXISTS(SELECT 1 FROM route_proof r WHERE r.fact=facts.id AND r.version<>facts.version)
                ORDER BY day LIMIT 500
            """, DayAgo(7)))
        {
            if(row[1] is long branch)
            {
                var f=Unpack<Fact>(row[2]);
                Archive(branch,f.Day,f.U.Model,f.Provider??"",f.Version??"",CostSlice(f));
            }
            Run("DELETE FROM facts WHERE id=$0",row[0]);
        }
        Run("DELETE FROM route_proof WHERE fact IN (SELECT r.fact FROM route_proof r LEFT JOIN facts f ON f.id=r.fact WHERE f.id IS NULL LIMIT 500)");
        const string key = " WHERE day=$0 AND source=$1 AND model=$2 AND provider=$3 AND version=$4 AND history=$5";
        foreach (var row in Rows("SELECT day,source,model,provider,version,history,hour,data FROM buckets WHERE day<$0 AND hour>=0 LIMIT 200", DayAgo(30)))
        {
            var args = row[..6];
            var daily = One("SELECT data FROM buckets" + key + " AND hour=-1", args) is string data ? Unpack<Totals>(data) : new();
            var hour=Unpack<Totals>(row[7]);
            daily.Merge(hour);
            Run("INSERT OR REPLACE INTO buckets VALUES($0,-1,$1,$2,$3,$4,$5,$6)", [..args, Pack(daily)]);
            Run("DELETE FROM buckets" + key + " AND hour=$6", [..args, row[6]]);
        }
    });
}
