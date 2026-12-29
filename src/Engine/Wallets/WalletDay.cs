namespace Deck;

internal sealed record WalletDay(decimal Estimate=0,long Requests=0,long Missing=0,decimal Spent=0,decimal Pending=0,
    decimal Credit=0,decimal Gift=0,decimal Correction=0,decimal Adjustment=0,Dictionary<string,decimal>? Paid=null,
    decimal? Actual=null,decimal? Inferred=null,decimal Refund=0,decimal Unclassified=0,long Through=0,bool IncomeComplete=false,
    decimal DefaultCredit=0);

public sealed partial class Ledger
{
    WalletDay DayOf(string period,string day)=>One("SELECT data FROM wallet_day WHERE period=$0 AND day=$1",period,day)
        is string raw?Unpack<WalletDay>(raw):new();

    void SaveDay(string period,string day,WalletDay data)
    {
        Run("""
            INSERT INTO wallet_day VALUES($0,$1,1,$2)
            ON CONFLICT(period,day) DO UPDATE SET revision=revision+1,data=excluded.data
            """,period,day,Pack(data));
        SyncDayChanged(period,day);
    }

    void ChangeMovement(Movement m,int sign)
    {
        if(m.Period==null || m.Kind is not ("校准" or "入账" or "本地消费校准" or "远程充值" or "远程混合" or "远程赠送"))return;
        var d=DayOf(m.Period,m.Day);
        var paid=d.Paid;
        if(m.Unit is string unit && (m.Paid!=null || !m.Synced))
        {
            paid??=[];
            paid[unit]=paid.GetValueOrDefault(unit)+sign*(m.Paid??m.Credit);
            if(paid[unit]==0)paid.Remove(unit);
        }
        var correction=m.Kind=="本地消费校准"?-m.Amount*sign:0;
        var adjust=m.Kind=="校准"?m.Amount*sign:0;
        SaveDay(m.Period,m.Day,d with {Credit=d.Credit+m.Credit*sign,Gift=d.Gift+m.Gift*sign,
            DefaultCredit=d.DefaultCredit+(m.DefaultPaid?m.Credit*sign:0),
            Paid=paid,Correction=d.Correction+correction,Adjustment=d.Adjustment-correction+adjust});
    }
}
