namespace Deck;

public sealed partial class Ledger
{
    internal const int SchemaVersion=113;
    // A restored wallet stays available offline. These rows never enter the local debit or publication pipeline.
    const string Upgrade113="""
        CREATE TABLE wallet_peer(period TEXT REFERENCES wallet_period(id),day TEXT,device TEXT,lineage TEXT,
            alias TEXT NOT NULL,data TEXT NOT NULL,PRIMARY KEY(period,day,device,lineage)) WITHOUT ROWID;
        PRAGMA user_version=113;
        """;
}
