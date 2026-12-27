using static Deck.Rules;
using static Deck.SyncFormat;

namespace Deck;

public sealed partial class Ledger
{
    public CloudWallet[] DiscoverWallets()
    {
        lock(gate)
        {
            if(Identity is not {} owner)return [];
            var published=LastHead(owner,owner.Device,owner.Lineage)?.Wallets??[];
            return Rows("SELECT data FROM sync_peer_state WHERE space=$0",owner.Space)
                .Select(r=>Unpack<CloudWallet>(r[0])).Concat(published)
                .GroupBy(w=>w.WalletId).Select(CombineWallets).ToArray();
        }
    }
    public SyncLinkPreview PreviewLink(string provider,string alias,string? existing=null,bool replica=false)
    {
        lock(gate)
        {
            var owner=SyncOwner();
            ActiveProvider(provider);
            Require(ValidAlias(alias),"请填写 1 至 48 字的钱包别名");
            var state=Period(provider);
            var remote=existing==null?null:DiscoverWallets().SingleOrDefault(w=>w.WalletId==existing)
                ??throw new InvalidDataException("未找到此云钱包，请先同步");
            var hint=CurrentHint(provider);
            Require(!state.Replica || remote?.AccountRef!=null && state.Account=="replica:"+remote.AccountRef,
                "只读副本只能恢复原账户的关联，请先选择原云钱包");
            Require(!replica || remote?.Mode=="remote" && !state.Remote,"只读副本只能由空白本地钱包关联远程账户");
            if(remote!=null)
            {
                Require(remote.Hint==null || hint==null || remote.Hint==hint,"已核实的站点或账户身份不同，请分别关联");
                Require(remote.Unit==state.Unit && remote.Offset==Settings.Offset,"钱包币种或账务时区不同，请分别查看");
                Require(remote.Mode==state.Kind || replica && remote.Mode=="remote" && !state.Remote,
                    "钱包模式不同，请核对关联方式");
                if(state.Remote && !state.Replica)
                    Require(state.Data.Last?.At>=remote.Cutoff,"本机余额早于云钱包开账时间，请先刷新余额再关联");
                if(remote.Mode=="remote" && !state.Remote)
                    Require(WalletOf(provider)==new Wallet(0,0,0) &&
                        One("SELECT 1 FROM buckets WHERE provider=$0 LIMIT 1",provider)==null &&
                        One("SELECT 1 FROM movements WHERE provider=$0 LIMIT 1",provider)==null,
                        "只读副本需要新的空白钱包");
            }
            Require(state.Offset==Settings.Offset,"该钱包账务偏移已变化，请先复核");
            var link=new SyncLink(provider,remote?.WalletId??Id(),remote?.PeriodId??Id(),state.Id,alias,
                remote?.Mode??state.Kind,state.Unit,state.Offset,remote?.AccountRef??(state.Remote?Id():null),remote?.Cutoff??state.Start);
            var local=DisplayWallet(state,WalletOf(provider),default);
            decimal Field(string name,decimal fallback)=>remote==null?fallback:SharedMerge.Resolve(remote.WalletId,name,remote.Values).Value?.Amount??fallback;
            var range=Rows("""
                SELECT count(*),min(day),max(day) FROM (
                    SELECT day FROM published WHERE provider=$0 AND hour=-1
                    UNION SELECT day FROM wallet_day WHERE period=$1 AND day>=$2)
                """,provider,state.Id,state.Remote?Day(link.Cutoff!.Value,state.Offset):"").Single();
            var view=new SyncLinkPreview(Id(),Now+300000,link,state.Revision,Field("opening",local.Opening),
                Field("pastCredit",local.PastCredit),Field("pastSpent",local.PastSpent),(int)(long)range[0]!,remote!=null,
                (string?)range[1],(string?)range[2],remote?.Mode=="remote" && !state.Remote,
                remote?.Hint!=null && hint==remote.Hint);
            foreach(var key in linkDrafts.Where(x=>x.Value.View.ExpiresAt<=Now).Select(x=>x.Key).ToArray())linkDrafts.Remove(key);
            Require(linkDrafts.Count<32,"请关闭其他同步预览");
            linkDrafts[view.PreviewId]=(view,owner.Scope,owner.Space,remote);
            return view;
        }
    }

    public void DiscardSyncPreview(string id)
    {
        lock(gate){linkDrafts.Remove(id);balanceDrafts.Remove(id);}
    }
    public SyncLink ConfirmLink(string id,string command)
    {
        SyncLink? result=null;
        Write(()=>
        {
            var owner=SyncOwner();
            var key="sync:link:"+owner.Space+":"+Name(command);
            if(One("SELECT v FROM config WHERE k=$0",key) is string receipt)
            {
                var done=Unpack<SyncLinkPreview>(receipt);
                Require(done.PreviewId==id,"此命令已使用");
                result=done.Link;return;
            }
            Require(linkDrafts.TryGetValue(id,out var stored) && owner.Space==stored.Space && owner.Scope==stored.Scope &&
                stored.View.ExpiresAt>Now,StaleWallet);
            var preview=stored.View!;
            var link=preview.Link;
            var p=Period(link.Provider);
            ActiveProvider(link.Provider);
            Require(p.Id==link.LocalPeriod && p.Revision==preview.WalletRevision,StaleWallet);
            Require(!SyncLinks().Any(l=>l.Provider==link.Provider || l.WalletId==link.WalletId),"钱包已关联，请先关闭旧关联");
            if(stored.Shared is {} remote)
            {
                Require(DiscoverWallets().Any(w=>w.WalletId==remote.WalletId && Pack(w)==Pack(remote)),StaleWallet);
                var hint=CurrentHint(link.Provider);
                Require(remote.Hint==null || hint==null || hint==remote.Hint,StaleWallet);
                if(!p.Remote && remote.Mode=="remote")link=CreateReadOnlyLink(p,remote,link);
                foreach(var node in remote.Values)StoreShared(link.WalletId,node);
            }
            Run("INSERT INTO sync_link VALUES($0,$1,$2,$3,$4,$5)",owner.Space,link.Provider,link.WalletId,link.PeriodId,
                link.LocalPeriod,Pack(link));
            ClearScope();
            InitializeFields(link,stored.Shared);
            MarkAll(link);
            result=link;
            Put(key,preview with {Link=link});
        });
        lock(gate)linkDrafts.Remove(id);
        return result!;
    }

    void SuspendLink(string provider)
    {
        if(syncSpace==null)return;
        var wallet=One("SELECT wallet FROM sync_link WHERE space=$0 AND provider=$1",syncSpace,provider);
        if(wallet==null)return;
        Run("DELETE FROM sync_link WHERE space=$0 AND provider=$1; DELETE FROM sync_dirty WHERE space=$0 AND wallet=$2",
            syncSpace,provider,wallet);
        ClearScope();
        MarkSync("","state");
    }
    public void DisableSync(string provider,string wallet)=>Write(()=>
    {
        Require(One("SELECT 1 FROM sync_link WHERE space=$0 AND provider=$1 AND wallet=$2",syncSpace,provider,wallet)!=null,
            "关联已变化，请重新打开");
        SuspendLink(provider);
    });

    SyncLink CreateReadOnlyLink(WalletPeriod p,CloudWallet remote,SyncLink link)
    {
        Require(remote.ObservedAt>=remote.Cutoff && remote.Balance!=null && remote.AccountRef!=null &&
            Remote(p.Provider)==null,"请核对云钱包和授权范围");
        var id=Id();
        Run("UPDATE wallet_period SET endInclusive=$0,data=$1 WHERE id=$2",remote.Cutoff,Pack(p.Data with {Frozen=WalletOf(p.Provider)}),p.Id);
        var reading=new Reading(remote.ObservedAt,remote.Balance!.Value,Scale:remote.Scale==null?null:AmountValue(remote.Scale));
        Run("INSERT INTO wallet_period VALUES($0,$1,'remote',$2,NULL,$3,$4,$5,$6)",id,p.Provider,remote.Cutoff,
            "replica:"+remote.AccountRef,p.Unit,p.Offset,Pack(new PeriodData(Last:reading)));
        Run("UPDATE wallet_state SET status='replica',activePeriod=$0,revision=revision+1 WHERE provider=$1",id,p.Provider);
        var baseline=new Baseline(new("skip"),new("skip"),reading);
        Run("INSERT INTO wallet_baseline VALUES($0,$1,$2,'0','0','skip','skip',$3)",id,remote.Cutoff,AmountText(reading.Balance),Pack(baseline));
        RevisePolicy(p.Provider);
        return link with {LocalPeriod=id};
    }
}
