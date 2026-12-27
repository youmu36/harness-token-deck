using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    sealed class Contributions
    {
        public long? Branch;
        public string? Session,Version,Group;
        public readonly Dictionary<BucketId,Totals> Hours=[];
        public readonly Dictionary<string,Wallet> Wallets=[];
        public readonly Dictionary<string,WalletPeriod> Periods=[];
        public readonly Dictionary<(string Period,string Day),WalletDay> Days=[];
    }

    void FlushBatch(Contributions batch)
    {
        FlushHours(batch);
        foreach(var (provider,wallet) in batch.Wallets)SaveWallet(provider,wallet,true);
        batch.Wallets.Clear();
        foreach(var (key,day) in batch.Days)
        {
            SaveDay(key.Period,key.Day,day);
            walletTotals.Remove(key.Period);
        }
        batch.Days.Clear();
    }

    // The fact, projections and any live wallet debit belong to the caller's transaction.
    void Contribute(Fact f,int sign,Contributions batch)
    {
        UsageContribution.Apply(HourBucket(f,batch),f,sign);
        SpeedContribution(f,sign,batch);
        ApplyWallet(f,sign,batch);
    }
}
