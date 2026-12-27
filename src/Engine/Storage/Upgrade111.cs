namespace Deck;

public sealed partial class Ledger
{
    const string Upgrade111="""
        CREATE TABLE receipt_run(id TEXT PRIMARY KEY,provider TEXT NOT NULL,period TEXT NOT NULL REFERENCES wallet_period(id),
            account TEXT NOT NULL,binding TEXT NOT NULL,mode TEXT NOT NULL,state TEXT NOT NULL,due INTEGER NOT NULL,
            firstAt INTEGER NOT NULL,through INTEGER NOT NULL,started INTEGER,issue TEXT);
        CREATE INDEX receipt_deadline ON receipt_run(state,due);
        CREATE UNIQUE INDEX active_receipt ON receipt_run(account) WHERE state='running';
        CREATE UNIQUE INDEX queued_receipt ON receipt_run(period,binding) WHERE state='queued';
        CREATE TABLE receipt_signal(period TEXT REFERENCES wallet_period(id),revision INTEGER,report TEXT NOT NULL UNIQUE,
            attempt TEXT NOT NULL REFERENCES receipt_run(id),gross TEXT NOT NULL,PRIMARY KEY(period,revision)) WITHOUT ROWID;
        CREATE INDEX receipt_attempt ON receipt_signal(attempt);
        CREATE TABLE receipt_evidence(id TEXT PRIMARY KEY,period TEXT NOT NULL REFERENCES wallet_period(id),account TEXT NOT NULL,
            source TEXT NOT NULL,reference TEXT NOT NULL,at INTEGER NOT NULL,report TEXT,revision INTEGER NOT NULL,data TEXT NOT NULL,
            UNIQUE(account,source,reference));
        CREATE INDEX receipt_date ON receipt_evidence(period,at);
        PRAGMA user_version=111;
        """;
    void RecoverReceipts()
    {
        Run("UPDATE receipt_run SET state='interrupted',issue='上次核对中断，请手动重查' WHERE state='running'");
    }
}
