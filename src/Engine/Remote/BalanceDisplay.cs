using static Deck.Rules;
using System.Globalization;
using System.Text.Json;

namespace Deck;

public sealed partial class Ledger
{
    long PendingCount(string provider)=>(long)One("""
        SELECT count(*) FROM config c JOIN wallet_entry e ON e.kind='report' AND e.id=substr(c.k,9)
        JOIN wallet_state s ON s.activePeriod=e.period WHERE c.k LIKE 'pending:%' AND s.provider=$0
        """,provider)!;

    static string MaskAccount(string user)
    {
        int visible=Math.Min(2,Math.Max(0,user.Length-1));
        return new string('*',user.Length-visible)+user[^visible..];
    }

    BalanceInfo Balance(string provider,Wallet wallet,bool includeSmall=true)
    {
        var binding=Remote(provider);
        if(binding?.Last is {} reading)binding=binding with {Last=reading with {AccountId=null}};
        if(binding?.User is string user)
            binding=binding with {User=MaskAccount(user)};
        var n=(int)PendingCount(provider);
        var small=includeSmall?SmallReceipts(provider):[];
        var total=small.Sum(m=>m.Credit);
        var value=Available(provider,binding,()=>wallet.Balance);
        return new(value.Amount,value.Source,binding,n,small.Length,total,WebAccount(provider)?.Address,value.PreviousSite);
    }
}
