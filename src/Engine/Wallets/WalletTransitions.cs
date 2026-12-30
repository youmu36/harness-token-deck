using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    public WalletCommit ConfirmWallet(ConfirmInput input)
    {
        WalletCommit? result=null;
        var changed=false;
        Write(()=>
        {
            var (id,command)=input;
            Require(Name(command)==command && Name(id)==id);
            if(One("SELECT result FROM wallet_command WHERE id=$0 AND preview=$1",command,id) is string done)
            {
                result=Unpack<WalletCommit>(done);
                return;
            }
            Require(One("SELECT 1 FROM wallet_command WHERE id=$0 OR preview=$1",command,id)==null,"此命令或预览已经使用");
            var draft=walletDrafts.GetValueOrDefault(id)??throw new InvalidDataException(StaleWallet);
            var v=draft.View;
            var provider=v.ProviderId;
            ActiveProvider(provider);
            var state=Period(provider);
            Require(v.ExpiresAt>Now && draft.Original.Revision==state.Revision && draft.Original.Id==state.Id &&
                (Remote(provider)?.Id??"")==draft.Binding,StaleWallet);
            if(draft.ReceiptSet!=null)ApplyImportedReceipts(state,draft);
            else if(draft.Supplement!=null)ApplySupplement(state,draft);
            else
            {
                Require((!state.Remote || BalanceValue(provider).Amount==v.Before) &&
                    draft.Original.ReadingRevision==state.ReadingRevision &&
                    (state.Remote || One("SELECT 1 FROM facts WHERE provider=$0 AND at>$1 AND branch IS NOT NULL LIMIT 1",provider,v.Cutoff)==null),
                    StaleWallet);
                SwitchPeriod(state,draft);
                RevisePolicy(provider);
                changed=true;
            }
            var current=Period(provider);
            result=new(provider,current.Id,current.Revision);
            Run("INSERT INTO wallet_command VALUES($0,$1,$2,$3,$4,$5)",command,provider,v.Kind,id,current.Revision,Pack(result));
        });
        lock(gate)
        {
            if(walletDrafts.Remove(input.PreviewId,out var used))
            {
                if(used.Candidate!=null)DiscardWalletPreview(used.Candidate);
                if(used.ReceiptSet!=null)DiscardReceipts(used.ReceiptSet);
            }
        }
        if(changed)ScheduleChanged?.Invoke();
        return result!;
    }

    void SwitchPeriod(WalletPeriod state,WalletDraft draft)
    {
        var v=draft.View;
        var provider=state.Provider;
        var c=draft.Candidate==null?null:CandidateFor(draft.Candidate,provider);
        if(v.Kind=="renew")
        {
            var binding=c!.Proposal.Binding with {Last=state.Data.Last,Period=state.Data.Open,DetailSince=state.Start,State="已同步"};
            if(state.Replica)
            {
                Require(ReplicaMatches(state,c.Account),StaleWallet);
                binding=binding with {Last=null,Period=null,DetailSince=c.Reading.At};
                Run("UPDATE wallet_period SET accountRef=$0 WHERE id=$1",c.Account,state.Id);
                Run("UPDATE wallet_baseline SET data=$0 WHERE period=$1",
                    Pack(new Baseline(new("skip"),new("skip"),c.Reading)),state.Id);
            }
            ActivateBinding(c.Proposal with {Binding=binding},c.Reading);
            Run("UPDATE wallet_state SET revision=revision+1,status='connected' WHERE provider=$0",provider);
            ObserveCore(binding,c.Reading,null,null);
            return;
        }
        Require(v.Cutoff>=state.Start && !(state.Data.Last?.At>v.Cutoff),StaleWallet);
        SuspendLink(provider);
        if(!state.Remote)FreezePending(state);
        var old=state.Remote?state.Data:state.Data with { Frozen=Combined(provider,WalletOf(provider)) };
        Run("DELETE FROM config WHERE k=$0","wallet:import:"+provider);
        Run("UPDATE wallet_period SET endInclusive=$0,data=$1 WHERE id=$2",v.Cutoff,Pack(old),state.Id);
        var id=Id();
        var paidUnit=draft.Baseline?.Credit.EvidenceSetId is string set?ReviewFor(set).PaidUnit:null;
        if(c==null){RemoveWebAccount(provider);RevokeBinding(provider);}
        else ActivateBinding(c.Proposal,c.Reading);
        Run("INSERT INTO wallet_period VALUES($0,$1,$2,$3,NULL,$4,$5,$6,$7)",id,provider,c==null?"local":"remote",
            v.Cutoff,c?.Account,state.Unit,Settings.Offset,Pack(new PeriodData()));
        Run("""
            UPDATE wallet_state SET activePeriod=$0,status=$1,revision=revision+1,readingRevision=0,paidUnit=NULL
            WHERE provider=$2
            """,id,c==null?"local":"connected",provider);
        if(c==null)
        {
            Run("UPDATE wallets SET data=$0 WHERE id=$1",Pack(new Wallet(v.After,0,0)),provider);
            return;
        }
        SavePaidUnit(provider,paidUnit);
        var basis=draft.Baseline!;
        Run("INSERT INTO wallet_baseline VALUES($0,$1,$2,$3,$4,$5,$6,$7)",id,v.Cutoff,AmountText(v.After),
            AmountText(v.Credit??0),AmountText(v.Spend??0),basis.Credit.Choice,basis.Spend.Choice,Pack(basis));
        ObserveCore(c.Proposal.Binding,c.Reading,null,null);
    }
}
