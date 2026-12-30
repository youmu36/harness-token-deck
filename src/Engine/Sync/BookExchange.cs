using static Deck.Rules;
using static Deck.SyncFormat;

namespace Deck;

public sealed partial class SyncCoordinator
{
    async Task<(int Count,HashSet<string> Failed)> PullBooks(SyncIdentity owner,CancellationToken ct)
    {
        var selected=restore??(ValidId(selection)?selection:null);
        string? cursor=null;
        var seen=new HashSet<string>();
        var paths=new Dictionary<string,List<string>>();
        int count=0;
        do
        {
            ledger.RequireScope(owner);
            var page=await store.ListAsync(BookMerge.Folder,cursor,ct);
            foreach(var item in page.Items)
            {
                Require(++count<=100000,"钱包目录过大");
                var name=item.Name;
                if(name.Length!=70 || name[32]!='-' || !name.EndsWith(".json",StringComparison.Ordinal) ||
                    !ValidId(name[..32]) || !ValidId(name[33..65]))continue;
                var wallet=name[..32];
                if(selected!=null && wallet!=selected || ledger.HavePacket(owner,wallet,name[33..65]))continue;
                if(!paths.TryGetValue(wallet,out var pending))paths[wallet]=pending=[];
                pending.Add(BookMerge.Folder+"/"+name);
            }
            cursor=page.Continuation;
            Require(cursor==null || seen.Count<2000 && seen.Add(cursor),"钱包目录分页重复或超限");
        }while(cursor!=null);
        var failed=new HashSet<string>();
        int received=0;
        foreach(var (wallet,files) in paths)
        {
            try
            {
                var packets=new List<BookPacket>();
                foreach(var path in files)
                {
                    ct.ThrowIfCancellationRequested();
                    ledger.RequireScope(owner);
                    var packet=Decode<BookPacket>(await store.ReadAsync(path,ct));
                    BookMerge.Validate(packet,owner.Space,path,ledger.Now);
                    packets.Add(packet);
                }
                ledger.ReceiveBook(owner,wallet,packets.ToArray());
                received++;
            }
            catch(Exception ex) when(ex is InvalidDataException or IOException or OverflowException)
            {
                failed.Add(wallet);
                if(restore==wallet)throw;
            }
        }
        return (received,failed);
    }

    async Task<int> PublishBook(SyncIdentity owner,BookPacket packet,CancellationToken ct)
    {
        var path=BookMerge.PathFor(packet);
        BookMerge.Validate(packet,owner.Space,path,ledger.Now);
        var created=await PublishOnce(owner,path,Encode(packet),ct);
        ledger.ReceiveBook(owner,packet.Wallet.WalletId,[packet]);
        return created?1:0;
    }
}
