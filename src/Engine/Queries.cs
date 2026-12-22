using static Deck.Rules;
namespace Deck;

public record Filter(string? Source = null, string? Provider = null, string? GroupId = null, string? Model = null, string Mode = "7", bool Analysis = false, string? Month = null, bool Hours = false,
    bool IncludeToday=false,int Page=0,string? DetailDay=null,long? Revision=null,string? Topic=null,
    string[]? Categories=null,string? Search=null,string? Sort=null,bool Desc=false,string? Column=null,
    string? WithinProvider=null,string? WithinGroup=null,string? WithinModel=null,bool Overview=false);
public record BranchInfo(long Id, string Session, long Number, long First, long Last, string Day, string Model, string State, bool Eligible, long Serial, long Started);
public record Report(Totals Total, Dictionary<string, Totals> Models, Dictionary<string, Totals> Hours,
    Dictionary<string, Totals> Periods, Dictionary<string, Totals> Groups, string From, string To)
{
    public long Revision {get;init;}
    public long Through {get;init;}
    public bool Pending {get;init;}
    public bool Incomplete {get;init;}
    public int Page {get;init;}
    public bool More {get;set;}
    public Dictionary<string,List<RankedCost>> Ranking {get;}=[];
    public Dictionary<string,decimal> Adjustments {get;}=[];
    public Dictionary<string,Totals> Providers { get; }=[];
    public Dictionary<string,Charge> Actual { get; }=[];
    public Dictionary<string,Dictionary<string,TrendPoint>> Trends {get;}=[];
    public Dictionary<string,HashSet<string>> MissingByDay {get;}=[];
    public int ModelCount {get;set;}
}

[System.Text.Json.Serialization.JsonDerivedType(typeof(CostPoint))]
[System.Text.Json.Serialization.JsonDerivedType(typeof(CachePoint))]
public abstract class TrendPoint
{
    [System.Text.Json.Serialization.JsonIgnore]
    public virtual IReadOnlyDictionary<string,decimal> Cost=>System.Collections.Immutable.ImmutableDictionary<string,decimal>.Empty;
    public abstract void Add(Totals row);
}
public sealed class CostPoint:TrendPoint
{
    readonly Dictionary<string,decimal> amounts=[];
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.Never)]
    public override IReadOnlyDictionary<string,decimal> Cost=>amounts;
    public long Unknown {get;private set;}
    public override void Add(Totals row)
    {
        Unknown+=row.Unknown;
        foreach(var (unit,amount) in row.Cost)amounts[unit]=amounts.GetValueOrDefault(unit)+amount;
    }
}
public sealed class CachePoint:TrendPoint
{
    public long Read {get;private set;}
    public long Covered {get;private set;}
    public long Samples {get;private set;}
    public override void Add(Totals row){Read+=row.Read;Covered+=row.Covered;Samples+=row.CacheSamples;}
}

public record RankedCost(string Model,decimal Amount);
public record DetailPage(long Revision,int Page,bool More,Dictionary<string,Totals> Rows,int Matched=0,int Total=0)
{
    // Object property enumeration in JavaScript reorders integer-like model names.
    public IEnumerable<string> Keys=>Rows.Keys;
}
public record Account(Provider Provider, Wallet Wallet, Totals Day, Totals Month, Dictionary<string,decimal> Paid, BalanceInfo Available,decimal Credit,decimal TotalCredit,Charge Today,Charge ThisMonth,
    decimal PendingSpend,decimal PendingReceipt,decimal? PendingRemote)
{
    public decimal PostedSpend=>Wallet.NetSpent-PendingSpend;
    public decimal PostedTotal=>Wallet.TotalSpent-PendingSpend;
}
public record Summary(string Currency, decimal? Balance, decimal? Day, decimal? Month, decimal? Paid, long DayMissing, long MonthMissing,string DaySource,string MonthSource);
public record WalletReport(Account[] Accounts, Summary[] Overview);
public sealed partial class Ledger
{
    public object ReadState(ScanState scan,bool canUninstall,bool customHome)
    {
        lock(gate)return new {sources=All,settings=Settings,scan,home=DatabaseFolder,canUninstall,customHome,
            now=Now,SettlementRevision,CatalogRevision,HasPending};
    }
    public BranchInfo[] Branches(string source)
    {
        lock (gate)
        {
            var from = DayAgo(6); var today = DayAgo(0);
            return Rows("""
                SELECT b.id,b.session,b.number,b.first,b.last,b.day,b.model,
                       s.serial,s.started
                FROM branches b JOIN session_numbers s USING(session) WHERE b.source=$0 ORDER BY b.last DESC,b.id DESC LIMIT 500
                """, source)
                .Select(r => new BranchInfo((long)r[0]!, (string)r[1]!, (long)r[2]!, (long)r[3]!, (long)r[4]!, (string)r[5]!, (string)r[6]!, Activity(Now - (long)r[4]!),
                    string.CompareOrdinal((string)r[5]!, from) >= 0 && string.CompareOrdinal((string)r[5]!, today) <= 0, (long)r[7]!, (long)r[8]!)).ToArray();
        }
    }
    // Keep the persisted contract intact. These read-only projections skip nested price subsets
    // and per-minute slots while deserializing, before building report totals.
    static readonly System.Text.Json.JsonSerializerOptions ReportJson=ReportOptions();
    static System.Text.Json.JsonSerializerOptions ReportOptions()
    {
        var resolver=new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info=>{
            if(info.Type==typeof(Totals) || info.Type==typeof(Speed))
                foreach(var property in info.Properties.Where(p=>p.Name is "priced" or "slots").ToArray())
                    info.Properties.Remove(property);
        });
        return new(System.Text.Json.JsonSerializerDefaults.Web){TypeInfoResolver=resolver};
    }
    static Totals ReportRow(object? value)=>System.Text.Json.JsonSerializer.Deserialize<Totals>((string)value!,ReportJson)!;
    static Totals Bucket(Dictionary<string, Totals> map, string key) => map.TryGetValue(key, out var b) ? b : map[key] = new();
    static Totals Single(Fact f)
    {
        var t = new Totals { Components = f.Parts ?? new decimal[4] }; t.Add(f.U.Tokens, f.U.Duration, f.Currency, f.Amount, f.U.Compact); return t;
    }
    readonly record struct WindowEntry(WindowUsage U,int Offset,string Day,string? Currency,decimal? Amount);
    readonly record struct WindowUsage(string Model,long At,Tokens Tokens,bool Compact,long? Duration,long? Started,long? EstimateMs,long? OutputEnd);
    public Report Usage(string source, bool rolling, string? session, bool hours,CancellationToken cancel=default,bool withSpeed=true)
    {
        lock (gate)
        {
            var now=Now; var today=DayAgo(0);var end=now/60000*60000;
            var report=new Report(new(), [], [], [], [], today,today);
            // Today is already aggregated by billing hour. A rolling window needs precise endpoints.
            if(!rolling && One("SELECT 1 FROM facts WHERE source=$0 AND at>$1 LIMIT 1",source,now)==null)
            {
                var current=Local(now,Settings.Offset).Hour;
                bool legacy=false;
                foreach(var r in StreamRows("SELECT model,hour,data FROM buckets WHERE source=$0 AND day=$1",cancel,source,today))
                {
                    var t=ReportRow(r[2]);
                    if((long)r[1]! ==current && (t.Speed==null || t.Speed.Minutes>0))legacy=true;
                    if(!withSpeed || (long)r[1]! ==current)
                    {
                        if(!withSpeed)t.Speed=null;
                        t.Duration=t.Timed=t.Samples=0;
                    }
                    report.Total.Merge(t); Bucket(report.Models,(string)r[0]!).Merge(t);
                    if(hours)Bucket(report.Hours,$"{today[5..]} {r[1]:00}:00").Merge(t);
                }
                if(withSpeed)
                {
                    // Subtract only the open minute. Old buckets without Speed need the original hourly replay.
                    if(legacy)return Window(source,now,today,end,false,hours,true,cancel);
                    foreach(var r in StreamRows("SELECT model,at,data FROM facts WHERE source=$0 AND at>=$1 AND at<=$2 AND day=$3",
                        cancel,source,end,now,today))
                    {
                        var item=Unpack<WindowEntry>(r[2]);
                        var u=item.U;
                        var hour=Local(u.At,item.Offset).Hour;
                        if(hour!=current)return Window(source,now,today,end,false,hours,true,cancel);
                        void Remove(Totals t)=>t.Speed?.Add(u.Tokens.Output,u.Duration,u.Started,(long)r[1]!,-1,u.EstimateMs,u.OutputEnd);
                        Remove(report.Total);
                        Remove(Bucket(report.Models,(string)r[0]!));
                        if(hours)Remove(Bucket(report.Hours,$"{today[5..]} {current:00}:00"));
                    }
                }
                return report;
            }
            return Window(source,now,today,end,rolling,hours,withSpeed,cancel);
        }
    }
    Report Window(string source,long now,string today,long end,bool rolling,bool hours,bool withSpeed,CancellationToken cancel)
    {
            var report=new Report(new(), [], [], [], [], today,today);
            var start=rolling?now-86400000:Midnight(today)-(840L-Settings.Offset)*60000;
            foreach(var r in StreamRows("SELECT data FROM facts WHERE source=$0 AND at BETWEEN $1 AND $2",cancel,source,start,now))
            {
                var f=Unpack<WindowEntry>(r[0]);
                if(!rolling && f.Day!=today)continue;
                void Include(Totals t)
                {
                    t.Add(f.U.Tokens,null,f.Currency,f.Amount,f.U.Compact);
                    if(withSpeed && f.U.At<end)(t.Speed??=new()).Add(f.U.Tokens.Output,f.U.Duration,f.U.Started,f.U.At,1,f.U.EstimateMs,f.U.OutputEnd);
                }
                Include(report.Total);Include(Bucket(report.Models,f.U.Model));
                if(hours)Include(Bucket(report.Hours,Local(f.U.At,f.Offset).ToString("MM-dd HH:00")));
            }
            return report;
    }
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
    // Detail reads carry the revision of the chart and never rebuild its totals.
    public DetailPage Details(Filter filter,CancellationToken cancel=default)
    {
        lock(gate)
        {
            var (from,until)=Range(filter);
            var start=from.ToString("yyyy-MM-dd");var end=until.AddDays(-1).ToString("yyyy-MM-dd");
            var revision=Status(start,end).Revision;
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
            foreach(var row in StreamRows("""
                SELECT model,provider,coalesce(group_id,''),data
                FROM published JOIN progress USING(day) LEFT JOIN price_history USING(version)
                WHERE day BETWEEN $0 AND $1 AND hour=-1 AND ($2 IS NULL OR source=$2)
                AND ($3 IS NULL OR provider=$3) AND ($4 IS NULL OR model=$4) AND ($5 IS NULL OR coalesce(group_id,'')=$5)
                AND ($6=0 OR official=1 OR day=$7)
                AND ($8 IS NULL OR model IN (SELECT value FROM json_each($8)))
                """,cancel,start,end,filter.Source,filter.Provider,filter.Model,filter.GroupId,filter.Analysis,DayAgo(0),SelectedModels(filter,cancel)))
            {
                var model=(string)row[0]!;
                scope.Add(model);
                if(filter.WithinProvider!=null && filter.WithinProvider!=(string)row[1]! ||
                   filter.WithinGroup!=null && filter.WithinGroup!=(string)row[2]! ||
                   filter.WithinModel!=null && filter.WithinModel!=model ||
                   !string.IsNullOrEmpty(search) && !model.Contains(search,StringComparison.OrdinalIgnoreCase))continue;
                var item=ReportRow(row[3]);
                Bucket(all,model).Merge(item);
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
            var today=DayAgo(0);
            foreach (var r in StreamRows("""
                SELECT day,hour,model,coalesce(group_id,''),data,provider,history
                FROM published JOIN progress USING(day) LEFT JOIN price_history USING(version)
                WHERE hour=-1 AND ($6=0 OR official=1 OR day=$7) AND day BETWEEN $0 AND $1 AND ($2 IS NULL OR source=$2)
                AND ($3 IS NULL OR provider=$3) AND ($4 IS NULL OR model=$4) AND ($5 IS NULL OR coalesce(group_id,'')=$5)
                AND ($8 IS NULL OR model IN (SELECT value FROM json_each($8))) ORDER BY model,day
                """, cancel, result.From, result.To, filter.Source, filter.Provider, filter.Model,filter.GroupId,filter.Analysis,today,SelectedModels(filter,cancel)))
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
    void ReadActuals(Dictionary<string,Charge> target,IEnumerable<string> providers,string from,string to,CancellationToken cancel)
    {
        foreach(var provider in providers)
        {
            cancel.ThrowIfCancellationRequested();
            var actual=Expense(provider,from,to,null,0,cancel);
            if(actual.Source=="实扣")target[provider]=actual;
        }
    }
    static bool AccountScope(Filter f)=>f.Analysis && f.Topic is null or "成本" && f.Source==null && f.Model==null &&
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
    sealed record Header(string Id,string GroupId,string Provider,string Group,decimal Factor);
    public object BalanceCards(CancellationToken cancel=default)
    {
        lock(gate)return StreamRows("SELECT id,data FROM wallets",cancel).Select(row=>
        {
            var id=(string)row[0]!;
            var value=Available(Remote(id),()=>Unpack<Wallet>(row[1]).Balance);
            return new {id,value.Amount,value.Source};
        }).ToArray();
    }
    public object Navigation(CancellationToken cancel=default,string? page=null)
    {
        lock(gate)
        {
            bool balances=page is not ("analysis" or "pricing" or "settings");
            var accounts=StreamRows(balances?"SELECT providers.data,wallets.data FROM providers JOIN wallets USING(id)":
                "SELECT data FROM providers",cancel).Select(row=>
            {
                var provider=Unpack<Provider>(row[0]);
                if(!balances && page!="pricing")return (object)new {provider};
                var account=Remote(provider.Id);
                if(!balances)return new {provider,available=new {remote=account==null?null:new {account.Kind}}};
                var value=Available(account,()=>Unpack<Wallet>(row[1]).Balance);
                return new {provider,available=new {value.Amount,value.Source,remote=account==null?null:new {account.Kind}}};
            }).ToArray();
            var versions=StreamRows("""
                SELECT v.data FROM versions v JOIN price_history h ON v.id=h.version
                WHERE h.seq=(SELECT max(seq) FROM price_history WHERE group_id=h.group_id)
                ORDER BY (SELECT min(seq) FROM price_history WHERE group_id=h.group_id)
                """,cancel).Select(row=>Unpack<Header>(row[0])).ToArray();
            var models=page=="pricing"?PoolModels(cancel):page=="analysis"?ModelNames(cancel):[];
            string[] categories=page is "pricing" or "analysis"?Rows("SELECT name FROM categories ORDER BY position").Select(r=>(string)r[0]!).ToArray():[];
            var candidates=balances?Links().Where(Eligible).Select(x=>x.GroupId).ToArray():[];
            return new {accounts,versions,groups=Groups(),models,categories,candidates};
        }
    }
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
    public object SupplierAccounts(string? selected,CancellationToken cancel=default)
    {
        lock(gate)
        {
            var counts=Groups(selected).Where(g=>g.State=="active").CountBy(g=>g.Provider).ToDictionary();
            var accounts=StreamRows("""
                SELECT providers.data,wallets.data FROM providers JOIN wallets USING(id) WHERE $0 IS NULL OR id=$0
                """,cancel,selected).Select(row=>{
                    var provider=Unpack<Provider>(row[0]);
                    var wallet=Unpack<Wallet>(row[1]);
                    if(selected!=null)return (object)new {provider,groupCount=counts.GetValueOrDefault(provider.Id),wallet=new {wallet.Missing},available=Balance(provider.Id,wallet,false)};
                    var binding=Remote(provider.Id);
                    var value=Available(binding,()=>wallet.Balance);
                    var pending=One("SELECT count(*) FROM config WHERE k LIKE 'pending:%' AND v=$0",Pack(provider.Id));
                    return new {provider,groupCount=counts.GetValueOrDefault(provider.Id),wallet=new {wallet.Missing},
                        available=new {value.Amount,value.Source,pending,remote=binding==null?null:new {binding.State},webSite=WebAccount(provider.Id)?.Address}};
                }).ToArray();
            return new {accounts,overview=Array.Empty<Summary>()};
        }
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
    public object SupplierAuthorization(string provider,CancellationToken cancel)
    {
        lock(gate)
        {
            cancel.ThrowIfCancellationRequested();
            return new {available=Balance(provider,WalletOf(provider),false),links=Links().Where(l=>l.Provider==provider).ToArray()};
        }
    }
    // Wallet cards need charges and paid totals. An opened wallet needs pending entries instead.
    public object WalletPage(string? selected,CancellationToken cancel)
    {
        if(selected!=null)
        {
            lock(gate)
            {
                cancel.ThrowIfCancellationRequested();
                var provider=Find<Provider>("providers",selected);
                var wallet=WalletOf(selected);
                var available=Balance(selected,wallet);
                var (pendingSpend,pendingReceipt,pendingRemote)=PendingAmounts(selected,available,cancel);
                var account=new {provider,wallet,available,pendingSpend,pendingReceipt,pendingRemote,wallet.Credit,wallet.TotalCredit,
                    postedSpend=wallet.NetSpent-pendingSpend,postedTotal=wallet.TotalSpent-pendingSpend};
                return new {accounts=new[]{account},overview=Array.Empty<Summary>()};
            }
        }
        var page=ReadWallets(cancel,null,true);
        return new {accounts=page.Accounts.Select(a=>new {a.Provider,a.Today,a.ThisMonth,wallet=new {a.Wallet.Missing},
            available=new {a.Available.Amount,a.Available.Source,a.Available.Pending}}).ToArray(),page.Overview};
    }
    (decimal Spend,decimal Receipt,decimal? Remote) PendingAmounts(string id,BalanceInfo available,CancellationToken cancel)
    {
        // SQLite SUM would round decimal amounts to doubles.
        var pending=StreamRows("""
            SELECT amount FROM facts INDEXED BY pending WHERE provider=$0 AND settled=0
            AND branch IS NOT NULL AND amount IS NOT NULL
            """,cancel,id).Sum(x=>decimal.Parse((string)x[0]!,System.Globalization.CultureInfo.InvariantCulture));
        var receipts=StreamRows("""
            SELECT r.data FROM config c JOIN remote_reports r ON r.id=substr(c.k,9)
            WHERE c.k LIKE 'pending:%' AND c.v=$0 AND r.provider=$1
            """,cancel,Pack(id),id).Sum(x=>Unpack<Evidence>(x[0]).Net??0);
        decimal? remote=available.Remote is {Period:{} period,Last:{} last}
            ?period.Debit??Math.Max(0,period.Opening+period.Receipts-last.Balance):null;
        return (pending,receipts,remote);
    }
    public WalletReport Wallets(CancellationToken cancel=default,string? selected=null)=>ReadWallets(cancel,selected,false);
    WalletReport ReadWallets(CancellationToken cancel,string? selected,bool cards)
    {
        lock (gate)
        {
            var today = DayAgo(0); var first = today[..8] + "01";
            var accounts = StreamRows("SELECT providers.data,wallets.data FROM providers JOIN wallets USING(id) WHERE $0 IS NULL OR id=$0",cancel,selected).Select(r =>
            {
                var provider = Unpack<Provider>(r[0]); var wallet = Unpack<Wallet>(r[1]);
                var day = new Totals(); var month = new Totals(); var paid = new Dictionary<string, decimal>();
                decimal dayCorrection=0,monthCorrection=0;
                foreach (var x in StreamRows("SELECT data,day FROM buckets WHERE provider=$0 AND day BETWEEN $1 AND $2 AND history=0", cancel,provider.Id, first, today))
                {
                    var t = cards?ReportRow(x[0]):Unpack<Totals>(x[0]); month.Merge(t); if ((string)x[1]! == today) day.Merge(t);
                }
                foreach (var x in StreamRows("SELECT data FROM movements WHERE provider=$0 AND day BETWEEN $1 AND $2",cancel,provider.Id,first,today))
                {
                    var m = Unpack<Movement>(x[0]);
                    if(m.Kind=="本地消费校准")
                    {
                        monthCorrection+=m.Amount;
                        if(m.Day==today)dayCorrection+=m.Amount;
                    }
                    if (m.Unit != null) paid[m.Unit] = paid.GetValueOrDefault(m.Unit) + (m.Paid ?? m.Credit);
                }
                Charge For(Totals t,string start)
                {
                    var correction=start==today?dayCorrection:monthCorrection;
                    var result=Expense(provider.Id,start,today,t.Cost.TryGetValue(provider.Currency,out var amount)?amount-correction:null,t.Unknown,cancel);
                    return correction!=0 && result.Source=="本地估算"?result with {Source="本地校准"}:result;
                }
                var available=Balance(provider.Id,wallet,includeSmall:!cards);
                var (pending,receipts,remotePending)=cards?default:PendingAmounts(provider.Id,available,cancel);
                return new Account(provider,wallet,day,month,paid,available,wallet.Credit,wallet.TotalCredit,
                    For(day,today),For(month,first),pending,receipts,remotePending);
            }).ToArray();
            if(selected!=null)return new(accounts,[]);
            var units = accounts.SelectMany(a => a.Paid.Keys.Append(a.Provider.Currency)).Distinct();
            // Archived wallets retain transactions, but their balances are no longer available.
            var overview = units.Select(unit =>
            {
                var group = accounts.Where(a => a.Provider.Currency == unit).ToArray();
                var paid = accounts.Where(a=>a.Paid.ContainsKey(unit)).ToArray();
                var active=group.Where(a=>a.Provider.State=="active").ToArray();
                static decimal? Total(Charge[] values)=>values.Any(v=>v.Amount!=null)?values.Sum(v=>v.Amount):null;
                static string Basis(Charge[] values)
                {
                    var actual=values.Count(x=>x.Source=="实扣");
                    return actual==0?"本地估算":actual==values.Count(x=>x.Amount!=null)?"实扣":"部分实扣";
                }
                var days=group.Select(a=>a.Today).ToArray();var months=group.Select(a=>a.ThisMonth).ToArray();
                return new Summary(unit,active.Length==0?null:active.Sum(a=>a.Available.Amount),Total(days),Total(months),
                    paid.Length==0?null:paid.Sum(a=>a.Paid[unit]),group.Sum(a=>a.Today.Source=="实扣"?0:a.Day.Unknown),
                    group.Sum(a=>a.ThisMonth.Source=="实扣"?0:a.Month.Unknown),Basis(days),Basis(months));
            }).ToArray();
            return new(accounts,overview);
        }
    }
    public Movement[] Receipts(string provider,int page,CancellationToken cancel=default)
    {
        lock(gate)return StreamRows("SELECT data FROM movements WHERE provider=$0 ORDER BY rowid DESC",cancel,provider)
            .Select(r=>Unpack<Movement>(r[0])).Where(m=>m.Kind=="入账" || m.Id.StartsWith("remote:",StringComparison.Ordinal))
            .Skip(Math.Max(page,0)*25).Take(25).ToArray();
    }
    public Movement[] Movements(string id, int page = 0,CancellationToken cancel=default)
    {
        lock (gate) return StreamRows("SELECT data FROM movements WHERE provider=$0 ORDER BY rowid DESC LIMIT 100 OFFSET $1", cancel, id, Math.Max(page, 0) * 100L).Select(x => BranchLabel(Unpack<Movement>(x[0]))).ToArray();
    }
    public decimal? Compare(string id, string model, Tokens tokens)
    {
        lock (gate)
        {
            var e = Find<Edition>("versions", id); return QuoteFor(e,model)?.Cost(tokens, e.Factor, singleRequest: false);
        }
    }
}
