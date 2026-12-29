using static Deck.Rules;
using static Deck.SyncFormat;
using static Deck.SyncValidation;

namespace Deck;

public sealed class SyncCoordinator(Ledger ledger,ISyncStore store,SyncIdentity? authorized=null,bool periodic=false,string? restore=null)
{
    readonly object gate=new();
    Task<SyncResult>? running;

    public Task<SyncResult> RunAsync(CancellationToken cancel=default,bool pullOnly=false)
    {
        lock(gate)
        {
            if(running is {IsCompleted:false})return running;
            return running=Task.Run(()=>Execute(cancel,pullOnly),cancel);
        }
    }

    async Task<SyncResult> Execute(CancellationToken cancel,bool pullOnly)
    {
        var owner=ledger.Identity??throw new InvalidDataException("尚未连接云同步");
        if(authorized!=null)ledger.RequireScope(authorized);
        Require(restore==null || pullOnly && ValidId(restore),"恢复钱包只能拉取");
        if(periodic && !ledger.ReadyForPeriodicSync())throw new SyncDeferredException();
        if(!pullOnly)ledger.Summarize(cancel);
        ledger.RequireScope(owner);
        ledger.DropOrphanParts(owner);
        // Capture offline proposals before importing the peers they have not seen yet.
        ledger.PrepareShared(owner);
        var commits=await CommitIndex.Read(ledger,store,owner,cancel);
        commits.Remove((owner.Device,owner.Lineage),out var local);
        owner=await CheckLocal(owner,local,cancel);
        var (downloaded,skipped)=await new SyncPull(ledger,store,restore).Read(owner,commits,cancel);
        if(!pullOnly)ledger.RepairOpenings(owner);
        int uploaded=0;
        var frozen=pullOnly?null:ledger.FreezeSync(owner,cancel,periodic);
        if(frozen!=null && frozen.Manifest.CommitId==local?.Id)
        {
            // Recovery after a lost acknowledgement only needs the already visible manifest.
            var path=ManifestPath(frozen.Manifest);
            var bytes=await store.ReadAsync(path,cancel);
            Require(MatchesManifest(bytes,frozen.Manifest),"已发布清单与本机待确认版本不一致");
            ledger.Acknowledge(owner,frozen);
        }
        else if(frozen!=null)
        {
            var m=frozen.Manifest;
            foreach(var file in m.Files.Where(f=>f.Path.EndsWith(m.CommitId+".json",StringComparison.Ordinal)))
            {
                var bytes=ledger.FrozenPart(owner,file.Path);
                Require(bytes.Length==file.Bytes,"本机冻结分片不完整");
                Part(Decode<MonthPart>(bytes),m,file);
                if(await PublishOnce(owner,file.Path,bytes,cancel))uploaded++;
            }
            if(m.Pricing is {} prices && prices.Id==m.CommitId)
                for(int i=0;i<prices.Bytes.Length;i++)
                {
                    var path=PricingPart.PathFor(m.Device,m.Lineage,prices.Id,i);
                    var bytes=ledger.FrozenPart(owner,path);
                    Require(bytes.Length==prices.Bytes[i],"本机计价快照不完整");
                    if(await PublishOnce(owner,path,bytes,cancel))uploaded++;
                }
            if(await PublishOnce(owner,ManifestPath(m),Encode(m),cancel))uploaded++;
            ledger.Acknowledge(owner,frozen);
        }
        else ledger.MarkSyncSuccess(owner);
        var status=ledger.SyncStatus();
        return new(uploaded,downloaded,skipped,ledger.SyncConflicts().Length,status.Pending,status.Identity!.LastSuccess,null);
    }

    async Task<SyncIdentity> CheckLocal(SyncIdentity owner,CommitIndex? head,CancellationToken ct)
    {
        head?.CheckHistory(owner.Sequence,owner.Head);
        Require(owner.Sequence==0 || head?.Sequence>=owner.Sequence,
            "未找到本机上次发布的清单，请等待 OneDrive 同步完成或恢复原目录");
        var withdrawn=ledger.WithdrawnCommit(owner);
        if(head!=null && head.Sequence>owner.Sequence)
        {
            var expected=withdrawn??ledger.Outbox(owner)?.Manifest.CommitId;
            Require(head.Sequence==owner.Sequence+1 && head.Id==expected,"此账本世代已在别处发布，请先接管或创建新设备");
        }
        if(withdrawn==null)return owner;
        var path=ManifestPath(owner.Device,owner.Lineage,owner.Sequence+1,withdrawn);
        SyncManifest? found=null;
        try
        {
            found=Decode<SyncManifest>(await store.ReadAsync(path,ct));
            Manifest(found,owner.Space,path,ledger.Now);
        }
        catch(FileNotFoundException) when(head==null || head.Sequence<=owner.Sequence){ }
        catch(DirectoryNotFoundException) when(head==null && owner.Sequence==0){ }
        return ledger.ReconcilePublication(owner,withdrawn,found);
    }

    async Task<bool> PublishOnce(SyncIdentity owner,string name,byte[] bytes,CancellationToken cancel)
    {
        ledger.RequireScope(owner);
        cancel.ThrowIfCancellationRequested();
        try{await store.CreateAsync(name,bytes,cancel);return true;}
        catch(SyncCollisionException)
        {
            var existing=await store.ReadAsync(name,cancel);
            Require(existing.AsSpan().SequenceEqual(bytes),"同名同步文件的内容不同，已停止发布");
            return false;
        }
    }
}
