using static Deck.FactPricing;
using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    object[] ModelNames(CancellationToken cancel)=>DirectoryModels(cancel).Select(m=>new {m.Name,m.Category}).ToArray();
    object[] PoolModels(CancellationToken cancel) =>
        StreamRows("SELECT name,category,quote,(SELECT count(*) FROM facts WHERE model=name AND amount IS NULL) FROM models ORDER BY rowid DESC",cancel)
            .Select(x => new { name = x[0], category = x[1], quote = x[2] == null ? null : Unpack<Quote>(x[2]), missing = (long)x[3]!+LegacyMissing((string)x[0]!) }).ToArray();
    long LegacyMissing(string name)=>oldSpellings.TryGetValue(name,out var prior)?
        (long)One("SELECT count(*) FROM facts WHERE model=$0 AND amount IS NULL",prior)!:0;
    Dictionary<string,string[]> RoutedGroups()=>All.Where(s=>s.AutoGroup).ToDictionary(s=>s.Name,s=>Routes(s.Name)
        .Select(r=>r.GroupId??r.Matched).OfType<string>().Distinct().ToArray());
    public object ModelChanges(CancellationToken cancel=default,bool namesOnly=false)
    {
        lock(gate)return new {models=namesOnly?ModelNames(cancel):PoolModels(cancel),routes=namesOnly?[]:RoutedGroups()};
    }

    public object GroupEditor(string? version,CancellationToken cancel)
    {
        lock(gate)
        {
            var edition=version==null?null:CurrentEdition(version);
            return new {models=PoolModels(cancel),quotes=edition==null?null:PoolQuotes(edition),
                categories=Rows("SELECT name FROM categories ORDER BY position").Select(r=>(string)r[0]!).ToArray()};
        }
    }
    public object Catalog(CancellationToken cancel=default,string? provider=null,string? group=null)
    {
        lock (gate)
        {
            var groups=Groups(provider).Where(g=>group==null || g.Id==group).ToArray();
            var links=Links().Where(l=>(provider==null || l.Provider==provider) && (group==null || l.GroupId==group)).ToArray();
            var versions=StreamRows("""
                SELECT v.data,(SELECT count(*) FROM json_each(v.data,'$.quotes'))
                FROM price_history h JOIN versions v ON v.id=h.version JOIN price_groups g ON g.id=h.group_id
                WHERE h.seq=(SELECT max(seq) FROM price_history WHERE group_id=h.group_id)
                AND ($0 IS NULL OR g.provider=$0) AND ($1 IS NULL OR g.id=$1)
                ORDER BY (SELECT min(seq) FROM price_history WHERE group_id=h.group_id)
                """,cancel,provider,group).Select(row=>{
                    var v=Unpack<Header>(row[0]);
                    return new {v.Id,v.Provider,v.GroupId,v.Group,v.Factor,modelCount=row[1]};
                }).ToArray();
            return new
            {
                groups=groups.Select(g=>new { g.Id,g.Provider,g.Name,g.State,mask=SecretRef(g.Id)?.Mask,review=One("SELECT 1 FROM config WHERE k=$0","review-link:"+g.Id)!=null }).ToArray(),
                routes=group==null?RoutedGroups():[],
                links,versions,candidates=links.Where(Eligible).Select(x=>x.GroupId).ToArray()
            };
        }
    }

    public decimal? Compare(string id, string model, Tokens tokens)
    {
        lock (gate)
        {
            var e = Find<Edition>("versions", id); return QuoteFor(e,model)?.Cost(tokens, e.Factor, singleRequest: false);
        }
    }
}
