using static Deck.Rules;
using System.Globalization;
using System.Text.Json;

namespace Deck;

public sealed partial class Ledger
{
    public void SetPaymentRate(string provider,string period,long revision,decimal rate,string currency)=>Write(()=>
    {
        ActiveProvider(provider);
        var state=Period(provider);
        Require(state.Remote && !state.Replica && state.Id==period && state.Revision==revision,StaleWallet);
        Require(rate is >0 and <=1000000,"每单位实付须大于零且不超过 1000000");
        var data=state.Data with {PaymentRate=rate,PaymentCurrency=Currency(currency)};
        if(data==state.Data)return;
        Run("UPDATE wallet_period SET data=$0 WHERE id=$1",Pack(data),state.Id);
        Run("UPDATE wallet_state SET revision=revision+1 WHERE provider=$0",provider);
    });

    static Marker WithPaymentDefault(WalletPeriod state,Marker mark,PaymentDefault? original)
    {
        if(mark.Credit<=0 || mark.Paid!=null)return mark;
        try{return mark with {Paid=mark.Credit*(original?.Rate??state.Data.PaymentRate),
            Unit=original?.Currency??state.Data.PaymentCurrency??state.Unit};}
        catch(OverflowException){return mark;} // An unrepresentable estimate must not discard the site reading.
    }

    public void Annotate(string id, Marker mark,decimal? total=null,long? expected=null)=>Write(()=>ClassifyCurrent(id,mark,total,expected));

    void ClassifyCurrent(string id,Marker mark,decimal? total,long? expected,bool automatic=false,Deposit? deposit=null)
    {
        var receipt=Receipt(id);
        Require(CurrentEntry("report",id,receipt.Provider),"该期间已封存");
        Require(expected==null || receipt.Revision==expected,"到账记录已更新，请重新打开");
        var amount=total??receipt.Net;
        Require(amount>0 && (total==null || expected!=null),"请输入有效到账金额并重新核对");
        var prior=MarkOf(id);
        if(Period(receipt.Provider) is {Remote:true} state)
        {
            Require(One("SELECT 1 FROM wallet_coverage WHERE evidence=$0","remote:"+id)==null,"此笔到账已经确认补记覆盖，不能重复变更");
            Require(mark.Kind!="关联","封存的本地到账不可用于远程核对");
            var d=DayOf(state.Id,receipt.Day);
            SaveDay(state.Id,receipt.Day,d with {IncomeComplete=false,Unclassified=d.Unclassified-(prior==null?receipt.Net!.Value:0),
                Refund=d.Refund-(prior?.Kind=="退款"?receipt.Net!.Value:0)+(mark.Kind=="退款"?amount!.Value:0)});
            Revise(receipt.Provider);
        }
        if(amount!=receipt.Net)
        {
            Require(prior?.Kind!="关联","请先解除关联，再更正到账金额");
            var delta=amount!.Value-receipt.Net!.Value;
            AdjustOpenReceipt(receipt,delta);
            receipt=receipt with {Original=receipt.Original??receipt.Net,Net=amount};
        }
        receipt=receipt with {Revision=receipt.Revision+1,PaymentUnknown=receipt.PaymentUnknown && (automatic || mark.Paid==null)};
        Run("UPDATE remote_reports SET data=$0 WHERE id=$1",Pack(receipt),id);
        Classify(receipt,mark,deposit);
        Run("DELETE FROM config WHERE k=$0","small:"+id);
    }
    public Movement[] SmallReceipts(string provider)
    {
        lock(gate) return Rows("""
            SELECT m.data FROM config c JOIN movements m ON m.id='remote:'||substr(c.k,7)
            WHERE c.k LIKE 'small:%' AND c.v=$0 AND m.provider=$1 ORDER BY c.rowid DESC
            """,Pack(provider),provider).Select(r=>Unpack<Movement>(r[0])).ToArray();
    }
    public void DismissSmall(string provider,string[] ids)=>Write(()=>
    {
        ActiveProvider(provider);
        RequireLocal(provider);
        var candidates=SmallReceipts(provider).ToDictionary(m=>m.Id);
        Require(ids.Length>0 && ids.Distinct().Count()==ids.Length);
        foreach(var key in ids)
        {
            Require(candidates.ContainsKey(key),"记录已更改，请重新核对");
            var id=key[7..];
            var e=Receipt(id);
            Require(e.Provider==provider && e.Net is >0 and <1 && MarkOf(id) is { Kind:"充值",Paid:null,Note:null,Link:null });
            RemoveReceipt(candidates[key]);
            Run("DELETE FROM config WHERE k=$0","mark:"+id);
            Run("DELETE FROM remote_reports WHERE id=$0",id);
            Run("DELETE FROM movements WHERE id=$0",key);
            Run("DELETE FROM config WHERE k=$0","small:"+id);
        }
    });
    void AdjustOpenReceipt(Evidence receipt,decimal delta)
    {
        if(Remote(receipt.Provider) is {Period:{} period} b && b.Id==receipt.Binding && (receipt.ObservedAt??receipt.At)>period.From)
            Put("binding:"+b.Provider,b with {Period=period with {Receipts=period.Receipts+delta,Rounding=period.Rounding+delta}});
    }
    void RemoveReceipt(Movement old,bool replacing=false)
    {
        var period=Period(old.Provider);
        // Legacy receipts can predate wallet_day and have no posting in the current period.
        if(old.Period==period.Id)
        {
            ChangeMovement(old,-1);
            if(!replacing)TrackFunding(period.Id,old.Id,old.At,0);
            if(!replacing)RecordDevice(period.Id,"credit",-old.Credit,old.At,"fund");
        }
        if(period.Remote)return;
        var w=WalletOf(old.Provider);
        SaveWallet(old.Provider,w with {Credit=w.Credit-old.Credit,Gift=w.Gift-old.Gift,
            Adjust=w.Adjust+(old.Synced?0:old.Credit+old.Gift)});
    }
    void Classify(Evidence e,Marker mark,Deposit? deposit=null)
    {
        var id=e.Id;
        var p=ActiveProvider(e.Provider);
        Require(e.Net>0 && mark.Kind is "充值" or "赠送" or "混合" or "退款" or "其他" or "关联" && (mark.Note?.Length??0)<=256);
        var amount=e.Net!.Value;
        decimal credit=mark.Kind switch { "充值"=>amount, "混合"=>mark.Credit, _=>0 };
        Require(credit>=0 && credit<=amount && mark.Paid is not <0);
        Require(mark.Kind!="混合" || credit>0 && credit<amount,"混合标注需同时包含充值与赠送");
        var key="remote:"+id;
        var prior=One("SELECT data FROM movements WHERE id=$0",key) is string json?Unpack<Movement>(json):null;
        var period=Period(p.Id);
        if(prior!=null)RemoveReceipt(prior,replacing:true);
        // Reclassification changes only the posted principal. Updating payment evidence alone is a no-op.
        var previous=prior?.Period==period.Id?prior.Credit:0;
        TrackFunding(period.Id,key,e.At,credit,deposit,amount-credit);
        RecordDevice(period.Id,"credit",credit-previous,e.At,"fund");
        if(mark.Kind is "关联" or "退款" or "其他")
            Run("DELETE FROM movements WHERE id=$0; DELETE FROM wallet_entry WHERE kind='movement' AND id=$0",key);
        Run("DELETE FROM config WHERE k=$0 OR v=$1 AND k LIKE 'link:%'","pending:"+id,Pack(id));
        if(mark.Kind=="关联")
        {
            var linked=Find<Movement>("movements",Name(mark.Link));
            Require(linked.Kind=="入账" && linked.Provider==p.Id && linked.Amount==amount &&
                One("SELECT 1 FROM config WHERE k=$0","link:"+linked.Id)==null,"请选择同一钱包中金额相符且尚未关联的到账记录");
            Put("link:"+linked.Id,id);
            mark=mark with {Credit=0,Paid=null,Unit=null};
        }
        else
        {
            // Manual edits may explicitly clear a payment, even when a default existed.
            var remote=period.Remote;
            var unit=credit==0 || (remote || e.PaymentUnknown) && mark.Paid==null?null:mark.Paid==null?p.Currency:Currency(mark.Unit??p.Currency);
            mark=mark with {Credit=credit,Paid=credit>0?mark.Paid:null,Unit=unit,Link=null};
            if(mark.Kind is "充值" or "混合" or "赠送")
            {
                var synced=prior?.Synced??true;
                if(prior is {Synced:false} && prior.Amount!=amount)
                {
                    var legacy=WalletOf(p.Id);
                    SaveWallet(p.Id,legacy with {Adjust=legacy.Adjust+amount-prior.Amount});
                }
                if(!remote)
                {
                    var w=WalletOf(p.Id);
                    SaveWallet(p.Id,w with {Credit=w.Credit+credit,Gift=w.Gift+amount-credit,Adjust=w.Adjust-(synced?0:amount)});
                }
                Move(new(key,p.Id,e.Day,"远程"+mark.Kind,amount,credit,mark.Paid,mark.Unit,mark.Note,e.At,Synced:synced,
                    DefaultPaid:remote && e.PaymentUnknown && mark.Paid!=null));
            }
        }
        Put("mark:"+id,mark);
    }
}
