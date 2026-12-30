using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    static readonly string[] SharedFields=["opening","pastCredit","pastSpent","adjustment","correction"];
    SharedValue[] SharedValues(string wallet)=>Rows("""
        SELECT data FROM sync_shared WHERE space=$0 AND wallet=$1 ORDER BY field,id
        """,syncSpace,wallet).Select(r=>Unpack<SharedValue>(r[0])).ToArray();

    void StoreShared(string wallet,SharedValue value)
    {
        if(Run("""
            INSERT OR IGNORE INTO sync_shared VALUES($0,$1,$2,$3,$4)
            """,syncSpace,wallet,value.Field,value.Id,Pack(value))!=0)remoteViews.Clear();
    }

    Dictionary<string,decimal> LocalFields(WalletPeriod p)
    {
        if(p.Remote)return new(){{"pastCredit",PastAmount(p,"credit")},{"pastSpent",PastAmount(p,"spend")}};
        var local=WalletOf(p.Provider);
        // Day allocations already contributed to the published day. Only independent target adjustments are shared.
        var daily=StreamRows("""
            SELECT data FROM calibrations WHERE provider=$0 AND start>$1
            """,default,p.Provider,p.Start).Sum(r=>Unpack<Allocation>(r[0]).Days.Values.Sum());
        return new(){{"opening",local.Opening},{"pastCredit",local.PastCredit},{"pastSpent",local.PastSpent},
            {"adjustment",local.Adjust+daily-local.DeviceAdjustment},{"correction",local.SpendingCorrection-daily}};
    }
    string FieldBase(string wallet)=>"sync:fields:"+syncSpace+":"+wallet;
    void InitializeFields(SyncLink link,CloudWallet? shared)
    {
        var state=Period(link.Provider);
        var values=LocalFields(state);
        if(shared==null)
            foreach(var (field,value) in values)StoreShared(link.WalletId,new(Id(),field,value,[]));
        else if(state.Remote && (shared.CreditPending || shared.SpendPending) &&
            (state.Start<=shared.Cutoff || !IncompleteWallet(SyncOwner(),link.WalletId)))
            FillMissingOpening(link,state,shared);
        Put(FieldBase(link.WalletId),values);
    }
    void CaptureFields(SyncLink link,string? force=null)
    {
        var period=Period(link.Provider);
        if(period.Replica)return;
        var fields=LocalFields(period);
        var old=Config<Dictionary<string,decimal>>(FieldBase(link.WalletId));
        foreach(var (name,value) in fields)
        {
            if(name!=force && old.GetValueOrDefault(name)==value)continue;
            var all=SharedValues(link.WalletId).Where(v=>v.Field==name).ToArray();
            var shared=SharedMerge.Resolve(link.WalletId,name,all);
            if(shared.Conflict!=null)
            {
                // Keep an additional offline proposal visible rather than silently dropping it.
                if(!shared.Conflict.Options.Any(x=>x.Amount==value) && shared.Value is {} common &&
                    (link.Mode=="local" || value>=common.Amount))
                    StoreShared(link.WalletId,new(Id(),name,value,[common.Id]));
                continue;
            }
            var parents=all.SelectMany(v=>v.Parents).ToHashSet();
            var tips=all.Where(x=>!parents.Contains(x.Id)).Select(v=>v.Id).ToArray();
            var delta=value-old.GetValueOrDefault(name);
            var target=link.Mode=="remote"?(shared.Value?.Amount??0)+Math.Max(0,delta):
                name is "adjustment" or "correction"?(shared.Value?.Amount??0)+delta:value;
            if(shared.Value?.Amount==target && !(link.Mode=="remote" && force==name && target==0 && all.Length==1))continue;
            StoreShared(link.WalletId,new(Id(),name,target,tips,shared.Value?.Through,shared.Value?.Target+delta));
        }
        if(fields.Any(x=>old.GetValueOrDefault(x.Key)!=x.Value))Put(FieldBase(link.WalletId),fields);
    }
    internal CloudWallet ExportWallet(SyncLink link)
    {
        var p=Period(link.Provider);
        var replica=p.Replica;
        var reading=!replica && p.Data.Last?.At>=(link.Cutoff??p.Start)?p.Data.Last:null;
        var baseline=p.Remote && (link.CreditPendingAtLink==null || link.SpendPendingAtLink==null)
            ?Unpack<Baseline>(One("SELECT data FROM wallet_baseline WHERE period=$0",p.Id)):null;
        var values=SharedValues(link.WalletId);
        bool Pending(string field,bool skipped)=>skipped && !values.Any(v=>v.Field==field && (v.Amount>0 || v.Parents.Length>0));
        decimal Covered(string axis)=>!p.Remote || replica?0:SharedCoverage(p,link,axis);
        return new(link.WalletId,link.PeriodId,link.Alias,link.Mode,link.Unit,link.Offset,link.AccountRef,link.Cutoff??p.Start,
            reading?.At??0,reading?.Balance,reading?.Scale is decimal scale?AmountText(scale):null,
            Pending("pastCredit",link.CreditPendingAtLink??(baseline?.Credit.Choice=="skip" && !p.Data.CreditChecked)),
            Pending("pastSpent",link.SpendPendingAtLink??(baseline?.Spend.Choice=="skip" && !p.Data.SpendChecked)),
            values,Covered("credit"),Covered("spend"),
            SyncOwner().Settings.MatchAccounts && p.Remote && !replica?CurrentHint(link.Provider):null);
    }
    public SyncConflict[] SyncConflicts()
    {
        lock(gate)return SyncLinks().Where(l=>!l.Modern).SelectMany(link=>
        {
            var nodes=SharedValues(link.WalletId);
            return SharedFields.Select(f=>SharedMerge.Resolve(link.WalletId,f,nodes).Conflict).OfType<SyncConflict>();
        }).ToArray();
    }
    public void ResolveSync(string wallet,string field,string[] expected,decimal target)=>Write(()=>
    {
        var link=SyncLinks().Single(x=>x.WalletId==wallet);
        var current=SyncConflicts().SingleOrDefault(c=>c.WalletId==wallet && c.Field==field);
        Require(current!=null && current.Options.Select(x=>x.Id).Order().SequenceEqual(expected.Order()),StaleWallet);
        Require(field is not ("pastCredit" or "pastSpent") || target>=0);
        Require(link.Mode!="remote" || target>=current!.Options.Max(x=>x.Amount),"已确认的远程历史不能调低");
        StoreShared(wallet,new(Id(),field,target,expected));
        RefreshWalletCopy(link,false);
        MarkSync("","state");
    });
}
