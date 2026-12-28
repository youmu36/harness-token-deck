using static Deck.Rules;
namespace Deck;

public record SpeedResult(decimal? Tps,string? Basis,long Samples,int Days=0,long Missing=0);
public record CostResult(string Currency,decimal? TokensPerUnit,long Tokens,long Priced,long Count,bool Free,string? Missing=null);
public record ModelResult(string Key,SpeedResult? Speed,CostResult? Cost,Dictionary<string,SpeedResult>? Trend);
public record ModelReport(string From,string To,List<ModelResult> Rows,long Revision=0,long Through=0,bool Pending=false,bool Incomplete=false,int Page=0,bool More=false);

public sealed partial class Ledger
{
    sealed record CostBucket(long Count,long Unknown,long Input,long Output,Dictionary<string,decimal> Cost,CostBucket? Priced);
    sealed class Comparison
    {
        public decimal Amount;
        public string? Reason;
        public long Tokens,Priced,Count;
    }
    IEnumerable<Edition> CurrentOffers(Filter filter,CancellationToken cancel)
    {
        foreach(var row in StreamRows("""
            SELECT v.data FROM versions v JOIN price_history h ON h.version=v.id JOIN price_groups g ON g.id=h.group_id
            JOIN providers p ON p.id=g.provider
            WHERE h.seq=(SELECT max(seq) FROM price_history WHERE group_id=h.group_id)
            AND ($0 IS NULL OR h.group_id=$0) AND ($1 IS NULL OR g.provider=$1)
            AND coalesce(json_extract(g.data,'$.state'),'active')='active'
            AND coalesce(json_extract(p.data,'$.state'),'active')='active'
            """,cancel,filter.GroupId,filter.Provider))
            yield return Unpack<Edition>(row[0]);
    }
    public ModelReport ModelsReport(Filter filter,bool velocity,Tokens? load,CancellationToken cancel=default)
    {
        lock(gate)
        {
            Require(!velocity || load==null,"TPS 不使用模拟负载");
            var start="";var end="";
            if(load==null)
            {
                var (from,until)=Range(filter);
                start=from.ToString("yyyy-MM-dd");end=until.AddDays(-1).ToString("yyyy-MM-dd");
            }
            Require(filter.Device==null || load==null && filter.Device!="all","分析仅支持单台设备的历史用量");
            var devices=ReadDevices(filter with {Analysis=true,Topic=velocity?"TPS":"性价比"},start,end,cancel);
            var info=load==null?devices?.Info??Status(start,end):(Revision:(long?)One("SELECT max(seq) FROM price_history")??0,Through:0L,Pending:false,Incomplete:false);
            var page=filter.Revision!=null && filter.Revision!=info.Revision?0:Math.Clamp(filter.Page,0,100000);
            var result=new ModelReport(start,end,[],info.Revision,info.Through,info.Pending,info.Incomplete,page);
            if(velocity)return devices==null?DailySpeeds(filter,result,cancel):PeerSpeeds(filter,devices,result);
            var groups=new Dictionary<(string Key,string Unit),Comparison>();
            var detail=filter.Model!=null;
            Comparison Lookup(string key,string unit="")
            {
                if(!groups.TryGetValue((key,unit),out var value))groups[(key,unit)]=value=new();
                return value;
            }
            if(devices!=null)
            {
                foreach(var line in devices.Rows)
                {
                    var t=line.Value;
                    var c=Lookup(detail?line.Group:line.Model,line.Unit??"");
                    c.Count+=t.Count;
                    if(line.PricedTokens is not long tokens || t.Cost.Count!=1)
                    {
                        if(t.Count>t.Unknown)c.Reason="旧版未共享已计价 Token";
                        continue;
                    }
                    c.Priced+=t.Count-t.Unknown;
                    c.Tokens+=tokens;
                    c.Amount+=t.Cost.Values.Single();
                }
            }
            else if(load!=null)
            {
                Require(load.Valid,"请填写有效的非零负载");
                var selected=SelectedModels(filter,cancel) is {} json?Unpack<HashSet<string>>(json):null;
                foreach(var v in CurrentOffers(filter,cancel))
                {
                    foreach(var (name,q) in PoolQuotes(v))
                    {
                        cancel.ThrowIfCancellationRequested();
                        if(detail && name!=filter.Model || selected!=null && !selected.Contains(name))continue;
                        var c=Lookup(detail?v.GroupId:name,q.Currency);
                        c.Count++;
                        if(q.Cost(load,v.Factor,singleRequest:false) is not decimal cost)
                        {
                            c.Reason=q.Threshold!=null?"缺少单请求长度":q.Scheduled?"缺少计价时点":"负载所需单价不完整";
                            continue;
                        }
                        // Overview uses the lowest comparable current offer, never a blended currency.
                        if(c.Priced++==0 || c.Amount>cost)c.Amount=cost;
                        c.Tokens=load.Input+load.Output;
                    }
                }
            }
            else
            {
                Dictionary<string,string> currencies=[];
                foreach(var row in StreamRows("""
                    SELECT provider,model,coalesce(group_id,''),data
                    FROM published JOIN progress USING(day) LEFT JOIN price_history USING(version)
                    WHERE hour=-1 AND (official=1 OR day=$6) AND day BETWEEN $0 AND $1 AND ($2 IS NULL OR source=$2)
                    AND ($3 IS NULL OR provider=$3) AND ($4 IS NULL OR model=$4) AND ($5 IS NULL OR coalesce(group_id,'')=$5) AND ($7 IS NULL OR model IN (SELECT value FROM json_each($7)))
                    """,cancel,result.From,result.To,filter.Source,filter.Provider,filter.Model,filter.GroupId,DayAgo(0),SelectedModels(filter,cancel)))
                {
                    var key=detail?(string)row[2]!:(string)row[1]!;
                    var cost=Unpack<CostBucket>(row[3]);
                    var priced=cost.Priced;
                    var unit=priced?.Cost.Keys.FirstOrDefault()??cost.Cost.Keys.FirstOrDefault()??"";
                    // Keep a wholly unpriced day in the same currency's coverage denominator.
                    if(unit.Length==0 && row[0] is string {Length:>0} provider)
                    {
                        if(!currencies.TryGetValue(provider,out var currency))
                            currencies[provider]=currency=Find<Provider>("providers",provider).Currency;
                        unit=currency;
                    }
                    var c=Lookup(key,unit);
                    c.Count+=cost.Count;
                    if(priced==null || priced.Count!=cost.Count-cost.Unknown || priced.Cost.Count!=1)continue;
                    c.Tokens+=priced.Input+priced.Output;c.Priced+=priced.Count;c.Amount+=priced.Cost[unit];
                }
            }
            foreach(var ((key,unit),value) in groups)
                result.Rows.Add(new(key,null,new(unit,value.Amount>0?value.Tokens/value.Amount:null,
                    value.Tokens,value.Priced,value.Count,value.Priced>0 && value.Amount==0,value.Priced==0?value.Reason:null),null));
            return PageOf(result);
        }
    }
    static ModelReport PageOf(ModelReport report)
    {
        // Page comparable rates before free and unavailable entries, even with an unknown currency.
        var ordered=report.Rows.OrderBy(x=>x.Cost is {TokensPerUnit:null} cost?cost.Free?1:2:0)
            .ThenBy(x=>x.Cost?.Currency,StringComparer.Ordinal)
            .ThenByDescending(x=>x.Speed?.Tps??x.Cost?.TokensPerUnit)
            .ThenBy(x=>x.Key,StringComparer.Ordinal);
        int page=report.Page*25>=report.Rows.Count?0:report.Page;
        return report with {Page=page,Rows=ordered.Skip(page*25).Take(25).ToList(),More=report.Rows.Count>(page+1)*25};
    }
    Dictionary<string,Dictionary<string,SpeedResult>> LegacySpeeds(Filter filter,ModelReport report,CancellationToken cancel)
    {
        Dictionary<string,Dictionary<string,SpeedResult>> result=[];
        if(One("SELECT v FROM config WHERE k='legacy-through'") is not string value)return result;
        var last=Unpack<string>(value);
        if(string.CompareOrdinal(report.From,last)>0)return result;
        string? key=null,day=null;
        Speed sum=new();
        void Finish()
        {
            if(key==null || day==null || sum.Value==null)return;
            if(!result.TryGetValue(key,out var series))result[key]=series=[];
            series[day]=new(sum.Value,"旧口径",0,1);
        }
        foreach(var row in StreamRows("""
            SELECT CASE WHEN $4 IS NULL THEN model ELSE coalesce(group_id,'') END AS k,day,data
            FROM published JOIN progress USING(day) LEFT JOIN price_history USING(version)
            WHERE hour=-1 AND day BETWEEN $0 AND $1 AND day<=$6 AND official=1 AND ($2 IS NULL OR source=$2)
            AND ($3 IS NULL OR provider=$3) AND ($4 IS NULL OR model=$4) AND ($5 IS NULL OR coalesce(group_id,'')=$5) AND ($7 IS NULL OR model IN (SELECT value FROM json_each($7)))
            ORDER BY k,day
            """,cancel,report.From,report.To,filter.Source,filter.Provider,filter.Model,filter.GroupId,last,SelectedModels(filter,cancel)))
        {
            if(key!=(string)row[0]! || day!=(string)row[1]!)
            {
                Finish();sum=new();key=(string)row[0]!;day=(string)row[1]!;
            }
            var total=Unpack<Totals>(row[2]);
            sum.Merge(total.Speed??Speed.Legacy(total));
        }
        Finish();
        return result;
    }
    static ModelReport PeerSpeeds(Filter f,DeviceReportData data,ModelReport result)
    {
        // Each point is a publisher-computed mean. Only combine disjoint session
        // samples on the same device and day. Preserve equal weighting across days.
        var detail=f.Model!=null;
        var split=data.Speeds.Where(x=>x.Speed.Group!=null)
            .Select(x=>(x.Day,x.Speed.Source,x.Speed.Model)).ToHashSet();
        var complete=data.Speeds.Where(x=>x.Speed.IncludesUnassigned)
            .Select(x=>(x.Day,x.Speed.Source,x.Speed.Model)).ToHashSet();
        var selected=data.Speeds.Where(x=>
        {
            var s=x.Speed;
            if(detail && f.Model!=s.Model)return false;
            if(f.Provider!=null && f.Provider!=(s.Provider??"") || f.GroupId!=null && f.GroupId!=(s.Group??""))return false;
            var key=(x.Day,s.Source,s.Model);
            if(split.Contains(key) && (detail || f.GroupId!=null || f.Provider!=null))
            {
                if(x.Unassigned)return true;
                return detail || f.GroupId!=null?s.Group!=null:s.Group==null && s.Provider!=null;
            }
            return s.Provider==null && (!x.Unassigned || !complete.Contains(key));
        });
        static string Basis(IEnumerable<string?> values)=>values.Contains("分钟粗估")?"分钟粗估":
            values.Contains("请求估算")?"请求估算":"生成计时";
        foreach(var model in selected.GroupBy(x=>detail?x.Speed.Group??"":x.Speed.Model))
        {
            var series=new Dictionary<string,SpeedResult>();
            foreach(var day in model.GroupBy(x=>x.Day,x=>x.Speed))
            {
                var count=day.Sum(x=>x.Samples);
                var tps=count==0?null:day.Count()==1?day.First().Tps:day.Sum(x=>x.Tps*x.Samples)/count;
                series[day.Key]=new(tps,Basis(day.Select(x=>x.Basis)),count,1,day.Sum(x=>x.Missing));
            }
            var valid=series.Values.Where(x=>x.Tps!=null).ToArray();
            result.Rows.Add(new(model.Key,new(valid.Average(x=>x.Tps),Basis(valid.Select(x=>x.Basis)),valid.Sum(x=>x.Samples),
                valid.Length,series.Values.Sum(x=>x.Missing)),null,detail?series:null));
        }
        return PageOf(result);
    }
    ModelReport DailySpeeds(Filter f,ModelReport result,CancellationToken cancel)
    {
        var detail=f.Model!=null;
        var legacy=LegacySpeeds(f,result,cancel);
        Dictionary<string,SpeedResult> series=[];
        string? current=null;
        void Finish()
        {
            if(current==null)return;
            if(legacy.Remove(current,out var old))
                foreach(var (day,value) in old)series.TryAdd(day,value);
            var valid=series.Values.Where(x=>x.Tps!=null).ToArray();
            string basis=valid.Any(x=>x.Basis=="旧口径")?"旧口径":valid.Any(x=>x.Basis=="分钟粗估")?"分钟粗估":
                valid.Any(x=>x.Basis=="请求估算")?"请求估算":"生成计时";
            result.Rows.Add(new(current,new(valid.Length==0?null:valid.Average(x=>x.Tps),basis,
                valid.Sum(x=>x.Samples),valid.Length,series.Values.Sum(x=>x.Missing)),null,detail?series:null));
            series=[];
        }
        foreach(var row in StreamRows("""
            WITH samples AS (
                SELECT CASE WHEN $4 IS NULL THEN model ELSE group_id END AS k,day,session,
                    sum(output) AS tokens,sum(ms) AS elapsed,sum(estimated) AS estimates,sum(rough) AS minutes,sum(missing) AS gaps
                FROM speed_daily JOIN progress USING(day)
                WHERE day BETWEEN $0 AND $1 AND (official=1 OR day=$6) AND ($2 IS NULL OR source=$2)
                AND ($3 IS NULL OR provider=$3) AND ($4 IS NULL OR model=$4) AND ($5 IS NULL OR coalesce(group_id,'')=$5) AND ($7 IS NULL OR model IN (SELECT value FROM json_each($7)))
                GROUP BY k,day,session)
            SELECT k,day,avg(1000.0*tokens/nullif(elapsed,0)),sum(elapsed>0),sum(estimates),sum(minutes),sum(gaps)
            FROM samples GROUP BY k,day ORDER BY k,day
            """,cancel,result.From,result.To,f.Source,f.Provider,f.Model,f.GroupId,DayAgo(0),SelectedModels(f,cancel)))
        {
            var key=(string)row[0]!;
            if(current!=key){Finish();current=key;}
            series[(string)row[1]!]=new(row[2]==null?null:Convert.ToDecimal(row[2]),
                (long)row[5]!>0?"分钟粗估":(long)row[4]!>0?"请求估算":"生成计时",(long)row[3]!,1,(long)row[6]!);
        }
        Finish();
        foreach(var key in legacy.Keys.ToArray()){current=key;Finish();}
        return PageOf(result);
    }
}
