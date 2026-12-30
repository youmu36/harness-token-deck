using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    void SaveHead(SyncManifest m,string json)=>Run("""
        INSERT OR REPLACE INTO sync_heads VALUES($0,$1,$2,$3,$4,$5,$6)
        """,m.Space,m.Device,m.Lineage,m.Sequence,m.CommitId,m.GeneratedAt,json);

    internal PartRef[] NeededParts(SyncIdentity owner,SyncManifest m,string? restore=null)
    {
        lock(gate)
        {
            RequireScope(owner);
            var allowed=SyncLinks().Where(l=>!l.Modern).Select(x=>x.WalletId).ToHashSet();
            // Reading another device's published usage never authorizes publishing our own.
            if(restore!=null)allowed.Add(restore);
            allowed.Add("usage");
            allowed.Add("unassigned");
            var cache=Rows("""
                SELECT path FROM sync_cache WHERE space=$0 AND device=$1 AND lineage=$2
                """,owner.Space,m.Device,m.Lineage).Select(r=>(string)r[0]!).ToHashSet();
            return m.Files.Where(f=>allowed.Contains(f.WalletId) && !cache.Contains(f.Path)).ToArray();
        }
    }
    internal HashSet<string> StagedParts(SyncIdentity owner,SyncManifest m,PartRef[] required)
    {
        var needed=required.Select(x=>x.Path).ToHashSet();
        var staged=new HashSet<string>();
        Write(()=>
        {
            RequireScope(owner);
            foreach(var row in Rows("""
                SELECT DISTINCT path FROM sync_inbox WHERE space=$0 AND device=$1 AND lineage=$2
                """,m.Space,m.Device,m.Lineage))
            {
                var path=(string)row[0]!;
                if(needed.Contains(path))staged.Add(path);
                else Run("DELETE FROM sync_inbox WHERE space=$0 AND device=$1 AND lineage=$2 AND path=$3",
                    m.Space,m.Device,m.Lineage,path);
            }
        });
        return staged;
    }

    // Freeze one validated part on disk. No network or JSON encoding inside the write transaction.
    internal void StagePart(SyncIdentity owner,SyncManifest m,PartRef file,MonthPart part,CancellationToken cancel)
    {
        var data=part.Days.Select(d=>(Day:d,Json:Pack(d))).ToArray();
        Write(()=>
        {
            RequireScope(owner);
            foreach(var (d,json) in data)
            {
                cancel.ThrowIfCancellationRequested();
                Run("INSERT INTO sync_inbox VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9)",
                    m.Space,m.Device,m.Lineage,file.Path,d.WalletId,d.PeriodId,d.Day,d.Stream,d.Revision,json);
            }
        });
    }

    internal bool PriceIncomplete(SyncManifest m)
    {
        lock(gate)return One("SELECT 1 FROM config WHERE k=$0","missing:"+PricingKey(m))!=null;
    }
    internal void ApplyPeer(SyncIdentity owner,SyncManifest m,PartRef[] changes,CancellationToken cancel,string? prices=null,string? restore=null,bool missingPrice=false)
    {
        Require(owner.Device!=m.Device,"不能导入本机提交");
        var header=Pack(m);
        var states=m.Wallets.Select(w=>(Wallet:w,Data:Pack(w))).ToArray();
        Write(()=>
        {
            RequireScope(owner);
            var old=LastHead(owner,m.Device,m.Lineage);
            if(old!=null && old.Sequence>m.Sequence)return;
            Require(old==null || old.Sequence!=m.Sequence || old.CommitId==m.CommitId,"同世代存在并发发布，请复核设备");
            var links=SyncLinks().Where(l=>!l.Modern).ToDictionary(l=>l.WalletId);
            var prefix=new object?[]{m.Space,m.Device,m.Lineage};
            var staged=Rows("SELECT DISTINCT path FROM sync_inbox WHERE space=$0 AND device=$1 AND lineage=$2",prefix)
                .Select(r=>(string)r[0]!).ToHashSet();
            Require(NeededParts(owner,m,restore).SequenceEqual(changes) && staged.SetEquals(changes.Select(f=>f.Path)),
                "分片不完整，保留上一版");
            var withdrawn=(old?.Wallets??[]).Select(x=>x.WalletId).Except(m.Wallets.Select(x=>x.WalletId)).ToHashSet();
            foreach(var id in withdrawn)
                Run("DELETE FROM sync_peer_day WHERE space=$0 AND device=$1 AND lineage=$2 AND wallet=$3",[..prefix,id]);
            Run("DELETE FROM sync_peer_state WHERE space=$0 AND device=$1 AND lineage=$2",prefix);
            foreach(var (state,data) in states)
            {
                cancel.ThrowIfCancellationRequested();
                Run("INSERT INTO sync_peer_state VALUES($0,$1,$2,$3,$4)",[..prefix,state.WalletId,data]);
                if(!links.TryGetValue(state.WalletId,out var link))continue;
                Require(link.PeriodId==state.PeriodId && link.Unit==state.Unit && link.AccountRef==state.AccountRef &&
                    link.Mode==state.Mode && link.Offset==state.Offset && link.Cutoff==state.Cutoff &&
                    (state.Hint==null || CurrentHint(link.Provider) is not {} hint || hint==state.Hint),"钱包关联或账务偏移发生冲突");
                var known=SharedValues(state.WalletId).ToDictionary(v=>v.Id);
                var additions=new List<SharedValue>();
                foreach(var value in state.Values)
                {
                    if(known.TryGetValue(value.Id,out var existing))
                        Require(existing.Field==value.Field && existing.Amount==value.Amount && existing.Through==value.Through &&
                            existing.Target==value.Target && existing.Parents.SequenceEqual(value.Parents),"同一共享版本内容已改变");
                    else {known.Add(value.Id,value);additions.Add(value);}
                }
                if(additions.Count>0)
                {
                    Require(known.Count<=4096,"合并后的历史版本过多，保留上一版");
                    SharedMerge.Validate(state with {Values=known.Values.ToArray()});
                    foreach(var value in additions)StoreShared(state.WalletId,value);
                }
            }
            cancel.ThrowIfCancellationRequested();
            Require(One("""
                SELECT 1 FROM sync_inbox i JOIN sync_peer_day d USING(space,device,lineage,wallet,period,day,stream)
                WHERE i.space=$0 AND i.device=$1 AND i.lineage=$2 AND
                    (i.revision<d.revision OR i.revision=d.revision AND i.data<>d.data) LIMIT 1
                """,prefix)==null,"日数据倒退或同一修订内容不一致");
            // A v2 upload replaces the complete month (or all its day segments), including rows
            // that disappeared on reclassification. Keep only explicitly indexed cached paths.
            var paths=m.Files.Select(f=>f.Path).ToHashSet();
            foreach(var r in Rows("SELECT path FROM sync_cache WHERE space=$0 AND device=$1 AND lineage=$2",prefix))
                if(!paths.Contains((string)r[0]!))
                    Run("DELETE FROM sync_cache WHERE space=$0 AND device=$1 AND lineage=$2 AND path=$3",[..prefix,r[0]]);
            var reused=m.Files.Where(f=>!staged.Contains(f.Path)).Select(f=>(f.WalletId,f.Month)).ToHashSet();
            foreach(var month in changes.DistinctBy(f=>(f.WalletId,f.Month)))
            {
                if(reused.Contains((month.WalletId,month.Month)))continue;
                Run("""
                    DELETE FROM sync_peer_day WHERE space=$0 AND device=$1 AND lineage=$2
                    AND wallet=$3 AND day BETWEEN $4||'-01' AND $4||'-31'
                    """,[..prefix,month.WalletId,month.Month]);
            }
            Run("""
                INSERT OR REPLACE INTO sync_peer_day
                SELECT space,device,lineage,wallet,period,day,stream,revision,data FROM sync_inbox
                WHERE space=$0 AND device=$1 AND lineage=$2;
                DELETE FROM sync_inbox WHERE space=$0 AND device=$1 AND lineage=$2;
                """,prefix);
            foreach(var file in changes)
            {
                cancel.ThrowIfCancellationRequested();
                Run("INSERT OR REPLACE INTO sync_cache VALUES($0,$1,$2,$3,$4,$5)",[..prefix,file.WalletId,file.Slot,file.Path]);
            }
            if(missingPrice)Put("missing:"+PricingKey(m),true);
            else Run("DELETE FROM config WHERE k=$0","missing:"+PricingKey(m));
            if(prices!=null)Run("INSERT OR REPLACE INTO config VALUES($0,$1)",PricingKey(m),prices);
            if(m.Pricing==null)Run("DELETE FROM config WHERE k=$0",PricingKey(m));
            if(old?.CommitId!=m.CommitId || changes.Length>0){remoteViews.Clear();reportDays.Clear();}
            SaveHead(m,header);
            foreach(var link in links.Values.Where(l=>withdrawn.Contains(l.WalletId) || m.Wallets.Any(w=>w.WalletId==l.WalletId)))
                RefreshWalletCopy(link,withdrawn.Contains(link.WalletId) || old?.Alias!=m.Alias || changes.Any(f=>f.WalletId==link.WalletId),cancel);
        });
    }
}
