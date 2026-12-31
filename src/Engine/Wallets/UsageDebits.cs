namespace Deck;

public sealed partial class Ledger
{
    WalletPeriod RoutePeriod(string provider,Contributions batch)
    {
        if(!batch.Periods.TryGetValue(provider,out var period))batch.Periods[provider]=period=Period(provider);
        return period;
    }

    Fact RouteMoney(Fact f,Contributions batch,bool posted=false)
    {
        if(f.Branch==null)return f with {Settled=true,Role=MoneyRole.History,Period=null};
        if(f.Provider==null)return f with {Settled=true,Role=MoneyRole.EstimateOnly,Period=null};
        var state=RoutePeriod(f.Provider,batch);
        var active=f.U.At>state.Start;
        var period=active?state.Id:One("""
            SELECT id FROM wallet_period WHERE provider=$0 AND startExclusive<$1 AND endInclusive>=$1
            ORDER BY startExclusive DESC LIMIT 1
            """,f.Provider,f.U.At) as string;
        bool charge=active && !state.Remote;
        var role=!charge?MoneyRole.EstimateOnly:f.Amount==null?MoneyRole.LocalMissing:MoneyRole.LocalDebit;
        return f with {Period=period,Role=role,Settled=!charge || posted};
    }
    bool MutableDebit(Fact fact,Contributions batch)
    {
        if(fact.Branch==null || fact.Provider==null ||
            fact.Role is MoneyRole.History or MoneyRole.EstimateOnly)return false;
        var period=RoutePeriod(fact.Provider,batch);
        return !period.Remote && (fact.Period==null || period.Id==fact.Period) && fact.U.At>period.Start;
    }
    void ApplyWallet(Fact f,int sign,Contributions batch)
    {
        if(f.Branch==null || f.Provider==null)return;
        var money=MutableDebit(f,batch);
        var amount=sign*(f.Amount??0);
        var missing=f.Amount==null?sign:0;
        if(f.Period is {} period)
        {
            TrackCharge(f,sign);
            RecordDevice(period,"spend",amount,f.U.At,"usage");
            var key=(period,f.Day);
            if(!batch.Days.TryGetValue(key,out var d))d=DayOf(period,f.Day);
            batch.Days[key]=d with {Requests=d.Requests+sign,Estimate=d.Estimate+amount,Missing=d.Missing+missing,
                Spent=d.Spent+(money?amount:0),Pending=d.Pending+(money && !f.Settled?amount:0)};
        }
        if(!money)return;
        if(!batch.Wallets.TryGetValue(f.Provider,out var w))w=WalletOf(f.Provider);
        batch.Wallets[f.Provider]=w with {Spent=w.Spent+amount,Missing=w.Missing+missing};
    }
}
