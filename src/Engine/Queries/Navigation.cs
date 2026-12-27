using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    public object ReadState(ScanState scan,bool canUninstall,bool customHome)
    {
        lock(gate)return new {sources=All,settings=Settings,scan,home=DatabaseFolder,canUninstall,customHome,
            cloudConnected=syncSpace!=null,now=Now,SettlementRevision,CatalogRevision,HasPending};
    }

    sealed record Header(string Id,string GroupId,string Provider,string Group,decimal Factor);
    public object BalanceCards(CancellationToken cancel=default)
    {
        lock(gate)return StreamRows("SELECT id,data FROM wallets",cancel).Select(row=>
        {
            var id=(string)row[0]!;
            var value=Available(id,Remote(id),()=>Unpack<Wallet>(row[1]).Balance);
            return new {id,value.Amount,value.Source};
        }).ToArray();
    }
    public object Navigation(CancellationToken cancel=default,string? page=null)
    {
        lock(gate)
        {
            bool balances=page is not ("analysis" or "pricing" or "settings");
            var accounts=StreamRows(balances?"SELECT providers.data,wallets.data FROM providers JOIN wallets USING(id)":
                "SELECT data FROM providers",cancel).Select(row=>
            {
                var provider=Unpack<Provider>(row[0]);
                if(!balances && page!="pricing")return (object)new {provider};
                var account=Remote(provider.Id);
                if(!balances)return new {provider,available=new {remote=account==null?null:new {account.Kind}}};
                var value=Available(provider.Id,account,()=>Unpack<Wallet>(row[1]).Balance);
                return new {provider,available=new {value.Amount,value.Source,remote=account==null?null:new {account.Kind}}};
            }).ToArray();
            var versions=StreamRows("""
                SELECT v.data FROM versions v JOIN price_history h ON v.id=h.version
                WHERE h.seq=(SELECT max(seq) FROM price_history WHERE group_id=h.group_id)
                ORDER BY (SELECT min(seq) FROM price_history WHERE group_id=h.group_id)
                """,cancel).Select(row=>Unpack<Header>(row[0])).ToArray();
            var models=page=="pricing"?PoolModels(cancel):page=="analysis"?ModelNames(cancel):[];
            string[] categories=page is "pricing" or "analysis"?Rows("SELECT name FROM categories ORDER BY position").Select(r=>(string)r[0]!).ToArray():[];
            var candidates=balances?Links().Where(Eligible).Select(x=>x.GroupId).ToArray():[];
            return new {accounts,versions,groups=Groups(),models,categories,candidates};
        }
    }
}
