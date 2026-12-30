using static Deck.Rules;
using static Deck.SyncFormat;
using static Deck.SyncValidation;

namespace Deck;

public sealed class SyncDeferredException():Exception("等待分支冻结及采集结算");
internal sealed record FrozenCommit(SyncManifest Manifest,SyncDirty[] Dirty);
public sealed partial class Ledger
{
    internal void RequireScope(SyncIdentity owner)
    {
        lock(gate)
        {
            var current=Identity;
            Require(current?.Space==owner.Space && current.Scope==owner.Scope && current.Device==owner.Device &&
                current.Lineage==owner.Lineage,"同步账户或范围已改变，已停止");
        }
    }
    internal void PrepareShared(SyncIdentity owner)
    {
        Write(()=>
        {
            RequireScope(owner);
            if(One("SELECT 1 FROM sync_dirty WHERE space=$0 AND month='state' LIMIT 1",owner.Space)!=null)
                foreach(var link in SyncLinks().Where(l=>!l.Modern))
                {
                    CaptureFields(link);
                    RefreshWalletCopy(link,false);
                }
        });
    }
    internal FrozenCommit? Outbox(SyncIdentity owner)
    {
        lock(gate)
        {
            RequireScope(owner);
            var row=Rows("SELECT manifest,dirty FROM sync_outbox WHERE space=$0 AND scope=$1",owner.Space,owner.Scope).SingleOrDefault();
            return row==null?null:new(Unpack<SyncManifest>(row[0]),Unpack<SyncDirty[]>(row[1]));
        }
    }
    internal SyncManifest? LastHead(SyncIdentity owner,string device,string lineage)
    {
        lock(gate)return One("SELECT manifest FROM sync_heads WHERE space=$0 AND device=$1 AND lineage=$2",
            owner.Space,device,lineage) is string json?Unpack<SyncManifest>(json):null;
    }
    internal FrozenCommit? FreezeSync(SyncIdentity owner,CancellationToken ct,bool periodic=false,CloudAction? action=null)
    {
        if(periodic && !ReadyForPeriodicSync())throw new SyncDeferredException();
        if(Outbox(owner) is {} old)return old;
        var previous=LastHead(owner,owner.Device,owner.Lineage);
        if(previous is {Schema:<3} && (owner.Settings.DailyUsage || owner.Settings.Unassigned))
            Write(()=>
            {
                RequireScope(owner);
                if(owner.Settings.DailyUsage)MarkAll(UsageLink());
                if(owner.Settings.Unassigned)MarkAll(UnassignedLink());
            });
        SyncDirty[] dirty,allDirty;
        SyncLink[] links;
        CloudWallet[] states;
        lock(gate)
        {
            RequireScope(owner);
            Require(One("SELECT 1 FROM dirty UNION ALL SELECT 1 FROM staged LIMIT 1")==null,
                "用量仍在发布，已保留同步待办");
            allDirty=PendingSync();
            dirty=action==null?allDirty:allDirty.Where(r=>r.WalletId==action.Category &&
                r.Month==(action.Category=="prices"?"state":action.Month)).ToArray();
            if(dirty.Length==0)return null;
            links=SyncLinks().Where(l=>!l.Modern && !NeedsMappingReview(l.WalletId) && !Period(l.Provider).Replica).ToArray();
            var withheld=SyncLinks().Where(l=>!l.Modern && NeedsMappingReview(l.WalletId)).Select(l=>l.WalletId).ToHashSet();
            dirty=dirty.Where(d=>!withheld.Contains(d.WalletId)).ToArray();
            if(dirty.Length==0)return null;
            states=action==null?links.Select(ExportWallet).ToArray():previous!.Wallets;
        }
        // A paused local publisher remains part of the backup. Only reference already acknowledged
        // objects. Never regenerate an unlinked wallet or include any edits made after pausing.
        lock(gate)
        {
            RequireScope(owner);
            var archived=(previous?.Wallets??[]).Where(w=>NeedsMappingReview(w.WalletId) || SyncLinks().Any(l=>l.Modern && l.WalletId==w.WalletId) || w.Mode=="local" && !links.Any(l=>l.WalletId==w.WalletId) &&
                One("SELECT 1 FROM config WHERE k=$0",RetainedKey(owner.Space,w.WalletId))!=null);
            if(action==null)states=[..states,..archived];
        }
        var files=(previous?.Files??[]).Where(f=>action!=null || states.Any(l=>l.WalletId==f.WalletId) ||
            f.WalletId=="unassigned" && owner.Settings.Unassigned ||
            f.WalletId=="usage" && owner.Settings.DailyUsage).ToDictionary(x=>(x.WalletId,x.Slot));
        var commit=Id();
        var schema=Math.Max(3,previous?.Schema??0);
        // Freeze each bounded part outside the ledger lock. A concurrent edit invalidates this capture.
        foreach(var item in dirty.Where(r=>r.Month!="state"))
        {
            ct.ThrowIfCancellationRequested();
            var part=ExportMonth(item.WalletId,item.Month,ct);
            schema=Math.Max(schema,part.Schema);
            foreach(var file in files.Values.Where(f=>f.WalletId==item.WalletId && f.Month==item.Month).ToArray())
                files.Remove((file.WalletId,file.Slot));
            foreach(var (file,data) in SplitMonth(part,item.Revision,commit))
            {
                ct.ThrowIfCancellationRequested();
                files[(item.WalletId,file.Slot)]=file;
                Write(()=>
                {
                    RequireScope(owner);
                    Run("INSERT OR REPLACE INTO sync_part VALUES($0,$1,$2)",owner.Space,file.Path,data);
                });
            }
        }
        var pricing=owner.Settings.Pricing || action is {Category:not "prices"}?previous?.Pricing:null;
        if((action==null || action.Category=="prices") && owner.Settings.Pricing && (pricing==null || dirty.Any(d=>d.WalletId=="prices")))
            pricing=FreezePrices(owner,SyncLinks(),commit,ct);
        var manifest=new SyncManifest(schema,owner.Space,owner.Device,owner.Lineage,owner.Sequence+1,commit,
            owner.Head,Now,owner.Settings.Alias,files.Values.OrderBy(f=>f.Path,StringComparer.Ordinal).ToArray(),states,pricing);
        Manifest(manifest,owner.Space,ManifestPath(manifest),Now);
        _=Encode(manifest);
        var json=Pack(manifest);
        var captured=Pack(dirty);
        Write(()=>
        {
            RequireScope(owner);
            if(periodic && !ReadyForPeriodicSync())throw new SyncDeferredException();
            Require(PendingSync().SequenceEqual(allDirty) && SyncOwner().Sequence==owner.Sequence &&
                One("SELECT 1 FROM dirty UNION ALL SELECT 1 FROM staged LIMIT 1")==null,"同步期间账目有新变动，请重新同步");
            if(action==null)StageExportDates(owner,commit);
            Run("INSERT INTO sync_outbox VALUES($0,$1,$2,$3,$4)",owner.Space,owner.Scope,commit,json,captured);
        });
        return new(manifest,dirty);
    }

    internal byte[] FrozenPart(SyncIdentity owner,string path)
    {
        lock(gate)
        {
            RequireScope(owner);
            return (byte[]?)One("SELECT data FROM sync_part WHERE space=$0 AND name=$1",owner.Space,path)
                ??throw new InvalidDataException("本机同步分片缺失");
        }
    }

    internal void Acknowledge(SyncIdentity owner,FrozenCommit frozen)
    {
        var m=frozen.Manifest;
        var json=Pack(m);
        Write(()=>
        {
            RequireScope(owner);
            Require(Run("DELETE FROM sync_outbox WHERE space=$0 AND commitId=$1",owner.Space,m.CommitId)==1,"本机提交已失效");
            ConfirmPublication(m,json);
            foreach(var row in frozen.Dirty)
                Run("DELETE FROM sync_dirty WHERE space=$0 AND revision=$1",owner.Space,row.Revision);
            Run("DELETE FROM sync_part WHERE space=$0",owner.Space);
        });
    }
    internal void MarkSyncSuccess(SyncIdentity owner)=>Write(()=>
    {
        RequireScope(owner);
        Run("UPDATE sync_identity SET lastSuccess=$0 WHERE space=$1",Now,owner.Space);
    });
    internal void DropOrphanParts(SyncIdentity owner)=>Write(()=>
    {
        RequireScope(owner);
        Run("DELETE FROM sync_part WHERE space=$0 AND NOT EXISTS(SELECT 1 FROM sync_outbox WHERE space=$0)",owner.Space);
    });
}
