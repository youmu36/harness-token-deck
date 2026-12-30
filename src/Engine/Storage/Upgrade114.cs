namespace Deck;

public sealed partial class Ledger
{
    const string Upgrade114="""
        CREATE TABLE book_entry(seq INTEGER PRIMARY KEY AUTOINCREMENT,period TEXT NOT NULL,id TEXT UNIQUE NOT NULL,
            axis TEXT NOT NULL,amount TEXT NOT NULL,occurred INTEGER,stamp INTEGER NOT NULL,kind TEXT NOT NULL,original TEXT);
        CREATE INDEX book_period ON book_entry(period,seq);
        CREATE TABLE book_file(space TEXT,wallet TEXT,id TEXT,data TEXT NOT NULL,
            PRIMARY KEY(space,wallet,id)) WITHOUT ROWID;
        PRAGMA user_version=114;
        """;
    bool booksReady;

    // Early 114 builds kept classified remote deposits in wallet_day but never initialized book credit.
    // Preserve any deliberately edited amount. Repair the local opening only, without publishing old income.
    void RestoreDeviceCredit()
    {
        foreach(var row in Rows("""
            SELECT p.id FROM wallet_state s JOIN wallet_period p ON p.id=s.activePeriod
            WHERE p.kind='remote' AND NOT EXISTS (
                SELECT 1 FROM book_entry b WHERE b.period=p.id AND b.axis='credit')
            """))
        {
            var id=(string)row[0]!;
            var amounts=DeviceAmounts(id);
            if(amounts.Credit!=0)continue;
            var credit=StreamRows("SELECT data FROM wallet_day WHERE period=$0",default,id)
                .Sum(r=>Unpack<WalletDay>(r[0]).Credit);
            if(credit!=0)Put("book:"+id,amounts with {Credit=credit});
        }
        Put("book-credit-ready",true);
    }

    void UpgradeBooks()
    {
        Run(Upgrade114);
        Put("book-credit-ready",true);
        foreach(var row in Rows("SELECT provider FROM wallet_state"))
        {
            var provider=(string)row[0]!;
            var state=Period(provider);
            var local=WalletOf(provider);
            var days=Rows("SELECT data FROM wallet_day WHERE period=$0",state.Id).Select(r=>Unpack<WalletDay>(r[0])).ToArray();
            var mine=new BookAmounts(state.Remote?days.Sum(d=>d.Credit):local.Credit,state.Remote?days.Sum(d=>d.Estimate):local.Spent);
            Put("book:"+state.Id,mine);
            // Preserve the exact pre-upgrade projection, including payment classifications and pending charges.
            var prior=Snapshot(provider);
            Put("book-before:"+state.Id,new {Prior=prior,Link=ActiveLink(state),Sources=Rows(
                "SELECT device,lineage,sequence,commitId FROM sync_heads WHERE space=$0",syncSpace)});
        }
    }
}
