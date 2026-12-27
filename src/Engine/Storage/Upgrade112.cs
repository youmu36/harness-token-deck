namespace Deck;

public sealed partial class Ledger
{
    internal const int SchemaVersion=112;
    const string Upgrade112="""
        CREATE INDEX session_page ON session_numbers(started DESC,serial DESC,session);
        CREATE INDEX history_window ON facts(source,at) WHERE branch IS NULL;
        CREATE TABLE sync_identity(space TEXT PRIMARY KEY,device TEXT NOT NULL,lineage TEXT NOT NULL,
            sequence INTEGER NOT NULL,head TEXT,scope INTEGER NOT NULL,settings TEXT NOT NULL,lastSuccess INTEGER NOT NULL);
        CREATE TABLE sync_link(space TEXT,provider TEXT,wallet TEXT NOT NULL,period TEXT NOT NULL,
            localPeriod TEXT NOT NULL,data TEXT NOT NULL,PRIMARY KEY(space,provider),UNIQUE(space,wallet)) WITHOUT ROWID;
        CREATE TABLE sync_dirty(revision INTEGER PRIMARY KEY AUTOINCREMENT,space TEXT NOT NULL,wallet TEXT NOT NULL,
            month TEXT NOT NULL,UNIQUE(space,wallet,month));
        CREATE INDEX dirty_space ON sync_dirty(space,revision);
        CREATE TABLE sync_outbox(space TEXT PRIMARY KEY,scope INTEGER NOT NULL,commitId TEXT NOT NULL,manifest TEXT NOT NULL,dirty TEXT NOT NULL);
        CREATE TABLE sync_sent_day(space TEXT,wallet TEXT,day TEXT,commitId TEXT,
            PRIMARY KEY(space,wallet,day)) WITHOUT ROWID;
        CREATE TABLE sync_part(space TEXT,name TEXT,data BLOB NOT NULL,PRIMARY KEY(space,name)) WITHOUT ROWID;
        CREATE TABLE sync_heads(space TEXT,device TEXT,lineage TEXT,sequence INTEGER NOT NULL,commitId TEXT NOT NULL,
            stamp INTEGER NOT NULL,manifest TEXT NOT NULL,PRIMARY KEY(space,device,lineage)) WITHOUT ROWID;
        CREATE TABLE sync_inbox(space TEXT,device TEXT,lineage TEXT,path TEXT,wallet TEXT,period TEXT,day TEXT,
            stream TEXT,revision INTEGER NOT NULL,data TEXT NOT NULL,
            PRIMARY KEY(space,device,lineage,path,period,day,stream)) WITHOUT ROWID;
        CREATE TABLE sync_cache(space TEXT,device TEXT,lineage TEXT,wallet TEXT,month TEXT,path TEXT NOT NULL,
            PRIMARY KEY(space,device,lineage,wallet,month)) WITHOUT ROWID;
        CREATE TABLE sync_peer_day(space TEXT,device TEXT,lineage TEXT,wallet TEXT,period TEXT,day TEXT,stream TEXT,
            revision INTEGER NOT NULL,data TEXT NOT NULL,PRIMARY KEY(space,device,lineage,wallet,period,day,stream)) WITHOUT ROWID;
        CREATE INDEX peer_wallet ON sync_peer_day(space,wallet,day);
        CREATE TABLE sync_peer_state(space TEXT,device TEXT,lineage TEXT,wallet TEXT,data TEXT NOT NULL,
            PRIMARY KEY(space,device,lineage,wallet)) WITHOUT ROWID;
        CREATE TABLE sync_shared(space TEXT,wallet TEXT,field TEXT,id TEXT,data TEXT NOT NULL,
            PRIMARY KEY(space,wallet,field,id)) WITHOUT ROWID;
        CREATE TABLE sync_retired(space TEXT,device TEXT,lineage TEXT,through TEXT NOT NULL,
            PRIMARY KEY(space,device,lineage)) WITHOUT ROWID;
        CREATE TABLE sync_exclusion(space TEXT,device TEXT,lineage TEXT,source TEXT,first TEXT,last TEXT,
            PRIMARY KEY(space,device,lineage,source,first,last)) WITHOUT ROWID;
        PRAGMA user_version=112;
        """;
    const string ClearSyncState="""
        DELETE FROM sync_identity; DELETE FROM sync_link; DELETE FROM sync_dirty; DELETE FROM sync_outbox;
        DELETE FROM sync_sent_day; DELETE FROM sync_part; DELETE FROM sync_inbox; DELETE FROM sync_cache; DELETE FROM sync_heads; DELETE FROM sync_peer_day; DELETE FROM sync_peer_state;
        DELETE FROM sync_shared; DELETE FROM sync_retired; DELETE FROM sync_exclusion;
        DELETE FROM config WHERE k='active-sync' OR k LIKE 'sync:%';
        """;
}
