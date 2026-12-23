using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    public Report Stats(Filter filter,CancellationToken cancel=default)
    {
        lock(gate)
        {
            var (from,until)=Range(filter);
            var start=from.ToString("yyyy-MM-dd");var end=until.AddDays(-1).ToString("yyyy-MM-dd");
            var info=Status(start,end);
            var result = new Report(new(), [], [], [], [],start,end)
            {
                Revision=info.Revision,Through=info.Through,Pending=info.Pending,Incomplete=info.Incomplete,
                Page=filter.Revision!=null && filter.Revision!=info.Revision?0:Math.Clamp(filter.Page,0,100000)
            };
            for (var date = from; date < until; date = filter.Mode == "year" ? date.AddMonths(1) : date.AddDays(1))
                result.Periods.Add(date.ToString(filter.Mode == "year" ? "yyyy-MM" : "yyyy-MM-dd"), new());
            var historical=new HashSet<string>();
            var units=filter.Analysis && filter.Topic!="缓存"?Rows("SELECT id,data FROM providers")
                .ToDictionary(r=>(string)r[0]!,r=>Unpack<Provider>(r[1]).Currency):[];
            // The compact view ranks amounts only, without constructing per-model timing and coverage objects.
            Dictionary<string,decimal> ranked=[];
            string? lastModel=null;int ordinal=-1;
            Totals? modelTotal=null;
            void Rank()
            {
                if(lastModel==null || !filter.Analysis || filter.Topic=="缓存")return;
                foreach(var (unit,cost) in ranked)
                {
                    if(!result.Ranking.TryGetValue(unit,out var list))result.Ranking[unit]=list=[];
                    var index=list.FindIndex(x=>x.Amount<cost);
                    if(index<0)index=list.Count;
                    if(index>=25)continue;
                    list.Insert(index,new(lastModel,cost));
                    if(list.Count>25)list.RemoveAt(25);
                }
            }
            foreach (var r in PublishedRows(filter,result.From,result.To,false,cancel))
            {
                var group=(string)r[3]!;
                var t = filter.Overview?ReportRow(r[4]):Unpack<Totals>(r[4]); var day = (string)r[0]!;
                result.Total.Merge(t);
                var model=(string)r[2]!;
                if(model!=lastModel)
                {
                    Rank();ranked.Clear();lastModel=model;ordinal++;result.ModelCount++;
                    if(!filter.Overview)modelTotal=new();
                }
                if(filter.Analysis && filter.Topic!="缓存")
                    foreach(var (unit,cost) in t.Cost)ranked[unit]=ranked.GetValueOrDefault(unit)+cost;
                modelTotal?.Merge(t);
                if(ordinal>=result.Page*25+25)result.More=true;
                else if(!filter.Overview && ordinal>=result.Page*25)result.Models[model]=modelTotal!;
                if(!filter.Overview || filter.Analysis)Bucket(result.Groups,group).Merge(t);
                if (filter.Analysis)
                {
                    var provider=(string)r[5]!;
                    Bucket(result.Providers,provider).Merge(t);
                    if (!filter.Overview && (long)r[6]! != 0) historical.Add(provider);
                    if(!result.Trends.TryGetValue(group,out var series)) result.Trends[group]=series=[];
                    if(!series.TryGetValue(day,out var point))series[day]=point=filter.Topic=="缓存"?new CachePoint():new CostPoint();
                    point.Add(t);
                    if(t.Unknown>0 && filter.Topic!="缓存")
                    {
                        if(!result.MissingByDay.TryGetValue(day,out var missing))result.MissingByDay[day]=missing=[];
                        missing.Add(units.GetValueOrDefault(provider,""));
                    }
                }
                Bucket(result.Periods, filter.Mode == "year" ? day[..7] : day).Merge(t);

            }
            Rank();
            if(filter.Hours && filter.DetailDay!=null)
                foreach(var (key,value) in Details(filter with {Revision=info.Revision},cancel).Rows)result.Hours[key]=value;
            if(!filter.Overview && AccountScope(filter) && !info.Incomplete)
            {
                if(One("SELECT 1 FROM dirty WHERE day BETWEEN $0 AND $1 UNION ALL SELECT 1 FROM staged WHERE day BETWEEN $0 AND $1 LIMIT 1",start,end)==null)ReadActuals(result.Actual,result.Providers.Keys.Except(historical),result.From,result.To,cancel);
                foreach(var r in StreamRows("SELECT provider,amount FROM published_adjustment WHERE day BETWEEN $0 AND $1",cancel,start,end))
                    if(r[0] is string provider && result.Providers.ContainsKey(provider))
                        result.Adjustments[provider]=result.Adjustments.GetValueOrDefault(provider)+Unpack<decimal>(r[1]);
            }
            return result;
        }
    }
}
