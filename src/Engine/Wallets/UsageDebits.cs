using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    void ApplyWallet(Fact f,int sign,Contributions batch)
    {
        if(f.Branch==null || f.Provider==null)return;
        if(!batch.Wallets.TryGetValue(f.Provider,out var w))w=WalletOf(f.Provider);
        batch.Wallets[f.Provider]=w with {Spent=w.Spent+sign*(f.Amount??0),Missing=w.Missing+(f.Amount==null?sign:0)};
    }
}
