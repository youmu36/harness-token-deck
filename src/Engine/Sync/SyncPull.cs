using static Deck.Rules;
using static Deck.SyncFormat;
using static Deck.SyncValidation;
using System.Runtime.ExceptionServices;

namespace Deck;

internal sealed class SyncPull(Ledger ledger,ISyncStore store)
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
        var manifest=known?.CommitId==head.Id?known:Decode<SyncManifest>(await store.ReadAsync(path,cancel));
        if(known?.CommitId!=head.Id)
        {
            Manifest(manifest,owner.Space,path,ledger.Now);
            head.CheckParent(manifest,known);
            if(known!=null)ValidateReplacement(known,manifest);
        }
        else Require(known.Sequence==head.Sequence,"重复使用的提交标识");
        var needed=ledger.NeededParts(owner,manifest);
        if(known?.CommitId==manifest.CommitId && needed.Length==0)return false;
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
        ledger.ApplyPeer(owner,manifest,needed,cancel);
        return true;
    }

    static void ValidateReplacement(SyncManifest old,SyncManifest next)
    {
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
