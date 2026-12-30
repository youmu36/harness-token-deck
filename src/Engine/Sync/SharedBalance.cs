using static Deck.Rules;
using System.Globalization;

namespace Deck;

public sealed record SharedPreview(string PreviewId,decimal Before,decimal Target,string Through,long ExpiresAt,int Devices)
{
    public decimal Delta=>Target-Before;
}

public sealed partial class Ledger
{
    sealed record BalanceDraft(SharedPreview View,SyncLink Link,string Space,long Scope,long Revision,
        string[] Heads,string[] Parents,decimal Adjustment);
    readonly Dictionary<string,BalanceDraft> balanceDrafts=[];

    string[] SeenDevices(string space)=>Rows("""
        SELECT h.commitId,r.through FROM sync_heads h LEFT JOIN sync_retired r USING(space,device,lineage)
        WHERE h.space=$0 ORDER BY h.device,h.lineage
        """,space).Select(r=>r[0]+":"+r[1]).ToArray();

    public SharedPreview PreviewSharedBalance(string provider,string through,decimal target)
    {
        lock(gate)
        {
            var owner=SyncOwner();
            var link=SyncLinks().SingleOrDefault(x=>x.Provider==provider);
            Require(link is {Mode:"local",Modern:false} && DateOnly.TryParseExact(through,"yyyy-MM-dd",CultureInfo.InvariantCulture,
                DateTimeStyles.None,out _) && string.CompareOrdinal(through,DayAgo(0))<0,
                "请选择本地钱包和已结束的账务日");
            Require(!HasSyncPending,"请先同步本机更改，再校准共同余额");
            var rows=SharedValues(link!.WalletId);
            var adjustment=SharedMerge.Resolve(link.WalletId,"adjustment",rows);
            var opening=SharedMerge.Resolve(link.WalletId,"opening",rows);
            Require(adjustment.Conflict==null && opening.Conflict==null,"请先处理共同余额冲突");
            var earlier=adjustment.Value?.Through;
            Require(earlier==null || string.CompareOrdinal(through,earlier)>=0,"校准截止日不能早于上次校准");
            var current=DeviceBalanceThrough(link,through,owner.Space);
            var parents=rows.Where(r=>r.Field=="adjustment").ToArray();
            var previous=parents.SelectMany(x=>x.Parents).ToHashSet();
            var tips=parents.Where(x=>!previous.Contains(x.Id)).Select(x=>x.Id).Order().ToArray();
            var heads=SeenDevices(owner.Space);
            var view=new SharedPreview(Id(),current+(opening.Value?.Amount??0)+(adjustment.Value?.Amount??0),
                target,through,Now+300000,heads.Length);
            if(earlier!=null)
                view=view with {Before=adjustment.Value!.Target!.Value+current-DeviceBalanceThrough(link,earlier,owner.Space)};
            foreach(var id in balanceDrafts.Where(x=>x.Value.View.ExpiresAt<=Now).Select(x=>x.Key).ToArray())balanceDrafts.Remove(id);
            Require(balanceDrafts.Count<32,"请关闭其他校准预览");
            balanceDrafts[view.PreviewId]=new(view,link,owner.Space,owner.Scope,Period(provider).Revision,heads,tips,
                target-(opening.Value?.Amount??0)-current);
            return view;
        }
    }

    decimal DeviceBalanceThrough(SyncLink link,string through,string space)
    {
        var local=StreamRows("SELECT data FROM wallet_day WHERE period=$0 AND day<=$1",default,link.LocalPeriod,through)
            .Select(x=>Unpack<WalletDay>(x[0])).Sum(d=>d.Credit+d.Gift+d.Adjustment-d.Spent);
        var peer=StreamRows("""
            SELECT p.data FROM sync_peer_day p LEFT JOIN sync_retired r USING(space,device,lineage)
            WHERE p.space=$0 AND p.wallet=$1 AND p.period=$2 AND p.stream='localDay'
            AND p.day<=$3 AND (r.through IS NULL OR p.day<=r.through)
            """,default,space,link.WalletId,link.PeriodId,through).Select(x=>Unpack<CloudDay>(x[0]))
            .Where(x=>!x.Deleted).Select(x=>x.Money!).Sum(d=>d.Credit+d.Gift+d.Adjustment-d.Spent);
        return local+peer;
    }

    public void ConfirmSharedBalance(string preview,string command)
    {
        Write(()=>
        {
            var owner=SyncOwner();
            var key="sync:balance:"+owner.Space+":"+Name(command);
            if(One("SELECT v FROM config WHERE k=$0",key) is string receipt)
            {
                Require(Unpack<string>(receipt)==preview,"此命令已使用");return;
            }
            var draft=balanceDrafts.GetValueOrDefault(preview)??throw new InvalidDataException(StaleWallet);
            Require(owner.Space==draft.Space && owner.Scope==draft.Scope && draft.View.ExpiresAt>Now &&
                !HasSyncPending && Period(draft.Link.Provider).Revision==draft.Revision &&
                draft.Heads.SequenceEqual(SeenDevices(owner.Space)) && SyncLinks().Contains(draft.Link),StaleWallet);
            StoreShared(draft.Link.WalletId,new(Id(),"adjustment",draft.Adjustment,draft.Parents,
                draft.View.Through,draft.View.Target));
            RefreshWalletCopy(draft.Link,false);
            Put(key,preview);
            MarkSync("","state");
        });
        lock(gate)balanceDrafts.Remove(preview);
    }
}
