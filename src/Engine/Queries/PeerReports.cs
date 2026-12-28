using static Deck.Rules;

namespace Deck;

public sealed class ReportDimensions
{
    public Dictionary<string,string> Providers {get;}=[];
    public Dictionary<string,string> Groups {get;}=[];
    public SortedSet<string> Models {get;}=new(StringComparer.Ordinal);
    public Dictionary<string,decimal[]> Components {get;}=[];
    public bool HasComponents {get;set;}=true;
    public bool Partial {get;set;}
    public int Devices {get;set;}
}

public sealed partial class Ledger
{
    const string UnnamedModel="未共享模型名";
    sealed record PeerDay(string Device,CloudDay Data);
    // Charts and details use the same manifest, exclusions, wallet priority and takeover date.
    IEnumerable<PeerDay> PeerDays(SyncIdentity owner,string? device,string? lineage,string start,string end,CancellationToken cancel)
    {
        var exclusions=Exclusions();
        var links=SyncLinks().Select(l=>l.WalletId).ToHashSet();
        foreach(var header in StreamRows("""
            SELECT manifest FROM sync_heads WHERE space=$0 AND device<>$1
            AND ($2 IS NULL OR device=$2) AND ($3 IS NULL OR lineage=$3)
            """,cancel,owner.Space,owner.Device,device,lineage))
        {
            var head=Unpack<SyncManifest>(header[0]);
            var permitted=head.Files.Select(f=>f.WalletId).ToHashSet();
            if(permitted.Contains("usage"))permitted.IntersectWith(["usage","unassigned"]);
            else permitted.RemoveWhere(w=>w!="unassigned" && !links.Contains(w));
            var months=head.Files.Select(f=>(f.WalletId,f.Month)).ToHashSet();
            var omit=exclusions.Where(e=>e.Device==head.Device && e.Lineage==head.Lineage).ToArray();
            foreach(var r in StreamRows("""
                SELECT d.wallet,d.day,d.data FROM sync_peer_day d LEFT JOIN sync_retired t USING(space,device,lineage)
                WHERE d.space=$0 AND d.device=$1 AND d.lineage=$2 AND d.stream='usage'
                AND d.day BETWEEN $3 AND $4 AND (t.through IS NULL OR d.day<=t.through)
                """,cancel,owner.Space,head.Device,head.Lineage,start,end))
            {
                var wallet=(string)r[0]!;
                if(!permitted.Contains(wallet) || !months.Contains((wallet,((string)r[1]!)[..7])))continue;
                var day=Unpack<CloudDay>(r[2]);
                if(day.Deleted && day.Speeds is not {Length:>0})continue;
                if(omit.Length>0)
                {
                    bool Allowed(string source)=>!omit.Any(e=>e.Source==source && string.CompareOrdinal(day.Day,e.First)>=0 &&
                        string.CompareOrdinal(day.Day,e.Last)<=0);
                    day=day with {Rows=[..day.Rows.Where(x=>Allowed(x.Source))],
                        Speeds=day.Speeds?.Where(v=>Allowed(v.Source)).ToArray()};
                }
                yield return new(head.Device,day);
            }
        }
    }

    readonly record struct ReportLine(string Day,string Model,string Provider,string Group,bool History,Totals Value,string? Unit=null,long? PricedTokens=null);
    sealed class DeviceReportData
    {
        public readonly ReportDimensions Dimensions=new();
        public readonly List<ReportLine> Rows=[];
        public readonly List<(string Day,DayVelocity Speed,bool Unassigned)> Speeds=[];
        public (long Revision,long Through,bool Pending,bool Incomplete) Info;
    }
    string? peerVersion;
    readonly Dictionary<(string? Device,string? Lineage,string From,string To),PeerDay[]> reportDays=[];
    internal long PeerDayReads {get;private set;}

    // Cache immutable source rows only. Each filter creates its own mutable totals.
    IEnumerable<PeerDay> VisibleDays(SyncIdentity owner,string? device,string? lineage,string start,string end,CancellationToken cancel)
    {
        var key=(device,lineage,start,end);
        if(reportDays.TryGetValue(key,out var cached))
        {
            foreach(var row in cached){cancel.ThrowIfCancellationRequested();yield return row;}
            yield break;
        }
        int size=0;
        var rows=new List<PeerDay>();
        PeerDayReads++;
        foreach(var day in PeerDays(owner,device,lineage,start,end,cancel))
        {
            size+=1+day.Data.Rows.Length+(day.Data.Speeds?.Length??0);
            if(size<=4096)rows.Add(day);
            yield return day;
        }
        if(size>4096)yield break;
        if(reportDays.Count>=3)reportDays.Remove(reportDays.Keys.First());
        reportDays[key]=rows.ToArray();
    }
    long peerRevision;

    DeviceReportData? ReadDevices(Filter f,string start,string end,CancellationToken cancel,bool optionsOnly=false)
    {
        if(f.Device==null)return null;
        var owner=SyncOwner();
        var all=f.Device=="all";
        Require(f.Space==owner.Space && !f.Hours && f.DetailDay==null && f.Categories is not {Length:>0} &&
            (all?!f.Analysis && f.Provider==null && f.GroupId==null && f.Lineage==null:
                SyncFormat.ValidId(f.Device) && SyncFormat.ValidId(f.Lineage) && f.Device!=owner.Device),
            "请选择当前空间内的设备和有效的日统计范围");
        var heads=Rows("""
            SELECT h.device,h.lineage,h.commitId,h.stamp,t.through FROM sync_heads h
            LEFT JOIN sync_retired t USING(space,device,lineage) WHERE h.space=$0 AND h.device<>$1 ORDER BY h.device,h.lineage
            """,owner.Space,owner.Device);
        var selected=heads.Where(h=>all || (string)h[0]! ==f.Device && (string)h[1]! ==f.Lineage).ToArray();
        Require(all || selected.Length==1,"所选设备已不可用，请重新选择数据源");
        var local=all?Status(start,end):default;
        // A page token changes on a replacement, permission change or exclusion, even
        // when the maximum local publication number stays the same.
        var stamp=Pack(new {owner.Space,heads,links=SyncLinks().Select(x=>x.WalletId),exclusions=Exclusions(),
            publication=One("SELECT max(revision) FROM progress")});
        if(peerVersion!=stamp){peerVersion=stamp;peerRevision--;reportDays.Clear();}
        var result=new DeviceReportData{Info=(peerRevision,local.Through,local.Pending,local.Incomplete)};
        var dimensions=result.Dimensions;
        var included=new HashSet<string>();
        // Compact once per day/model before sorting an annual chart across machines.
        var buckets=new Dictionary<(string Day,string Model),Totals>();
        void Include(ReportLine line)
        {
            if(f.Analysis){result.Rows.Add(line);return;}
            var key=(line.Day,line.Model);
            if(!buckets.TryGetValue(key,out var bucket))
            {
                buckets[key]=line.Value;
                result.Rows.Add(line);
            }
            else bucket.Merge(line.Value);
        }
        var today=DayAgo(0);
        foreach(var peer in VisibleDays(owner,all?null:f.Device,f.Lineage,start,end,cancel))
        {
            var day=peer.Data;
            result.Info.Through=Math.Max(result.Info.Through,day.Through);
            if(!day.Official && day.Day!=today)
            {
                result.Info.Incomplete=true;
                if(f.Analysis)continue;
            }
            foreach(var row in day.Rows)
            {
                cancel.ThrowIfCancellationRequested();
                if(f.Source!=null && f.Source!=row.Source)continue;
                var info=row.Report;
                var unit=info?.Unit??row.Cost.Keys.FirstOrDefault()??"";
                var provider=ReportProvider(info?.Provider??"",unit);
                var group=ReportGroup(provider,info?.Group??"");
                var model=row.Model.Length==0?UnnamedModel:row.Model;
                dimensions.Providers[provider]=provider==""?"":unit;
                dimensions.Groups[group]=provider;
                dimensions.Models.Add(model);
                if(optionsOnly || f.Analysis && f.Topic=="TPS")continue;
                if(f.Provider!=null && provider!=f.Provider || f.GroupId!=null && group!=f.GroupId ||
                    f.Model!=null && f.Model!=model)continue;
                included.Add(peer.Device);
                if(info==null)dimensions.HasComponents=false;
                if(info!=null && f.Analysis && unit!="")
                {
                    if(!dimensions.Components.TryGetValue(unit,out var parts))dimensions.Components[unit]=parts=new decimal[4];
                    for(int i=0;i<parts.Length;i++)parts[i]+=info.Components[i];
                }
                Include(new(day.Day,model,provider,group,row.History,AsTotals(row,all),unit,info?.PricedTokens));
            }
            if(!optionsOnly && f.Topic=="TPS" && day.Speeds!=null)
                foreach(var speed in day.Speeds)
                    if(f.Source==null || f.Source==speed.Source)
                        result.Speeds.Add((day.Day,speed.Model.Length==0?speed with {Model=UnnamedModel}:speed,day.WalletId=="unassigned"));
        }
        dimensions.Devices=included.Count+(all?1:0);
        dimensions.Partial=selected.Any(h=>!included.Contains((string)h[0]!));
        if(all && optionsOnly)
            foreach(var row in StreamRows("""
                SELECT DISTINCT model FROM published WHERE hour=-1 AND day BETWEEN $0 AND $1 AND ($2 IS NULL OR source=$2)
                """,cancel,start,end,f.Source))dimensions.Models.Add((string)row[0]!);
        else if(all)
            foreach(var row in LocalReportLines(f with {Overview=true},start,end,cancel))
            {
                row.Value.AdditiveOnly=true;
                dimensions.Models.Add(row.Model);
                Include(row);
            }
        return result;
    }

    static Totals AsTotals(UsageNumbers row,bool all)
    {
        var speed=new Speed{Output=row.TimedOutput,Millis=row.TimedMilliseconds,ApproxOutput=row.EstimatedOutput,
            ApproxMillis=row.EstimatedMilliseconds,Untimed=row.UntimedOutput,Minutes=row.OccupiedMinutes};
        return new()
        {
            Count=row.Requests,Input=row.Input,Output=row.Output,Read=row.Read,Covered=row.Covered,
            CacheSamples=row.CacheSamples,Written=row.Written,WriteSamples=row.WriteSamples,Compact=row.Compact,
            Classified=row.Classified,Breaks=row.Breaks,LargeMisses=row.LargeMisses,Unknown=row.UnknownPrice,
            Cost=new(row.Cost),Components=row.Report?.Components??new decimal[4],Speed=all?null:speed,AdditiveOnly=all
        };
    }

    IEnumerable<ReportLine> LocalReportLines(Filter f,string start,string end,CancellationToken cancel)
    {
        foreach(var r in PublishedRows(f,start,end,false,cancel))
            yield return new((string)r[0]!, (string)r[2]!, (string)r[5]!, (string)r[3]!, (long)r[6]! !=0,
                f.Overview?ReportRow(r[4]):Unpack<Totals>(r[4]));
    }

    public ReportDimensions ReportOptions(Filter filter,CancellationToken cancel=default)
    {
        lock(gate)
        {
            var (from,until)=Range(filter);
            var data=ReadDevices(filter with {Model=null,Provider=null,GroupId=null,Overview=true},
                from.ToString("yyyy-MM-dd"),until.AddDays(-1).ToString("yyyy-MM-dd"),cancel,optionsOnly:true);
            return data?.Dimensions??throw new InvalidDataException("请选择已同步设备");
        }
    }
}
