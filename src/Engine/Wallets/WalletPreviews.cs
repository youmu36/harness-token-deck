using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    readonly Dictionary<string,CandidateRecord> candidates=[];
    readonly Dictionary<string,WalletDraft> walletDrafts=[];
    const string StaleWallet="预览已过期或账目已变化，请重新预览";

    bool ReplicaMatches(WalletPeriod state,string account)
    {
        if(!state.Replica || ActiveLink(state) is not {} link)return false;
        var remote=DiscoverWallets().SingleOrDefault(w=>w.WalletId==link.WalletId);
        return remote?.Hint is {} hint && remote.Offset==Settings.Offset && remote.Unit==state.Unit &&
            Pack(new[]{hint.Site,hint.Kind,hint.User,state.Unit})==account;
    }
    public WalletCandidate StageWallet(BindingProposal proposal,Reading reading)
    {
        lock(gate)
        {
            var b=proposal.Binding;
            Require(b.Kind!="sub2api" && b.KeyGroup==null,"请使用账户登录，不能用调用密钥绑定钱包");
            Require(b.Kind!="sub2api 账户" || reading.AccountId>0,"未能核实 sub2api 账户身份，请使用账户访问令牌");
            var state=Period(b.Provider);
            Require((Remote(b.Provider)?.Id??"")==proposal.Previous && b.Currency==state.Unit,"绑定已改变，请重新核对");
            Require(reading.At<=Now && reading.At>Now-300000 && reading.Used is not <0 && reading.Scale is not <=0 &&
                reading.Recharged is not <0,"请重新获取有效余额");
            var account=AccountRef(b,reading);
            var renew=state.Remote && (state.Account==account || ReplicaMatches(state,account));
            PruneWalletDrafts();
            Require(candidates.Count<16,"请先关闭其他绑定窗口");
            var user=b.User??reading.AccountId?.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var view=new WalletCandidate(Id(),b.Provider,state.Revision,b.Address,b.Kind,b.Currency,
                reading.Balance,reading.At,renew,reading.At+300000,reading.Used,user==null?null:MaskAccount(user));
            candidates.Add(view.CandidateId,new(view,proposal,reading,account));
            return view;
        }
    }
    static string AccountRef(Binding b,Reading reading)
    {
        var site=b.Kind=="New API" && b.Address=="https://long.moyuu.cc"?"https://moyuu.cc":b.Address;
        // Key-only endpoints cannot prove that two different grants identify the same account.
        var user=b.User??reading.AccountId?.ToString(System.Globalization.CultureInfo.InvariantCulture)??b.Id;
        return Pack(new[]{site,b.Kind,user,b.Currency});
    }
    void PruneWalletDrafts()
    {
        foreach(var item in candidates.Values.Where(c=>c.View.ExpiresAt<=Now).ToArray())candidates.Remove(item.View.CandidateId);
        foreach(var item in walletDrafts.Values.Where(d=>d.View.ExpiresAt<=Now).ToArray())walletDrafts.Remove(item.View.PreviewId);
    }
    public (string Provider,string? Candidate)? PreviewOwner(string id)
    {
        lock(gate)return walletDrafts.TryGetValue(id,out var draft)?(draft.View.ProviderId,draft.Candidate):null;
    }
    public bool OwnsAuthorization(string id)
    {
        lock(gate)return Bindings().Any(b=>b.Id==id && b.KeyGroup==null) ||
            StreamRows("SELECT v FROM config WHERE k LIKE 'group-key:%'",default).Any(r=>Unpack<GroupKey>(r[0]).File==id);
    }
    public void DiscardWalletPreview(string id)
    {
        lock(gate)
        {
            if(walletDrafts.Remove(id,out var old) && old.ReceiptSet is string setId &&
                receiptDrafts.TryGetValue(setId,out var review))review.Sealed=false;
            candidates.Remove(id);
            foreach(var set in receiptDrafts.Where(x=>x.Value.Scope.CandidateId==id).ToArray())receiptDrafts.Remove(set.Key);
            foreach(var draft in walletDrafts.Values.Where(d=>d.Candidate==id).ToArray())walletDrafts.Remove(draft.View.PreviewId);
        }
    }
    WalletPreview Remember(WalletDraft draft)
    {
        PruneWalletDrafts();
        Require(walletDrafts.Count<64,"请先关闭其他预览");
        walletDrafts.Add(draft.View.PreviewId,draft);
        return draft.View;
    }
    CandidateRecord CandidateFor(string id,string provider)
    {
        if(!candidates.TryGetValue(id,out var c) || c.View.ProviderId!=provider || c.View.ExpiresAt<=Now)
            throw new InvalidDataException("账户核对已过期，请重新获取余额");
        return c;
    }
    static decimal? HistoryValue(HistoryInput input)
    {
        Require(input.EvidenceSetId==null,"未核实历史范围");
        return input.Choice switch
        {
            "manual" when input.Value>=0=>input.Value,
            "skip" when input.Value==null=>null,
            _=>throw new InvalidDataException("请选择跳过或填写非负历史金额")
        };
    }
    public WalletPreview PreviewUpgrade(UpgradeInput input)
    {
        lock(gate)
        {
            var (provider,revision,id,credit,spend)=input;
            ActiveProvider(provider);
            var state=Period(provider);
            var c=CandidateFor(id,provider);
            Require(state.Revision==revision && state.Remote==(state.Data.Last!=null) &&
                (Remote(provider)?.Id??"")==c.Proposal.Previous,StaleWallet);
            var at=c.Reading.At;
            Require(at>state.Start && (state.Data.Last==null || at>=state.Data.Last.At),StaleWallet);
            var renew=state.Remote && (state.Account==c.Account || ReplicaMatches(state,c.Account));
            Require(renew==c.View.Renew,StaleWallet);
            var before=BalanceValue(provider).Amount;
            var confirmed=renew?null:credit is {Choice:"auto",EvidenceSetId:string evidence,Value:null}
                ?ConfirmedHistory(id,evidence):HistoryValue(credit);
            var recorded=renew?null:spend is {Choice:"counter",Value:null,EvidenceSetId:null} &&
                c.Proposal.Binding.Kind=="New API" && c.Reading.Scale>0 && c.Reading.Used!=null
                ?c.Reading.Used:HistoryValue(spend);
            var view=new WalletPreview(Id(),provider,renew?"renew":"upgrade",c.View.ExpiresAt,at,
                before,c.Reading.Balance,c.Reading.Balance-before,confirmed,recorded);
            return Remember(new(view,state,c.Proposal.Previous,id,new(credit,spend,c.Reading)));
        }
    }
    public WalletPreview PreviewDowngrade(string provider,long expectedRevision,decimal? opening)
    {
        lock(gate)
        {
            ActiveProvider(provider);
            var state=Period(provider);
            Require(state.Remote && state.Revision==expectedRevision,StaleWallet);
            var before=BalanceValue(provider).Amount;
            var view=new WalletPreview(Id(),provider,"downgrade",Now+300000,Now,before,opening??before,(opening??before)-before);
            return Remember(new(view,state,Remote(provider)?.Id??""));
        }
    }
}
