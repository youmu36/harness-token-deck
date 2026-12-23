using static Deck.Rules;
using System.Globalization;
using System.Text.Json;

namespace Deck;

public sealed partial class Ledger
{
    BalanceInfo Balance(string provider,Wallet wallet,bool includeSmall=true)
    {
        var binding=Remote(provider);
        if(binding?.Last is {} reading)binding=binding with {Last=reading with {AccountId=null}};
        if(binding?.User is string user)
            binding=binding with {User=new string('*',Math.Max(1,user.Length-2))+user[^Math.Min(2,user.Length)..]};
        var n=(int)(long)One("SELECT count(*) FROM config WHERE k LIKE 'pending:%' AND v=$0",Pack(provider))!;
        var small=includeSmall?SmallReceipts(provider):[];
        var total=small.Sum(m=>m.Credit);
        var value=Available(binding,()=>wallet.Balance);
        return new(value.Amount,value.Source,binding,n,small.Length,total,WebAccount(provider)?.Address);
    }
}
