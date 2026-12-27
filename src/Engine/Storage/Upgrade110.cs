namespace Deck;

public sealed partial class Ledger
{
    const string Upgrade110="""
        CREATE TABLE wallet_period(id TEXT PRIMARY KEY,provider TEXT NOT NULL REFERENCES wallets(id),
            kind TEXT NOT NULL CHECK(kind IN ('local','remote')),startExclusive INTEGER NOT NULL,endInclusive INTEGER,
            accountRef TEXT,unit TEXT NOT NULL,offset INTEGER NOT NULL,data TEXT NOT NULL,
            CHECK(endInclusive IS NULL OR endInclusive>=startExclusive));
        CREATE UNIQUE INDEX active_period ON wallet_period(provider) WHERE endInclusive IS NULL;
        CREATE INDEX period_range ON wallet_period(provider,startExclusive);
        CREATE TABLE wallet_state(provider TEXT PRIMARY KEY REFERENCES wallets(id),activePeriod TEXT NOT NULL REFERENCES wallet_period(id),
            revision INTEGER NOT NULL,readingRevision INTEGER NOT NULL,status TEXT NOT NULL,paidUnit TEXT,policyRevision INTEGER NOT NULL DEFAULT 1);
        CREATE TABLE wallet_baseline(period TEXT PRIMARY KEY REFERENCES wallet_period(id),cutoff INTEGER NOT NULL,
            balance TEXT NOT NULL,credit TEXT NOT NULL,spend TEXT NOT NULL,creditChoice TEXT NOT NULL,
            spendChoice TEXT NOT NULL,data TEXT NOT NULL);
        CREATE TABLE wallet_supplement(id TEXT PRIMARY KEY,period TEXT NOT NULL REFERENCES wallet_period(id),
            axis TEXT NOT NULL,coveredThrough INTEGER NOT NULL,target TEXT NOT NULL,delta TEXT NOT NULL,
            remaining TEXT NOT NULL,createdAt INTEGER NOT NULL,data TEXT NOT NULL);
        CREATE INDEX supplement_range ON wallet_supplement(period,axis,coveredThrough);
        CREATE TABLE wallet_coverage(supplement TEXT REFERENCES wallet_supplement(id),evidence TEXT,
            applied TEXT NOT NULL,revision INTEGER NOT NULL,PRIMARY KEY(supplement,evidence)) WITHOUT ROWID;
        CREATE TABLE wallet_day(period TEXT REFERENCES wallet_period(id),day TEXT,revision INTEGER NOT NULL,
            data TEXT NOT NULL,PRIMARY KEY(period,day)) WITHOUT ROWID;
        CREATE TABLE wallet_command(id TEXT PRIMARY KEY,provider TEXT NOT NULL,kind TEXT NOT NULL,preview TEXT NOT NULL UNIQUE,
            revision INTEGER NOT NULL,result TEXT NOT NULL);
        CREATE TABLE frozen_pending(period TEXT REFERENCES wallet_period(id),source TEXT,branch INTEGER,day TEXT,
            amount TEXT NOT NULL,last INTEGER NOT NULL,PRIMARY KEY(period,source,branch,day)) WITHOUT ROWID;
        CREATE TABLE wallet_entry(kind TEXT,id TEXT,period TEXT NOT NULL REFERENCES wallet_period(id),day TEXT NOT NULL,
            at INTEGER NOT NULL,PRIMARY KEY(kind,id)) WITHOUT ROWID;
        CREATE INDEX wallet_entries ON wallet_entry(period,kind,day,at);
        PRAGMA user_version=110;
        """;

    void Migrate110()
    {
        Run(Upgrade110);
        if(One("SELECT 1 FROM buckets LIMIT 1")!=null)Put("legacy-session-counts",true);
        // Only used by explicit legacy copies. An unverified login is never an opening balance.
        foreach(var row in Rows("SELECT data FROM providers"))
        {
            var provider=Unpack<Provider>(row[0]);
            OpenLocal(provider);
            if(Remote(provider.Id)!=null)RevokeBinding(provider.Id);
        }
        Run("""
            INSERT INTO wallet_entry SELECT 'movement',m.id,s.activePeriod,m.day,0
                FROM movements m JOIN wallet_state s ON s.provider=m.provider;
            INSERT INTO wallet_entry SELECT 'report',r.id,s.activePeriod,r.day,0
                FROM remote_days r JOIN wallet_state s ON s.provider=r.provider;
            INSERT INTO wallet_entry SELECT 'actual',a.id,s.activePeriod,'',a.start
                FROM actuals a JOIN wallet_state s ON s.provider=a.provider;
            """);
        ClearDraft();
    }
}
