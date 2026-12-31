using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    AccountHint? CurrentHint(string provider)
    {
        if(Remote(provider) is not {Last:{} reading} b)return null;
        var user=b.Kind switch
        {
            "New API"=>b.User,
            "sub2api 账户"=>reading.AccountId?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _=>null
        };
        if(user==null)return null;
        var site=b.Kind=="New API" && b.Address=="https://long.moyuu.cc"?"https://moyuu.cc":b.Address;
        return new(site,b.Kind,user);
    }

    // Return only the comparison to the UI. An explicit choice is required even for a unique match.
    public WalletOption[] CloudOptions(string provider)
    {
        lock(gate)
        {
            var local=provider.Length==0?null:CurrentHint(provider);
            return DiscoverWallets().Where(w=>provider.Length==0 ||
                    w.Hint==null || local==null || local==w.Hint)
                .Select(w=>
                {
                    var book=SupplierBook(w.WalletId);
                    return new WalletOption(w.WalletId,w.Alias,w.Mode,w.Unit,w.Offset,local!=null && local==w.Hint,
                        w.Values.Length==0,book?.Totals,book?.Split==true);
                })
                .OrderByDescending(w=>w.Matched).ThenBy(w=>w.Alias,StringComparer.Ordinal).ToArray();
        }
    }

    static CloudWallet CombineWallets(IGrouping<string,CloudWallet> group)
    {
        var first=group.OrderByDescending(w=>w.ObservedAt).ThenBy(w=>w.Alias,StringComparer.Ordinal).First();
        Require(group.All(w=>w.Unit==first.Unit && w.Mode==first.Mode && w.AccountRef==first.AccountRef &&
            w.PeriodId==first.PeriodId && w.Cutoff==first.Cutoff && w.Offset==first.Offset),"云钱包身份或期间存在冲突");
        var hints=group.Select(w=>w.Hint).OfType<AccountHint>().Distinct().ToArray();
        Require(hints.Length<=1,"同一云钱包的站点身份不一致");
        var values=group.SelectMany(w=>w.Values).GroupBy(n=>n.Id).Select(g=>
        {
            var value=g.First();
            Require(g.All(v=>v.Field==value.Field && v.Amount==value.Amount && v.Through==value.Through && v.Target==value.Target && v.Parents.SequenceEqual(value.Parents)),
                "同一共享字段版本不一致");
            return value;
        }).OrderBy(n=>n.Id,StringComparer.Ordinal).ToArray();
        var combined=first with {Values=values,Hint=hints.SingleOrDefault()};
        if(first.Mode=="remote")
        {
            var latest=RemoteDays.Latest(group);
            combined=combined with {Balance=latest.Reading?.Balance,ObservedAt=latest.Reading?.ObservedAt??0,
                Scale=latest.Reading?.Scale,CreditPending=latest.CreditPending,SpendPending=latest.SpendPending};
        }
        SharedMerge.Validate(combined);
        return combined;
    }
}
