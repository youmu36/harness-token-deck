using static Deck.Rules;
using static Deck.SyncFormat;
using static Deck.SyncValidation;

namespace Deck;

// Directory pages can arrive out of order. Keep compact IDs only, and read just the newest manifest.
internal sealed class CommitIndex
{
    readonly Dictionary<long,Guid> ids=[];
    internal long Sequence {get;private set;}
    internal string Id=>ids[Sequence].ToString("N");
    internal bool Forked {get;private set;}
    void Add(long sequence,string id)
    {
        var value=Guid.ParseExact(id,"N");
        if(!ids.TryAdd(sequence,value) && ids[sequence]!=value)Forked=true;
        if(sequence>Sequence)Sequence=sequence;
    }
    internal void CheckHistory(long known,string? head)
    {
        Require(!Forked && (!ids.TryGetValue(known,out var id) || id.ToString("N")==head),
            "检测到同一设备的两份提交，请核对设备身份");
    }
    internal void CheckParent(SyncManifest m,SyncManifest? known)
    {
        if(m.Sequence==1 || known?.CommitId==m.CommitId)return;
        var parent=ids.TryGetValue(m.Sequence-1,out var id)?id.ToString("N"):
            known?.Sequence==m.Sequence-1?known.CommitId:null;
        Require(parent==m.Parent,"提交父版本缺失或不匹配，保留上次完整结果");
    }

    internal static async Task<Dictionary<(string Device,string Lineage),CommitIndex>> Read(
        Ledger ledger,ISyncStore store,SyncIdentity owner,CancellationToken ct)
    {
        var streams=new Dictionary<(string Device,string Lineage),CommitIndex>();
        var cursors=new HashSet<string>();
        string? cursor=null;
        int count=0;
        do
        {
            ct.ThrowIfCancellationRequested();
            ledger.RequireScope(owner);
            var page=await store.ListAsync(Commits,cursor,ct);
            foreach(var entry in page.Items)
            {
                Require(++count<=100000 && entry.Size is >0 and <=MaxPart,"同步文件数量或大小异常");
                var (device,lineage,seq,id)=ParseName(entry.Name);
                var key=(device,lineage);
                if(!streams.TryGetValue(key,out var index))streams[key]=index=new();
                index.Add(seq,id);
            }
            cursor=page.Continuation;
            Require(cursor==null || cursors.Count<2000 && cursors.Add(cursor),"同步目录分页重复或超限");
        }while(cursor!=null);
        return streams;
    }
}
