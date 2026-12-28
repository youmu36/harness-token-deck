using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    public WalletPreview PreviewSupplement(SupplementInput input)
    {
        lock(gate)
        {
            var (provider,id,revision,axis,through,target)=input;
            ActiveProvider(provider);
            var state=Period(provider);
            Require(!state.Replica,"该云钱包为只读副本");
            Require(state.Remote && state.Id==id && state.Revision==revision,StaleWallet);
            Require(axis is "credit" or "spend" && target>=0 && through>=state.Start && through<=Now,"请检查核对项目、截止时间和目标金额");
            var current=AxisTotal(state,axis,through);
            var result=target>current?"applied":target==current?"aligned":"rejected";
            var view=new WalletPreview(Id(),provider,"supplement",Now+300000,through,current,target,0,Axis:axis,Outcome:result);
            return Remember(new(view,state,Remote(provider)?.Id??"",Supplement:input));
        }
    }

    decimal PastAmount(WalletPeriod state,string axis)
    {
        var baseValue=One(axis=="credit"?"SELECT credit FROM wallet_baseline WHERE period=$0":
            "SELECT spend FROM wallet_baseline WHERE period=$0",state.Id);
        return AmountValue(baseValue)+StreamRows("SELECT delta FROM wallet_supplement WHERE period=$0 AND axis=$1",
            default,state.Id,axis).Sum(r=>AmountValue(r[0]));
    }
    decimal AxisTotal(WalletPeriod state,string axis,long through)
    {
        var total=PastAmount(state,axis);
        if(through==state.Start)return total;
        if(axis=="credit")
        {
            foreach(var row in StreamRows("""
                SELECT m.data FROM wallet_entry e JOIN movements m ON e.id=m.id
                WHERE e.period=$0 AND e.kind='movement' AND e.at<=$1
                """,default,state.Id,through))
                total+=Unpack<Movement>(row[0]).Credit;
        }
        else total+=RecognizedSpend(state,through);
        return total-StreamRows("""
            SELECT c.applied FROM wallet_coverage c JOIN wallet_supplement s ON s.id=c.supplement
            JOIN wallet_entry e ON e.id=c.evidence AND e.period=s.period AND e.kind=$3
            WHERE s.period=$0 AND s.axis=$1 AND e.at<=$2
            """,default,state.Id,axis,through,axis=="credit"?"movement":"actual").Sum(r=>AmountValue(r[0]));
    }

    decimal RecognizedSpend(WalletPeriod state,long through)=>
        SpendWindow(state,state.Start+1,through+1,default,true).Amount??0;

    void ApplySupplement(WalletPeriod state,WalletDraft draft)
    {
        var v=draft.View;
        var axis=draft.Supplement!.Axis;
        Require(state.Remote && v.Delta>=0 && AxisTotal(state,axis,v.Cutoff)==v.Before,
            v.Delta<0?"历史金额只能补增":StaleWallet);
        if(v.Delta>0)
            Run("INSERT INTO wallet_supplement VALUES($0,$1,$2,$3,$4,$5,$5,$6,$7)",Id(),state.Id,axis,v.Cutoff,
                AmountText(v.After),AmountText(v.Delta),Now,Pack(new {v.Before}));
        var data=axis=="credit"?state.Data with {CreditChecked=true}:state.Data with {SpendChecked=true};
        if(v.Delta==0 && data==state.Data)return;
        Run("UPDATE wallet_period SET data=$0 WHERE id=$1",Pack(data),state.Id);
        Revise(state.Provider);
        if(ActiveLink(state) is {} link)CaptureFields(link);
    }
}
