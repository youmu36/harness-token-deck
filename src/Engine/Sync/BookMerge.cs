using static Deck.Rules;
using static Deck.SyncFormat;

namespace Deck;

public sealed record BookAmounts(decimal Credit,decimal Spend,long Revision=0);
public sealed record BookChange(string Id,string Axis,decimal Amount,long? Occurred,long Stamp,string Kind,string? Original=null);
public sealed record BookTarget(string Axis,decimal Before,decimal Value,long? Through,string[] Included,string[] Parents,
    string Kind,long? Revision=null);
public sealed record BookPacket(int Schema,string Space,CloudWallet Wallet,string Device,string Lineage,long Sequence,
    string Id,string? Previous,long Stamp,BookTarget[] Targets,BookChange[] Changes,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Stream=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] BookRow[]? Rows=null);
public sealed record BookField(decimal? Value,long? Through,string[] Tips,bool Conflict,int Held);
public sealed record BookTotals(BookField Credit,BookField Spend);
public sealed record BookDay(string Day,decimal Spend,decimal Credit);
public sealed record BookDetails(string WalletId,string Alias,string Unit,BookTotals Totals,int Pending,
    [property:System.Text.Json.Serialization.JsonIgnore] BookPacket[] History)
{
    public bool PendingCredit {get;init;}
    public bool PendingSpend {get;init;}
    public bool Split=>History.Any(p=>p.Schema==6);
    public decimal? CreditDifference=>Totals.Credit.Value-Days.Sum(d=>d.Credit);
    public decimal? SpendDifference=>Totals.Spend.Value-Days.Sum(d=>d.Spend);
    // Old V5 files contain individual entries. Never return those or calibration targets as daily activity.
    public BookDay[] Days {get;}=History.SelectMany(p=>p.Changes).Where(c=>c.Occurred!=null).DistinctBy(c=>c.Id).Concat(SplitRows.Diary(History))
        .GroupBy(c=>Day(c.Occurred!.Value,History[0].Wallet.Offset))
        .Select(g=>new BookDay(g.Key,g.Where(c=>c.Axis=="spend").Sum(c=>c.Amount),g.Where(c=>c.Axis=="credit").Sum(c=>c.Amount)))
        .Where(d=>d.Spend!=0 || d.Credit!=0).OrderByDescending(d=>d.Day,StringComparer.Ordinal).ToArray();
}

internal static class BookMerge
{
    internal const string Folder="wallets-v5";
    internal static string PathFor(BookPacket p)=>p.Schema==6?CloudNames.WalletPath(p):$"{Folder}/{p.Wallet.WalletId}-{p.Id}.json";
    internal static void Validate(BookPacket p,string space,string path,long now)
    {
        var w=p.Wallet;
        Require(ValidId(p.Device) && w.Offset is >=-720 and <=840 && p.Stamp>0 && p.Stamp<=now+300000 &&
            p.Targets.All(t=>t!=null),"钱包元数据无效");
        if(p.Schema==6)SplitRows.Validate(p,now);
        else Require(p.Schema==5 && p.Stream==null && p.Rows==null);
        Require(space==p.Space && ValidId(space) && ValidId(w.WalletId) && ValidId(w.PeriodId) &&
            ValidId(p.Id) && ValidId(p.Device) && ValidId(p.Lineage) && PathFor(p)==path && p.Stamp>0 && p.Stamp<=now+300000 &&
            p.Sequence>0 && (p.Sequence==1?p.Previous==null:ValidId(p.Previous)) && w.Values.Length==0 &&
            p.Targets.Length<=2 && p.Changes.Length<=6000,"供应商钱包版本或路径异常");
        // Apply the same identity, currency and account-hint rules as the legacy catalogue.
        SyncValidation.WalletIdentity(w,now);
        Require(p.Changes.All(c=>c!=null && ValidId(c.Id) && c.Axis is "credit" or "spend" &&
            c.Kind is "usage" or "fund" or "correct" or "adjust" && (c.Original==null || ValidId(c.Original)) &&
            c.Stamp>0 && c.Stamp<=now+300000 && (c.Occurred==null || c.Occurred>0 && c.Occurred<=now+300000)) &&
            p.Targets.All(t=>t!=null && t.Axis is "credit" or "spend" && t.Kind is "initial" or "migrate" or "manual" or "site" &&
                t.Value>=0 && t.Before>=0 && (t.Through==null || t.Through>0 && t.Through<=now+300000) &&
                t.Parents.Length<=128 && t.Included.Length<=10000 && t.Parents.Concat(t.Included).All(ValidId)) &&
            p.Targets.DistinctBy(t=>t.Axis).Count()==p.Targets.Length,"金额、时间或来源范围异常");
    }

    internal static BookTotals Resolve(IEnumerable<BookPacket> input)
    {
        var packets=input.GroupBy(p=>p.Id).Select(g=>{
            if(g.Count()>1)Require(g.Select(Ledger.Pack).Distinct().Count()==1,"同一提交存在不同内容");
            return g.First();
        }).OrderBy(p=>p.Id,StringComparer.Ordinal).ToArray();
        Require(packets.Length is >0 and <=10000,"供应商钱包版本缺失或过多");
        var w=packets[0].Wallet;
        Require(packets.All(p=>p.Space==packets[0].Space && p.Wallet.WalletId==w.WalletId &&
            p.Wallet.PeriodId==w.PeriodId && p.Wallet.AccountRef==w.AccountRef && p.Wallet.Cutoff==w.Cutoff &&
            p.Wallet.Offset==w.Offset && p.Wallet.Mode==w.Mode && p.Wallet.Unit==w.Unit) &&
            packets.Select(p=>p.Wallet.Hint).OfType<AccountHint>().Distinct().Count()<=1,"账户或期间冲突");
        Require(packets.All(p=>p.Schema==packets[0].Schema),"不同版本的钱包不能混合开账");
        Require(packets.Count(p=>p.Stream=="open")<=1,"云端开账版本冲突");
        Require(!packets.Any(p=>p.Schema==6) || packets.Any(p=>p.Stream=="open"),"缺少独立开账快照");
        foreach(var stream in packets.GroupBy(p=>(p.Device,p.Lineage,p.Stream)))
        {
            long seq=0;
            string? prior=null;
            foreach(var item in stream.OrderBy(p=>p.Sequence))
            {
                Require(item.Sequence==++seq && item.Previous==prior,"钱包来源版本不连续");
                prior=item.Id;
            }
        }
        var ids=packets.Select(p=>p.Id).ToHashSet();
        var events=new Dictionary<string,(BookChange Change,string Packet)>();
        foreach(var packet in packets)
            foreach(var c in packet.Changes)
                Require(events.TryAdd(c.Id,(c,packet.Id)) || events[c.Id].Change==c,"同一账目编号内容不一致");
        BookField Axis(string axis)
        {
            var nodes=packets.SelectMany(p=>p.Targets.Where(t=>t.Axis==axis).Select(t=>(p.Id,Target:t)))
                .ToDictionary(x=>x.Id,x=>x.Target);
            if(nodes.Count==0)return new(null,null,[],true,0);
            var parents=nodes.Values.SelectMany(t=>t.Parents).ToHashSet();
            Require(parents.All(nodes.ContainsKey) && nodes.Values.All(t=>t.Included.All(ids.Contains)),"缺少校准依赖版本");
            var tips=nodes.Keys.Except(parents).Order(StringComparer.Ordinal).ToArray();
            var levels=new Dictionary<string,int>();
            var children=nodes.Keys.ToDictionary(id=>id,_=>new List<string>());
            var counts=nodes.ToDictionary(k=>k.Key,k=>k.Value.Parents.Length);
            foreach(var (id,t) in nodes)foreach(var parent in t.Parents)children[parent].Add(id);
            var ready=new Queue<string>(counts.Where(x=>x.Value==0).Select(x=>x.Key));
            while(ready.TryDequeue(out var id))
            {
                levels[id]=nodes[id].Parents.Select(p=>levels[p]).DefaultIfEmpty().Max()+1;
                foreach(var child in children[id])if(--counts[child]==0)ready.Enqueue(child);
            }
            Require(levels.Count==nodes.Count,"校准版本循环");
            HashSet<string> Ancestors(string id)
            {
                var seen=new HashSet<string>();
                var pending=new Stack<string>([id]);
                while(pending.TryPop(out var next))
                    if(seen.Add(next))foreach(var parent in nodes[next].Parents)pending.Push(parent);
                return seen;
            }
            var choices=tips.Select(id=>nodes[id]).ToArray();
            var latest=choices.Where(t=>t.Kind=="site" && t.Through!=null).OrderByDescending(t=>t.Through)
                .ThenByDescending(t=>t.Revision).FirstOrDefault();
            var chosen=latest??choices[0];
            bool Equivalent(BookTarget t)=>t.Value==chosen.Value && t.Through==chosen.Through &&
                (t.Kind=="site" && chosen.Kind=="site" && t.Through!=null || t.Included.ToHashSet().SetEquals(chosen.Included));
            var conflict=choices.Any(t=>!Equivalent(t) && !(latest!=null && t.Kind=="site" &&
                (t.Through<latest.Through || t.Through==latest.Through && t.Revision<latest.Revision)));
            if(conflict && (latest==null || choices.Any(t=>t.Kind=="site" && t.Through==latest.Through &&
                t.Revision==latest.Revision && t.Value!=latest.Value)))
            {
                var common=Ancestors(tips[0]);
                foreach(var tip in tips.Skip(1))common.IntersectWith(Ancestors(tip));
                var baseId=common.OrderByDescending(id=>levels[id]).ThenBy(id=>id,StringComparer.Ordinal).FirstOrDefault();
                if(baseId==null)return new(null,null,tips,true,0);
                chosen=nodes[baseId];
            }
            var included=chosen.Included.ToHashSet();
            decimal result=chosen.Value;
            int held=0;
            foreach(var (change,packet) in events.Values.Where(e=>e.Change.Axis==axis))
            {
                if(included.Contains(packet))continue;
                if(chosen.Through!=null && change.Occurred==null){held++;continue;}
                if(change.Occurred<=chosen.Through)continue;
                result+=change.Amount;
            }
            if(packets.Any(p=>p.Stream==axis))
            {
                // Subtract the projection as seen at calibration, including earlier versions
                // of subsequently corrected orders. A replay on another device has zero delta.
                var latestRows=SplitRows.Project(packets,axis);
                var covered=SplitRows.Project(packets.Where(p=>included.Contains(p.Id)),axis);
                result+=latestRows.Sum(x=>x.Amount)-covered.Sum(x=>x.Amount);
                held+=latestRows.Count(x=>x.Kind=="conflict");
            }
            return new(result<0?null:result,chosen.Through,tips,conflict || result<0,held);
        }
        return new(Axis("credit"),Axis("spend"));
    }
}
