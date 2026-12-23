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
                    if(selected!=null)return (object)new {provider,groupCount=counts.GetValueOrDefault(provider.Id),wallet=new {wallet.Missing},available=Balance(provider.Id,wallet,false)};
                    var binding=Remote(provider.Id);
                    var value=Available(binding,()=>wallet.Balance);
                    var pending=One("SELECT count(*) FROM config WHERE k LIKE 'pending:%' AND v=$0",Pack(provider.Id));
                    return new {provider,groupCount=counts.GetValueOrDefault(provider.Id),wallet=new {wallet.Missing},
                        available=new {value.Amount,value.Source,pending,remote=binding==null?null:new {binding.State},webSite=WebAccount(provider.Id)?.Address}};
                }).ToArray();
            return new {accounts,overview=Array.Empty<Summary>()};
        }
    }

    public object SupplierAuthorization(string provider,CancellationToken cancel)
    {
        lock(gate)
        {
            cancel.ThrowIfCancellationRequested();
            return new {available=Balance(provider,WalletOf(provider),false),links=Links().Where(l=>l.Provider==provider).ToArray()};
        }
    }
    // Wallet cards need charges and paid totals. An opened wallet needs pending entries instead.
}
