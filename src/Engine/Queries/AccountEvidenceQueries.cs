using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    void ReadActuals(Dictionary<string,Charge> target,IEnumerable<string> providers,string from,string to,CancellationToken cancel)
    {
        foreach(var provider in providers)
        {
            cancel.ThrowIfCancellationRequested();
            if(string.IsNullOrEmpty(provider))continue; // Usage without a supplier has no account evidence.
            var actual=Expense(provider,from,to,null,0,cancel);
            if(actual.Source=="实扣")target[provider]=actual;
        }
    }
    static bool AccountScope(Filter f)=>f.Device==null && f.Analysis && f.Topic is null or "成本" && f.Source==null && f.Model==null &&
        f.GroupId==null && f.Categories is not {Length:>0} && f.WithinProvider==null && f.WithinModel==null && f.WithinGroup==null;
    public object AccountEvidence(Filter filter,CancellationToken cancel)
    {
        lock(gate)
        {
            var (first,until)=Range(filter);
            var from=first.ToString("yyyy-MM-dd");var to=until.AddDays(-1).ToString("yyyy-MM-dd");
            var status=Status(from,to);
            var revision=status.Revision;
            Dictionary<string,decimal> adjustments=[];
            Dictionary<string,Charge> actual=[];
            if(AccountScope(filter) && !status.Incomplete && filter.Revision==revision)
            {
                foreach(var r in StreamRows("SELECT provider,amount FROM published_adjustment WHERE day BETWEEN $0 AND $1 AND ($2 IS NULL OR provider=$2)",
                    cancel,from,to,filter.Provider))
                    if(r[0] is string id)adjustments[id]=adjustments.GetValueOrDefault(id)+Unpack<decimal>(r[1]);
                actual=ReadCharges(from,to,filter.Provider,cancel);
            }
            return new {revision,adjustments,actual};
        }
    }
    public Dictionary<string,Charge> ActualCharges(Filter filter,CancellationToken cancel=default)
    {
        lock(gate)
        {
            if(!AccountScope(filter))return [];
            var (first,until)=Range(filter);
            var from=first.ToString("yyyy-MM-dd");
            var to=until.AddDays(-1).ToString("yyyy-MM-dd");
            var status=Status(from,to);
            if(status.Incomplete || filter.Revision!=null && status.Revision!=filter.Revision)return [];
            return ReadCharges(from,to,filter.Provider,cancel);
        }
    }
    Dictionary<string,Charge> ReadCharges(string from,string to,string? provider,CancellationToken cancel)
    {
        if(One("SELECT 1 FROM dirty WHERE day BETWEEN $0 AND $1 UNION ALL SELECT 1 FROM staged WHERE day BETWEEN $0 AND $1 LIMIT 1",from,to)!=null)return [];
        var providers=StreamRows("""
            SELECT provider FROM published JOIN progress USING(day) WHERE (official=1 OR day=$3) AND hour=-1 AND day BETWEEN $0 AND $1 AND provider<>''
            AND ($2 IS NULL OR provider=$2) GROUP BY provider HAVING max(history)=0
            """,cancel,from,to,provider,DayAgo(0)).Select(r=>(string)r[0]!).ToArray();
        Dictionary<string,Charge> result=[];
        ReadActuals(result,providers,from,to,cancel);
        return result;
    }
}
