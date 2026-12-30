using static Deck.Rules;
using static Deck.SyncFormat;
using static Deck.SyncValidation;
using System.Runtime.ExceptionServices;

namespace Deck;

internal sealed class SyncPull(Ledger ledger,ISyncStore store,string? restore)
{
    internal async Task<(int Downloaded,int Skipped)> Read(SyncIdentity owner,
        Dictionary<(string Device,string Lineage),CommitIndex> streams,CancellationToken cancel)
    {
        ExceptionDispatchInfo? failure=null;
        int downloaded=0,skipped=0;
        foreach(var (stream,head) in streams)
        {
            ledger.RequireScope(owner);
            cancel.ThrowIfCancellationRequested();
            try
            {
                if(await Import(owner,stream.Device,stream.Lineage,head,cancel))downloaded++;
                else skipped++;
            }
            catch(Exception error) when(error is InvalidDataException or FileNotFoundException or DirectoryNotFoundException)
            {
                // Each publisher has a separate atomic view. Continue reading unrelated ledgers,
                // but leave shared proposals pending until we have a complete view of their parents.
                failure??=ExceptionDispatchInfo.Capture(error);
            }
        }
        failure?.Throw();
        return (downloaded,skipped);
    }

    async Task<bool> Import(SyncIdentity owner,string device,string lineage,CommitIndex head,CancellationToken cancel)
    {
        var known=ledger.LastHead(owner,device,lineage);
        head.CheckHistory(known?.Sequence??0,known?.CommitId);
        if(known?.Sequence>head.Sequence)return false;
        var path=ManifestPath(device,lineage,head.Sequence,head.Id);
        var manifest=known?.CommitId==head.Id && !ledger.PriceIncomplete(known)?known:Decode<SyncManifest>(await store.ReadAsync(path,cancel));
        if(known?.CommitId!=head.Id || ledger.PriceIncomplete(known))
        {
            Manifest(manifest,owner.Space,path,ledger.Now);
            head.CheckParent(manifest,known);
            if(known!=null)
            {
                ValidateReplacement(known,manifest);
                if(known.CommitId==manifest.CommitId)
                    Require(Ledger.Pack(known)==Ledger.Pack(manifest with {Pricing=known.Pricing}),"旧清单发生变化");
            }
        }
        else Require(known.Sequence==head.Sequence,"重复使用的提交标识");
        var needed=ledger.NeededParts(owner,manifest,restore);
        if(known?.CommitId==manifest.CommitId && needed.Length==0 && !ledger.PriceIncomplete(known))return false;
        var staged=ledger.StagedParts(owner,manifest,needed);
        foreach(var file in needed)
        {
            ledger.RequireScope(owner);
            cancel.ThrowIfCancellationRequested();
            if(staged.Contains(file.Path))continue;
            var bytes=await store.ReadAsync(file.Path,cancel);
            Require(bytes.Length==file.Bytes,"同步分片长度不符");
            var part=Decode<MonthPart>(bytes);
            Part(part,manifest,file);
            ledger.StagePart(owner,manifest,file,part,cancel);
        }
        string? prices=null;
        if(manifest.Pricing is {} snapshot && snapshot.Id!=known?.Pricing?.Id)
        {
            try
            {
                var rows=new List<PriceLine>();
                int? offset=null;
                for(int i=0;i<snapshot.Bytes.Length;i++)
                {
                    ledger.RequireScope(owner);
                    var bytes=await store.ReadAsync(PricingPart.PathFor(device,lineage,snapshot.Id,i),cancel);
                    Require(bytes.Length==snapshot.Bytes[i],"计价快照长度不符");
                    var part=Decode<PricingPart>(bytes);
                    offset??=part.Offset;
                    Require(part.Space==owner.Space && part.Device==device && part.Lineage==lineage && part.Id==snapshot.Id &&
                        part.Page==i && part.Offset==offset && part.Rows is {Length:>0 and <=1500},"计价快照范围不符");
                    rows.AddRange(part.Rows);
                }
                prices=Ledger.Pack(PricingPart.Assemble(offset!.Value,rows));
            }
            catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException or InvalidDataException)
            {
                ledger.ApplyPeer(owner,manifest with {Pricing=known?.Pricing},needed,cancel,null,restore,true);
                if(restore!=null)return true;
                throw new InvalidDataException("钱包已接收，计价分片不完整，保留上次计价版本");
            }
        }
        ledger.ApplyPeer(owner,manifest,needed,cancel,prices,restore);
        return true;
    }

    static void ValidateReplacement(SyncManifest old,SyncManifest next)
    {
        Require(next.Schema>=old.Schema,"发布设备的同步格式已回退，请升级该设备");
        foreach(var wallet in next.Wallets)
        {
            var prior=old.Wallets.FirstOrDefault(w=>w.WalletId==wallet.WalletId);
            if(prior==null)continue;
            Require(prior.Mode==wallet.Mode && prior.PeriodId==wallet.PeriodId && prior.AccountRef==wallet.AccountRef &&
                prior.Cutoff==wallet.Cutoff && prior.Offset==wallet.Offset && prior.Unit==wallet.Unit &&
                (prior.Hint==null || wallet.Hint==null || prior.Hint==wallet.Hint),"已发布钱包的身份或期间发生变化");
        }
        if(old.Pricing is {} before && next.Pricing?.Id==before.Id)
            Require(before.UploadedAt==next.Pricing.UploadedAt && before.Bytes.SequenceEqual(next.Pricing.Bytes),"计价快照索引发生变化");
        var paths=next.Files.ToDictionary(f=>f.Path);
        var months=next.Files.Select(f=>(f.WalletId,f.Month)).ToHashSet();
        var wallets=next.Wallets.Select(w=>w.WalletId).ToHashSet();
        foreach(var file in old.Files)
        {
            Require(!wallets.Contains(file.WalletId) || months.Contains((file.WalletId,file.Month)),
                "共享钱包缺少已发布月份，请检查同步文件");
            Require(!paths.TryGetValue(file.Path,out var reused) || file==reused,"已发布的分片索引发生变化");
        }
    }
}
