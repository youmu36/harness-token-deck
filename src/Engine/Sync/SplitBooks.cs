using static Deck.Rules;
using static Deck.SyncFormat;

namespace Deck;

public sealed record BookOpening(string Mode,decimal Credit=0,decimal Spend=0);

public sealed partial class Ledger
{
    sealed record SplitPosition(long Start,long Cursor,BookAmounts? Opening=null);
    sealed record SplitFlight(BookPacket Packet,string PositionKey,SplitPosition Next);
    static string SplitKey(string space,SyncLink l,string stream)=>$"split:{space}:{l.WalletId}:{l.LocalPeriod}:{stream}";
    static string Sending(string space,string wallet,string stream)=>$"send:{space}:{wallet}:{stream}";

    long RowHead(string period,string axis)=>(long?)One(
        $"SELECT max(seq) FROM {EntryTable(axis)} WHERE period=$0",period)??0;

    void StartSplit(SyncLink link,BookAmounts? opening)
    {
        foreach(var stream in new[]{"open","credit","spend","balance"})
        {
            var key=SplitKey(syncSpace!,link,stream);
            if(One("SELECT 1 FROM config WHERE k=$0",key)!=null)continue;
            var head=stream is "credit" or "spend"?RowHead(link.LocalPeriod,stream):0;
            Put(key,new SplitPosition(Math.Max(Now,link.Cutoff??0),head,stream=="open"?opening:null));
        }
    }

    bool SplitPending(SyncLink link,string stream)
    {
        if(One("SELECT 1 FROM config WHERE k=$0",Sending(syncSpace!,link.WalletId,stream))!=null)return true;
        var pos=Config<SplitPosition>(SplitKey(syncSpace!,link,stream));
        if(stream=="open")return pos.Opening!=null;
        if(stream=="balance")return Period(link.Provider) is {Remote:true,Replica:false,Data.Last:{} last} &&
            last.At>pos.Cursor && last.At>=link.Cutoff && (pos.Cursor==0 ||
            One("SELECT v FROM config WHERE k=$0","sent-balance:"+BookKey(link)) is not string v ||
            Unpack<decimal>(v)!=last.Balance);
        return One($"SELECT 1 FROM {EntryTable(stream)} WHERE period=$0 AND seq>$1 AND (at>$2 OR (at>$3 AND json_extract(data,'$.shared')=1)) LIMIT 1",
            link.LocalPeriod,pos.Cursor,pos.Start,link.Cutoff)!=null;
    }

    BookPacket SplitPacket(CloudWallet wallet,BookPacket[] history,string stream,BookTarget[] targets,BookRow[] rows)
    {
        var owner=SyncOwner();
        var last=history.Where(p=>p.Device==owner.Device && p.Lineage==owner.Lineage && p.Stream==stream).MaxBy(p=>p.Sequence);
        return new(6,owner.Space,wallet,owner.Device,owner.Lineage,(last?.Sequence??0)+1,Id(),last?.Id,Now,targets,[],stream,rows);
    }

    internal BookPacket? FreezeSplit(SyncIdentity owner,SyncLink link,string stream)
    {
        BookPacket? result=null;
        Write(()=>
        {
            RequireScope(owner);
            var send=Sending(owner.Space,link.WalletId,stream);
            var key=SplitKey(owner.Space,link,stream);
            if(One("SELECT v FROM config WHERE k=$0",send) is string json)
            {
                var existing=Unpack<SplitFlight>(json);
                Require(existing.PositionKey==key,"原期间仍有待核对的提交");
                result=existing.Packet;
                return;
            }
            if(!SplitPending(link,stream))return;
            var pos=Config<SplitPosition>(key);
            var history=Packets(link.WalletId);
            var period=Period(link.Provider);
            var reading=stream=="balance"?period.Data.Last:null;
            var wallet=new CloudWallet(link.WalletId,link.PeriodId,link.Alias,link.Mode,link.Unit,link.Offset,link.AccountRef,
                link.Cutoff!.Value,reading?.At??0,reading?.Balance,null,false,false,[],
                Hint:owner.Settings.MatchAccounts?CurrentHint(link.Provider):null);
            var next=pos;
            BookTarget[] targets=[];
            BookRow[] rows=[];
            if(stream=="open")
            {
                Require(history.Length==0,"初始版本已存在");
                var initial=pos.Opening!;
                targets=[
                    new("credit",0,initial.Credit,null,[],[],"initial"),
                    new("spend",0,initial.Spend,null,[],[],"initial")];
                next=pos with {Opening=null};
            }
            else if(stream=="balance")next=pos with {Cursor=reading!.At};
            else
            {
                // A frozen cursor covers exactly this bounded page. New changes during upload
                // get a higher sequence even if they replace a row in this page.
                var page=Rows($"SELECT seq,data FROM {EntryTable(stream)} WHERE period=$0 AND seq>$1 AND (at>$2 OR (at>$3 AND json_extract(data,'$.shared')=1)) ORDER BY seq LIMIT 1500",
                    link.LocalPeriod,pos.Cursor,pos.Start,link.Cutoff);
                if(page.Count==0)return;
                rows=page.Select(x=>Unpack<BookRow>(x[1])).Select(row=>row with {
                    Owner=row.Owner??(row.From==null?owner.Settings.Alias:null)
                }).ToArray();
                next=pos with {Cursor=(long)page[^1][0]!};
            }
            var packet=SplitPacket(wallet,history,stream,targets,rows);
            BookMerge.Validate(packet,owner.Space,BookMerge.PathFor(packet),Now);
            _=BookMerge.Resolve([..history,packet]);
            _=Encode(packet);
            Put(send,new SplitFlight(packet,key,next));
            result=packet;
        });
        return result;
    }

    void AckSplit(SyncIdentity owner,BookPacket packet,SyncLink? link)
    {
        var key=Sending(owner.Space,packet.Wallet.WalletId,packet.Stream!);
        if(One("SELECT v FROM config WHERE k=$0",key) is not string data)return;
        var frozen=Unpack<SplitFlight>(data);
        if(packet.Id!=frozen.Packet.Id)return;
        Require(Pack(packet)==Pack(frozen.Packet),"回执与冻结版本不符");
        Put(frozen.PositionKey,frozen.Next);
        if(packet.Wallet.Balance is {} value && link!=null)Put("sent-balance:"+BookKey(link),value);
        Run("DELETE FROM config WHERE k=$0",key);
    }
}
