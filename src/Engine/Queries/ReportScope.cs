using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    (DateOnly From,DateOnly Until) Range(Filter filter)
    {
            var today = DateOnly.FromDateTime(Local(Now, Settings.Offset).Date);
            var from = today; var until = today.AddDays(filter.IncludeToday ? 1 : 0);
            if (filter.Mode is "month" or "year")
            {
                var month = filter.Month == null ? today : DateOnly.ParseExact(filter.Month + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                from = new(month.Year, filter.Mode == "month" ? month.Month : 1, 1);
                var end = filter.Mode == "month" ? from.AddMonths(1) : from.AddYears(1);
                if(end<until)until=end;
            }
            else from = until.AddDays(filter.Mode == "30" ? -30 : -7);
            return (from,until);
    }
    (long Revision,long Through,bool Pending,bool Incomplete) Status(string from,string to)
    {
        var r=Rows("SELECT max(revision),max(through),min(official) FROM progress WHERE day BETWEEN $0 AND $1",from,to)[0];
        var pending=One("""
            SELECT 1 FROM dirty WHERE day BETWEEN $0 AND $1 UNION ALL SELECT 1 FROM staged WHERE day BETWEEN $0 AND $1
            UNION ALL SELECT 1 FROM speed_dirty WHERE day BETWEEN $0 AND $1 LIMIT 1
            """,from,to)!=null;
        return ((long?)r[0]??0,(long?)r[1]??0,pending,
            One("SELECT 1 FROM progress WHERE day BETWEEN $0 AND $1 AND day<$2 AND official=0 LIMIT 1",from,to,DayAgo(0))!=null);
    }

    IEnumerable<(string Name,string Category)> DirectoryModels(CancellationToken cancel)
    {
        foreach(var row in StreamRows("SELECT name,category FROM models ORDER BY rowid DESC",cancel))
        {
            var name=(string)row[0]!;
            var category=row[1] as string??"待分组";
            yield return (name,category);
            if(oldSpellings.TryGetValue(name,out var old))yield return (old,category);
        }
    }
    string? SelectedModels(Filter f,CancellationToken cancel)
    {
        if(f.Categories is not {Length:>0})return null;
        var selected=f.Categories.ToHashSet(StringComparer.Ordinal);
        return Pack(DirectoryModels(cancel).Where(m=>selected.Contains(m.Category)).Select(m=>m.Name).ToArray());
    }
    public string[] Candidates(Filter filter,bool standard,CancellationToken cancel)
    {
        lock(gate)
        {
            if(filter.Device!=null)
            {
                Require(!standard,"标准化比较使用本机当前报价");
                return ReportOptions(filter,cancel).Models.ToArray();
            }
            if(standard)
            {
                var names=new HashSet<string>();
                foreach(var v in CurrentOffers(filter,cancel))
                    names.UnionWith(PoolQuotes(v).Keys);
                return names.ToArray();
            }
            var (from,until)=Range(filter);
            var sql=filter.Topic=="TPS"?"""
                SELECT DISTINCT model FROM speed_daily JOIN progress USING(day)
                WHERE (official=1 OR day=$4) AND day BETWEEN $0 AND $1
                """:"""
                SELECT DISTINCT model FROM published JOIN progress USING(day) LEFT JOIN price_history USING(version)
                WHERE hour=-1 AND (official=1 OR day=$4) AND day BETWEEN $0 AND $1
                """;
            const string conditions=" AND ($2 IS NULL OR source=$2) AND ($3 IS NULL OR provider=$3) AND ($5 IS NULL OR coalesce(group_id,'')=$5)";
            sql+=conditions;
            if(filter.Topic=="TPS" && One("SELECT v FROM config WHERE k='legacy-through'") is string prior)
            {
                sql+=" UNION SELECT DISTINCT model FROM published JOIN progress USING(day) LEFT JOIN price_history USING(version) "+
                    "WHERE hour=-1 AND official=1 AND day BETWEEN $0 AND $1 AND day<=$6"+conditions;
                return StreamRows(sql,cancel,from.ToString("yyyy-MM-dd"),until.AddDays(-1).ToString("yyyy-MM-dd"),
                    filter.Source,filter.Provider,DayAgo(0),filter.GroupId,Unpack<string>(prior)).Select(r=>(string)r[0]!).ToArray();
            }
            return StreamRows(sql,
                cancel,from.ToString("yyyy-MM-dd"),until.AddDays(-1).ToString("yyyy-MM-dd"),filter.Source,filter.Provider,DayAgo(0),filter.GroupId)
                .Select(r=>(string)r[0]!).ToArray();
        }
    }
}
