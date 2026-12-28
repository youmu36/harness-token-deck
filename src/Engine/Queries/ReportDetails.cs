using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    // Detail reads carry the revision of the chart and never rebuild its totals.
    public DetailPage Details(Filter filter,CancellationToken cancel=default)
    {
        lock(gate)
        {
            var (from,until)=Range(filter);
            var start=from.ToString("yyyy-MM-dd");var end=until.AddDays(-1).ToString("yyyy-MM-dd");
            var devices=ReadDevices(filter,start,end,cancel);
            var revision=devices?.Info.Revision??Status(start,end).Revision;
            var page=Math.Clamp(filter.Page,0,100000);
            Dictionary<string,Totals> result=[];
            if(filter.Revision!=revision)return new(revision,0,false,result);
            if(filter.DetailDay is string day)
            {
                Require(string.CompareOrdinal(day,start)>=0 && string.CompareOrdinal(day,end)<=0,"请选择范围内的日期");
                foreach(var r in StreamRows("""
                    SELECT hour,data FROM published LEFT JOIN price_history USING(version) WHERE day=$0 AND hour>=0
                    AND ($1 IS NULL OR source=$1) AND ($2 IS NULL OR provider=$2) AND ($3 IS NULL OR model=$3)
                    AND ($4 IS NULL OR coalesce(group_id,'')=$4) AND ($5 IS NULL OR model IN (SELECT value FROM json_each($5))) ORDER BY hour
                    """,cancel,day,filter.Source,filter.Provider,filter.Model,filter.GroupId,SelectedModels(filter,cancel)))
                    Bucket(result,$"{day} {r[0]:00}:00").Merge(Unpack<Totals>(r[1]));
                return new(revision,0,false,result);
            }
            var scope=new HashSet<string>(StringComparer.Ordinal);
            var search=filter.Search?.Trim();
            var all=new Dictionary<string,Totals>();
            IEnumerable<ReportLine> LocalDetail()
            {
                foreach(var row in PublishedRows(filter,start,end,true,cancel))
                    yield return new("",(string)row[0]!, (string)row[1]!, (string)row[2]!,false,ReportRow(row[3]));
            }
            foreach(var line in devices?.Rows??LocalDetail())
            {
                var model=line.Model;
                scope.Add(model);
                if(filter.WithinProvider!=null && filter.WithinProvider!=line.Provider ||
                   filter.WithinGroup!=null && filter.WithinGroup!=line.Group ||
                   filter.WithinModel!=null && filter.WithinModel!=model ||
                   !string.IsNullOrEmpty(search) && !model.Contains(search,StringComparison.OrdinalIgnoreCase))continue;
                Bucket(all,model).Merge(line.Value);
            }
            decimal? Value(Totals t)=>filter.Sort switch
            {
                "USD" or "CNY"=>t.Cost.TryGetValue(filter.Sort,out var amount)?amount:null,
                "total"=>t.Total,"read"=>t.CacheSamples>0?t.Read:null,"fresh"=>t.Fresh,"rate"=>t.Rate,
                "output"=>t.Output,"tps"=>t.Tps,_=>0
            };
            var matching=all.Where(x=>filter.Column switch{
                "missing"=>x.Value.Unknown>0,"cache"=>x.Value.Rate!=null,
                "USD" or "CNY"=>x.Value.Cost.ContainsKey(filter.Column),_=>true}).ToArray();
            cancel.ThrowIfCancellationRequested();
            var ordered=matching.OrderBy(x=>Value(x.Value)==null)
                .ThenBy(x=>filter.Desc?-Value(x.Value):Value(x.Value))
                .ThenBy(x=>x.Key,filter.Sort=="name" && filter.Desc?Comparer<string>.Create((a,b)=>string.CompareOrdinal(b,a)):StringComparer.Ordinal);
            if(page*25>=matching.Length)page=0;
            foreach(var pair in ordered.Skip(page*25).Take(25))result.Add(pair.Key,pair.Value);
            return new(revision,page,matching.Length>(page+1)*25,result,matching.Length,scope.Count);
        }
    }

    // Resolve the current directory once. Empty selections must not broaden a historical query.
}
