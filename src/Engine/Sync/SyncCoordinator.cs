using static Deck.Rules;
using static Deck.SyncFormat;
using static Deck.SyncValidation;

namespace Deck;

public sealed partial class SyncCoordinator(Ledger ledger,ISyncStore store,SyncIdentity? authorized=null,bool periodic=false,string? restore=null,string? management=null,string? selection=null,string? preview=null,string? actionId=null)
{
    readonly object gate=new();
    Task<SyncResult>? running;
    bool reading;

    public Task<SyncResult> RunAsync(CancellationToken cancel=default,bool pullOnly=false)
    {
        lock(gate)
        {
            if(running is {IsCompleted:false})
            {
                Require(reading==pullOnly,"同步方向不同，请等待当前任务完成或取消");
                return running;
            }
            reading=pullOnly;
            return running=Task.Run(()=>Execute(cancel,pullOnly),cancel);
        }
    }

    async Task<SyncResult> Execute(CancellationToken cancel,bool pullOnly)
    {
        var owner=ledger.Identity??throw new InvalidDataException("尚未连接云同步");
        if(authorized!=null)ledger.RequireScope(authorized);
        Require(restore==null || pullOnly && ValidId(restore),"恢复钱包只能拉取");
        var commits=await CommitIndex.Read(ledger,store,owner,cancel);
        commits.Remove((owner.Device,owner.Lineage),out var local);
        string? issue=null;
        if(!pullOnly)owner=await CheckLocal(owner,local,cancel);
        else
        {
            try
            {
                local?.CheckHistory(owner.Sequence,owner.Head);
                if(local==null && owner.Sequence>0 || local!=null && local.Sequence<owner.Sequence)
                    issue="本机发布链不完整，已仅拉取其他来源，暂停写入";
                else if(ledger.WithdrawnCommit(owner)!=null && local!=null)
                    owner=await CheckLocal(owner,local,cancel);
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException){issue="本机提交待核对，仅拉取其他来源";}
        }
        CloudAction? action=null;
        if(actionId!=null)
        {
            Require(!pullOnly && preview==null && management==null && !periodic);
            var localIndex=local;
            Require(localIndex?.Sequence==owner.Sequence && localIndex.Id==owner.Head && !localIndex.Forked,
                "云端提交已变化，请重新预览");
            var prepared=ledger.StartAction(owner,actionId);
            owner=prepared.Owner;
            action=prepared.Action;
            if(action.Operation=="clean")
            {
                var cleaned=await CleanupParts(owner,prepared.Files,cancel);
                return new(0,0,0,0,ledger.SyncStatus().Pending,owner.LastSuccess,
                    owner.Settings.Transport=="folder"?$"已提交 {cleaned} 项清理到本机 OneDrive 目录":$"已处理 {cleaned} 个孤立分片");
            }
        }
        var deferred=periodic && !ledger.ReadyForPeriodicSync();
        if(deferred && !ledger.SyncLinks().Any(l=>l.Modern))throw new SyncDeferredException();
        var (received,failed)=await PullBooks(owner,cancel);
        ledger.RequireScope(owner);
        if(preview!=null)ledger.CheckPlan(preview,selection);
        if(management!=null)
        {
            Require(!pullOnly);
            var selected=ledger.ConfirmSupplier(owner,management);
            Require(selected.All(p=>!failed.Contains(p.Wallet.WalletId) && !failed.Contains(p.Wallet.WalletId+":"+p.Stream)),
                "选中项目未完整下载，请先核对");
            int writes=0;
            foreach(var p in selected)
                if(!ledger.HavePacket(owner,p.Wallet.WalletId,p.Id))writes+=await PublishBook(owner,p,cancel);
            ledger.MarkSyncSuccess(owner);
            return new(writes,received,0,0,ledger.SyncStatus().Pending,ledger.Now,null);
        }
        int uploaded=0;
        if(!pullOnly && selection!="reports" && action==null)
        {
            foreach(var link in ledger.SyncLinks().Where(l=>l.Modern && !failed.Contains(l.WalletId) &&
                (selection==null || selection=="wallets" || selection==l.WalletId)))
            {
                if(link.Split)
                {
                    foreach(var stream in new[]{"open","credit","spend","balance"})
                    {
                        if(failed.Contains(link.WalletId+":"+stream))continue;
                        try
                        {
                            while(ledger.FreezeSplit(owner,link,stream) is {} page)
                            {
                                uploaded+=await PublishBook(owner,page,cancel);
                                if(stream is "open" or "balance" || page.Rows!.Length<1500)break;
                            }
                        }
                        catch(Exception ex) when(ex is InvalidDataException or IOException or OverflowException or HttpRequestException)
                        {
                            failed.Add(link.WalletId+":"+stream);
                            if(stream=="open")break;
                        }
                    }
                    continue;
                }
                try
                {
                    if(ledger.FreezeBook(owner,link) is {} packet)uploaded+=await PublishBook(owner,packet,cancel);
                }
                catch(Exception ex) when(ex is InvalidDataException or IOException or OverflowException)
                {
                    failed.Add(link.WalletId);
                }
            }
        }
        if(failed.Count>0)issue=$"{failed.Count} 个钱包同步项目待核对，已保留最近完整快照";
        if(selection!=null && selection!="reports" || restore!=null && (ledger.SupplierBook(restore)!=null ||
            ledger.SyncLinks().Any(l=>l.Modern && l.WalletId==restore)))
        {
            ledger.MarkSyncSuccess(owner);
            return new(uploaded,received,0,failed.Count,ledger.SyncStatus().Pending,ledger.Now,issue);
        }
        if(deferred)throw new SyncDeferredException();
        if(!pullOnly)ledger.Summarize(cancel);
        ledger.RequireScope(owner);
        if(!pullOnly)ledger.DropOrphanParts(owner);
        // Capture offline proposals before importing the peers they have not seen yet.
        if(!pullOnly)ledger.PrepareShared(owner);
        var (downloaded,skipped)=await new SyncPull(ledger,store,restore).Read(owner,commits,cancel);
        if(!pullOnly)ledger.RepairOpenings(owner);
        var frozen=pullOnly?null:ledger.FreezeSync(owner,cancel,periodic,action);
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
        if(frozen!=null)
        {
            var m=frozen.Manifest;
            if(store is ICloudIndex && (m.Files.Length>0 || m.Pricing!=null))
            {
                try
                {
                    var (indexPath,contents)=CloudNames.Index(m);
                    await PublishOnce(owner,indexPath,contents,cancel);
                }
                catch(Exception ex) when(ex is InvalidDataException or IOException or HttpRequestException)
                {issue="账目已同步，导出索引写入失败";}
            }
        }
        var status=ledger.SyncStatus();
        return new(uploaded,downloaded+received,skipped,ledger.SyncConflicts().Length,status.Pending,status.Identity!.LastSuccess,issue);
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
