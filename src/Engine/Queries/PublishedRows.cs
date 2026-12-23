using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    IEnumerable<object?[]> PublishedRows(Filter filter,string start,string end,bool details,CancellationToken cancel)
    {
        const string daily = """
                FROM published JOIN progress USING(day) LEFT JOIN price_history USING(version)
                WHERE day BETWEEN $0 AND $1 AND hour=-1 AND ($2 IS NULL OR source=$2)
                AND ($3 IS NULL OR provider=$3) AND ($4 IS NULL OR model=$4) AND ($5 IS NULL OR coalesce(group_id,'')=$5)
                AND ($6=0 OR official=1 OR day=$7)
                AND ($8 IS NULL OR model IN (SELECT value FROM json_each($8)))
                """;
        var sql=details ? "SELECT model,provider,coalesce(group_id,''),data " + daily
            : "SELECT day,hour,model,coalesce(group_id,''),data,provider,history " + daily + " ORDER BY model,day";
        return StreamRows(sql,cancel,start,end,filter.Source,filter.Provider,filter.Model,filter.GroupId,
            filter.Analysis,DayAgo(0),SelectedModels(filter,cancel));
    }
}
