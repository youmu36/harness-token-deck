using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    // The base wallet and its movements always belong to this device. Only this separate read model
    // includes the other publishers. A retry, a reprice or an edit replaces a day in the same transaction.
    sealed record WalletCopy(Wallet Delta,decimal Pending,int Conflicts,string WalletId);

    WalletCopy? Imported(string provider)=>One("SELECT v FROM config WHERE k=$0","wallet:import:"+provider)
        is string data?Unpack<WalletCopy>(data):null;

    Wallet Combined(string provider,Wallet local)
    {
        if(Imported(provider)?.Delta is not {} d)return local;
        return local with {Opening=local.Opening+d.Opening,PastCredit=local.PastCredit+d.PastCredit,
            PastSpent=local.PastSpent+d.PastSpent,Credit=local.Credit+d.Credit,Gift=local.Gift+d.Gift,
            Spent=local.Spent+d.Spent,Adjust=local.Adjust+d.Adjust,Missing=checked(local.Missing+d.Missing),
            SpendingCorrection=local.SpendingCorrection+d.SpendingCorrection};
    }

    CloudPosting[] PostingsFor(string period,string day,CancellationToken cancel)=>
        StreamRows("""
            SELECT m.data FROM wallet_entry e JOIN movements m ON m.id=e.id
            WHERE e.period=$0 AND e.kind='movement' AND e.day=$1 ORDER BY e.at DESC,m.rowid DESC
            """,cancel,period,day).Select(r=>Unpack<Movement>(r[0]))
            .Select(m=>new CloudPosting(m.Kind,m.Amount,m.Credit,m.Paid,m.Unit,m.At,m.Before,m.After,m.BalanceDelta)).ToArray();

    IEnumerable<(string Day,DayMoney Money)> ImportedDays(string period,string from,string until,CancellationToken cancel)
    {
        foreach(var row in StreamRows("""
            SELECT day,json_remove(data,'$.money.entries') FROM wallet_peer WHERE period=$0 AND day BETWEEN $1 AND $2
            """,cancel,period,from,until))
            yield return ((string)row[0]!,Unpack<CloudDay>(row[1]).Money!);
    }

    void RefreshWalletCopy(SyncLink link,bool copyDays=true,CancellationToken cancel=default)
    {
        if(!link.Backup || link.Mode!="local")return;
        if(copyDays)
        {
            Run("""
                DELETE FROM wallet_peer WHERE period=$0;
                INSERT INTO wallet_peer
                SELECT $0,d.day,d.device,d.lineage,json_extract(h.manifest,'$.alias'),d.data
                FROM sync_peer_day d JOIN sync_heads h USING(space,device,lineage)
                LEFT JOIN sync_retired t USING(space,device,lineage)
                WHERE d.space=$1 AND d.wallet=$2 AND d.period=$3 AND d.stream='localDay'
                    AND (t.through IS NULL OR d.day<=t.through) AND json_extract(d.data,'$.deleted')=0
                """,link.LocalPeriod,syncSpace,link.WalletId,link.PeriodId);
        }
        var fields=SharedValues(link.WalletId);
        var local=LocalFields(Period(link.Provider));
        int conflicts=0;
        SharedValue Resolve(string field)
        {
            var result=SharedMerge.Resolve(link.WalletId,field,fields);
            if(result.Conflict!=null)conflicts++;
            return result.Value??throw new InvalidDataException("钱包缺少共同基线");
        }
        decimal Delta(string field)=>Resolve(field).Amount-local[field];
        var opening=Resolve("opening");
        var calibration=Resolve("adjustment");
        var adjust=calibration.Amount-local["adjustment"];
        if(calibration is {Target:decimal target,Through:string through})
            adjust+=target-opening.Amount-DeviceBalanceThrough(link,through,syncSpace!)-calibration.Amount;
        var balance=new Wallet(opening.Amount-local["opening"],Delta("pastCredit"),Delta("pastSpent"),
            Adjust:adjust,SpendingCorrection:Delta("correction"));
        decimal pending=0;
        foreach(var (_,m) in ImportedDays(link.LocalPeriod,"","9999-12-31",cancel))
        {
            pending+=m.Pending;
            balance=balance with {Credit=balance.Credit+m.Credit,Gift=balance.Gift+m.Gift,Spent=balance.Spent+m.Spent,
                Missing=checked(balance.Missing+m.Missing),SpendingCorrection=balance.SpendingCorrection+m.Correction,
                Adjust=balance.Adjust+m.Adjustment};
        }
        var copy=new WalletCopy(balance,pending,conflicts,link.WalletId);
        if(Imported(link.Provider)==copy)return;
        Put("wallet:import:"+link.Provider,copy);
        var wallet=Combined(link.Provider,WalletOf(link.Provider));
        _=wallet.Balance;_=wallet.TotalCredit;_=wallet.TotalSpent;
        Run("UPDATE wallet_state SET revision=revision+1 WHERE provider=$0",link.Provider);
    }

    DiaryEntry? WithImportedDay(WalletPeriod p,string day,DiaryEntry? entry,CancellationToken cancel)
    {
        if(p.Remote)
        {
            if(!p.Replica || syncSpace==null || !SyncLinks().Any(l=>l.LocalPeriod==p.Id))return entry;
            var summary=ReadDevices(p.Provider,null,day,day,cancel,replicaOnly:true);
            if(summary.Actual==null && summary.Credit==0 && summary.Gift==0 && summary.Refund==0)return entry;
            return new(day,entry?.Estimate,new(summary.Actual,summary.EstimatedCharge?"含余额推算":"云端已知消费"),
                entry?.Missing??0,summary.Credit,summary.Gift,0,summary.Refund,null);
        }
        foreach(var (_,m) in ImportedDays(p.Id,day,day,cancel))
        {
            var d=entry??new(day,null,new(null,"跨设备消费"),0,0,0,0,0,null);
            decimal? amount=m.Spent!=0 || m.Correction!=0?(d.Expense.Amount??0)+m.Spent+m.Correction:d.Expense.Amount;
            entry=d with {Income=d.Income+m.Credit,Gift=d.Gift+m.Gift,Missing=checked(d.Missing+m.Missing),
                Change=d.Change+m.Adjustment+m.Correction,Local=amount,Expense=new(amount,"跨设备消费"),
                Estimate=m.Estimate==0?d.Estimate:(d.Estimate??0)+m.Estimate};
        }
        return entry;
    }
}
