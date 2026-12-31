using static Deck.Rules;
using static Deck.SyncFormat;

namespace Deck;

public sealed partial class SyncCoordinator
{
    async Task<(int Count,HashSet<string> Failed)> PullBooks(SyncIdentity owner,CancellationToken ct)
    {
        var selected=restore??(ValidId(selection)?selection:null);
        var paths=new Dictionary<(string Wallet,string Stream),List<string>>();
        int count=0;
        foreach(var folder in new[]{BookMerge.Folder,"wallets-v6"})
        {
            string? cursor=null;
            var seen=new HashSet<string>();
            do
            {
                ledger.RequireScope(owner);
                var page=await store.ListAsync(folder,cursor,ct);
                foreach(var item in page.Items)
                {
                    Require(++count<=100000,"钱包目录过大");
                    var name=item.Name;
                    if(!name.EndsWith(".json",StringComparison.Ordinal))continue;
                    if(!CloudNames.Parse(folder,name,out var wallet,out var stream,out var id))continue;
                    if(selected!=null && wallet!=selected || ledger.HavePacket(owner,wallet,id))continue;
                    if(!paths.TryGetValue((wallet,stream),out var pending))paths[(wallet,stream)]=pending=[];
                    pending.Add(folder+"/"+name);
                }
                cursor=page.Continuation;
                Require(cursor==null || seen.Count<2000 && seen.Add(cursor),"钱包目录分页重复或超限");
            }while(cursor!=null);
        }
        var failed=new HashSet<string>();
        int received=0;
        foreach(var ((wallet,stream),files) in paths.OrderBy(x=>x.Key.Stream switch {"legacy"=>0,"open"=>1,_=>2}))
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
            catch(Exception ex) when(ex is InvalidDataException or IOException or OverflowException or HttpRequestException)
            {
                failed.Add(stream is "open" or "legacy"?wallet:wallet+":"+stream);
                if(restore==wallet && (stream is "open" or "legacy" || ledger.SupplierBook(wallet)==null))throw;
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
