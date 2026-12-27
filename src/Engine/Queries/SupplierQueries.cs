using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    public object SupplierAccounts(string? selected,CancellationToken cancel=default)
    {
        lock(gate)
        {
            var counts=Groups(selected).Where(g=>g.State=="active").CountBy(g=>g.Provider).ToDictionary();
            var accounts=StreamRows("""
                SELECT providers.data,wallets.data FROM providers JOIN wallets USING(id) WHERE $0 IS NULL OR id=$0
                """,cancel,selected).Select(row=>{
                    var provider=Unpack<Provider>(row[0]);
                    var wallet=Unpack<Wallet>(row[1]);
                    if(selected!=null)return (object)new {provider,mode=Period(provider.Id).Kind,groupCount=counts.GetValueOrDefault(provider.Id),wallet=new {wallet.Missing},available=Balance(provider.Id,wallet,false)};
                    var binding=Remote(provider.Id);
                    var value=Available(provider.Id,binding,()=>wallet.Balance);
                    var pending=PendingCount(provider.Id);
                    return new {provider,groupCount=counts.GetValueOrDefault(provider.Id),wallet=new {wallet.Missing},
                        available=new {value.Amount,value.Source,pending,remote=binding==null?null:new {binding.State},webSite=WebAccount(provider.Id)?.Address}};
                }).ToArray();
            return new {accounts,overview=Array.Empty<Summary>()};
        }
    }
}
