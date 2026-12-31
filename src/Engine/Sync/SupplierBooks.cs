using static Deck.Rules;
using static Deck.SyncFormat;

namespace Deck;

public sealed record SupplierEdit(string WalletId,decimal? Credit,decimal? Spend);
public sealed record SupplierPreview(string Id,long Expires,BookTotals Before,BookTotals After,int Pending);

public sealed partial class Ledger
{
    sealed record Position(long Seq,BookAmounts? Initial,bool Migration,BookDay[]? Days=null);
    sealed record BookDraft(SupplierPreview Preview,SyncIdentity Owner,BookPacket Packet,string[] Versions,BookPacket? Second=null);
    readonly Dictionary<string,BookDraft> bookDrafts=[];
    string BookKey(SyncLink l)=>$"sync:book:{syncSpace}:{l.WalletId}:{l.LocalPeriod}";
    string FlightKey(string wallet)=>$"sync:flight:{syncSpace}:{wallet}";
    sealed record Flight(BookPacket Packet,Position Next,string Period);
    BookPacket[] Packets(string wallet)=>Rows("SELECT data FROM book_file WHERE space=$0 AND wallet=$1 ORDER BY id",syncSpace,wallet)
        .Select(r=>Unpack<BookPacket>(r[0])).ToArray();
    internal bool HavePacket(SyncIdentity owner,string wallet,string id)
    {
        lock(gate)return One("SELECT 1 FROM book_file WHERE space=$0 AND wallet=$1 AND id=$2",owner.Space,wallet,id)!=null;
    }
    internal void ReceiveBook(SyncIdentity owner,string wallet,BookPacket[] packets)=>Write(()=>
    {
        RequireScope(owner);
        var old=Packets(wallet);
        var all=old.Concat(packets).ToArray();
        Require(packets.All(p=>p.Wallet.WalletId==wallet && p.Space==owner.Space),"上传范围不匹配");
        _=BookMerge.Resolve(all);
        var active=SyncLinks().SingleOrDefault(l=>l.WalletId==wallet);
        if(active!=null)
        {
            var w=packets[0].Wallet;
            Require(active.PeriodId==w.PeriodId && active.Unit==w.Unit && active.Offset==w.Offset &&
                active.AccountRef==w.AccountRef && active.Mode==w.Mode,"钱包身份已改变");
        }
        foreach(var p in packets)
            Run("INSERT OR IGNORE INTO book_file VALUES($0,$1,$2,$3)",owner.Space,wallet,p.Id,Pack(p));
        foreach(var p in packets.Where(p=>p.Schema==6))AckSplit(owner,p,active);
        if(active is {Modern:false})
        {
            Require(Outbox(owner)==null,"请先核对旧版在途发布");
            ActivateBook(active,null,false);
        }
        if(One("SELECT v FROM config WHERE k=$0",FlightKey(wallet)) is string json)
        {
            var frozen=Unpack<Flight>(json);
            if(all.Any(p=>p.Id==frozen.Packet.Id))
            {
                Require(Pack(all.First(p=>p.Id==frozen.Packet.Id))==Pack(frozen.Packet),"未确认的钱包提交内容不同");
                Put($"sync:book:{owner.Space}:{wallet}:{frozen.Period}",frozen.Next);
                Run("DELETE FROM config WHERE k=$0",FlightKey(wallet));
            }
        }
    });

    static CloudWallet LatestBook(BookPacket[] packets)
    {
        var sorted=packets.OrderByDescending(p=>p.Wallet.ObservedAt).ThenByDescending(p=>p.Stamp)
            .ThenBy(p=>p.Id,StringComparer.Ordinal);
        return sorted.First().Wallet with {Hint=sorted.Select(p=>p.Wallet.Hint).FirstOrDefault(h=>h!=null)};
    }
    CloudWallet[] BookDirectory()=>Rows("SELECT DISTINCT wallet FROM book_file WHERE space=$0",syncSpace)
        .Select(row=>LatestBook(Packets((string)row[0]!))).ToArray();

    internal void ActivateBook(SyncLink link,BookAmounts? initial,bool migrate)
    {
        var p=Period(link.Provider);
        Run("DELETE FROM config WHERE k=$0","sync:review:"+syncSpace+":"+link.WalletId);
        // Capture the old shared projection while it is still linked. It includes other devices
        // and resolves the same site deposit observed on more than one machine.
        var days=migrate?OpeningDays(p,true).ToArray():null;
        var modern=link with {Modern=true};
        Run("UPDATE sync_link SET data=$0 WHERE space=$1 AND wallet=$2",Pack(modern),syncSpace,link.WalletId);
        Run("DELETE FROM sync_dirty WHERE space=$0 AND wallet=$1",syncSpace,link.WalletId);
        if(One("SELECT 1 FROM config WHERE k=$0",BookKey(link))==null || initial!=null)
            Put(BookKey(link),new Position(DeviceAmounts(p.Id).Revision,initial,migrate,days));
        if(migrate)ClearScope();
    }
    public void MigrateBook(string provider,string wallet,long revision)=>Write(()=>
    {
        var link=SyncLinks().Single(l=>l.Provider==provider && l.WalletId==wallet);
        if(link.Modern)return;
        var old=Snapshot(provider);
        Require(old.Revision==revision && old.Conflicts==0 && !old.CreditConflict && !old.SpendConflict &&
            !IncompleteWallet(SyncOwner(),wallet),"旧账尚未完整核对或预览已过期");
        ActivateBook(link,new(old.Wallet.TotalCredit,old.Wallet.TotalSpent),true);
    });

    bool PendingBook(SyncLink link)
    {
        if(!link.Modern)return false;
        if(link.Split)return SplitPending(link,"open") || SplitPending(link,"credit") || SplitPending(link,"spend") || SplitPending(link,"balance");
        var position=Config<Position>(BookKey(link));
        return position.Initial!=null || DeviceAmounts(link.LocalPeriod).Revision>position.Seq;
    }
    public BookDetails? SupplierBook(string wallet)
    {
        lock(gate)
        {
            var packets=Packets(wallet);
            if(packets.Length==0)return null;
            var w=LatestBook(packets);
            var link=SyncLinks().FirstOrDefault(l=>l.WalletId==wallet);
            bool Dirty(string axis)=>link!=null && (link.Split?SplitPending(link,"open") || SplitPending(link,axis):PendingBook(link));
            var credit=Dirty("credit");var spend=Dirty("spend");
            return new(wallet,w.Alias,w.Unit,BookMerge.Resolve(packets),credit||spend || link is {Split:true} && SplitPending(link,"balance")?1:0,packets)
                {PendingCredit=credit,PendingSpend=spend};
        }
    }
    BookPacket Packet(CloudWallet w,BookPacket[] packets,BookTarget[] targets,BookChange[] changes)
    {
        var owner=SyncOwner();
        var previous=packets.Where(p=>p.Device==owner.Device && p.Lineage==owner.Lineage).MaxBy(p=>p.Sequence);
        return new(5,owner.Space,w,owner.Device,owner.Lineage,(previous?.Sequence??0)+1,Id(),previous?.Id,Now,targets,changes);
    }

    internal BookPacket? FreezeBook(SyncIdentity owner,SyncLink link)
    {
        BookPacket? result=null;
        Write(()=>
        {
            RequireScope(owner);
            var key=FlightKey(link.WalletId);
            if(One("SELECT v FROM config WHERE k=$0",key) is string json)
            {
                var prior=Unpack<Flight>(json);
                Require(prior.Period==link.LocalPeriod,"原期间仍有待核对提交");
                result=prior.Packet;
                return;
            }
            if(!PendingBook(link))return;
            var position=Config<Position>(BookKey(link));
            var packets=Packets(link.WalletId);
            var p=Period(link.Provider);
            var w=new CloudWallet(link.WalletId,link.PeriodId,link.Alias,link.Mode,link.Unit,link.Offset,link.AccountRef,
                link.Cutoff??p.Start,0,null,null,
                false,false,[],Hint:owner.Settings.MatchAccounts?CurrentHint(link.Provider):null);
            var current=DeviceAmounts(link.LocalPeriod);
            var packet=Packet(w,packets,[],[]);
            if(position.Initial is {} start && packets.Length==0)
            {
                // The opening already includes all days through this transaction. They are shown in the
                // diary, but are covered by both targets and must never be added a second time.
                var source=position.Migration?"migrate":"initial";
                var amounts=current;
                if(position.Migration)
                {
                    var (credit,spend,_)=start;
                    foreach(var e in BookEntriesSince(link.LocalPeriod,position.Seq))
                        if(e.Axis=="credit")credit+=e.Amount;
                        else spend+=e.Amount;
                    amounts=new(credit,spend);
                }
                var changes=DailyChanges(link,position.Days==null?current.Revision:position.Seq,packet.Stamp,
                    null,position.Days??OpeningDays(p,position.Migration));
                packet=packet with {Changes=changes,Targets=[
                    new("credit",0,amounts.Credit,null,[packet.Id],[],source),
                    new("spend",0,amounts.Spend,null,[packet.Id],[],source)]};
            }
            else
            {
                Require(packets.Length>0,"缺少供应商钱包初始快照");
                packet=packet with {Changes=DailyChanges(link,position.Seq,packet.Stamp,BookMerge.Resolve(packets),[])};
            }
            BookMerge.Validate(packet,owner.Space,BookMerge.PathFor(packet),Now);
            _=BookMerge.Resolve([..packets,packet]);
            _=Encode(packet);
            Put(key,new Flight(packet,new(current.Revision,null,false),link.LocalPeriod));
            result=packet;
        });
        return result;
    }

    public SupplierPreview PreviewSupplier(SupplierEdit edit)
    {
        lock(gate)
        {
            var owner=SyncOwner();
            var details=SupplierBook(edit.WalletId)??throw new InvalidDataException("请先拉取供应商钱包");
            Require((edit.Credit==null || !details.PendingCredit) && (edit.Spend==null || !details.PendingSpend),
                "请先合并选中项目的待办并刷新预览");
            var packets=Packets(edit.WalletId);
            var w=LatestBook(packets) with {Hint=null,Balance=null,ObservedAt=0,Scale=null};
            var targets=new List<BookTarget>();
            void Add(string axis,BookField field,decimal? amount)
            {
                if(amount==null)return;
                Require(amount>=0,"历史金额不得为负");
                targets.Add(new(axis,field.Value??0,amount.Value,null,
                    packets.Where(p=>p.Changes.Any(c=>c.Axis==axis) || p.Stream==axis && p.Rows!.Length>0).Select(p=>p.Id).ToArray(),field.Tips,"manual"));
            }
            Add("credit",details.Totals.Credit,edit.Credit);
            Add("spend",details.Totals.Spend,edit.Spend);
            Require(targets.Count>0,"至少选择一个字段");
            var packet=details.Split?SplitPacket(w,packets,targets[0].Axis,[targets[0]],[]):Packet(w,packets,targets.ToArray(),[]);
            var second=details.Split && targets.Count==2?SplitPacket(w,packets,targets[1].Axis,[targets[1]],[]):null;
            var after=BookMerge.Resolve(second==null?[..packets,packet]:[..packets,packet,second]);
            var preview=new SupplierPreview(packet.Id,Now+300000,details.Totals,after,details.Pending);
            foreach(var old in bookDrafts.Where(d=>d.Value.Preview.Expires<=Now).ToArray())bookDrafts.Remove(old.Key);
            Require(bookDrafts.Count<32,"请先关闭其他预览");
            bookDrafts[packet.Id]=new(preview,owner,packet,EditVersions(packets,packet,second),second);
            return preview;
        }
    }
    static string[] EditVersions(BookPacket[] packets,BookPacket first,BookPacket? second)=>
        packets.Where(p=>first.Schema==5 || p.Schema==5 || p.Stream=="open" || p.Stream==first.Stream || p.Stream==second?.Stream)
            .Select(p=>p.Id).ToArray();

    internal BookPacket[] ConfirmSupplier(SyncIdentity owner,string id)
    {
        lock(gate)
        {
            var draft=bookDrafts.GetValueOrDefault(id)??throw new InvalidDataException(StaleWallet);
            RequireScope(owner);RequireScope(draft.Owner);
            var wallet=draft.Packet.Wallet.WalletId;
            BookPacket[] all=draft.Second==null?[draft.Packet]:[draft.Packet,draft.Second];
            var details=SupplierBook(wallet)!;
            var prior=Packets(wallet).ExceptBy(all.Select(p=>p.Id),p=>p.Id).ToArray();
            Require(draft.Preview.Expires>Now && EditVersions(prior,draft.Packet,draft.Second).SequenceEqual(draft.Versions) &&
                all.SelectMany(p=>p.Targets).All(t=>t.Axis=="credit"?!details.PendingCredit:!details.PendingSpend),StaleWallet);
            return all;
        }
    }
}
