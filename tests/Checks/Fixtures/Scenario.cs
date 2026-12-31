using Deck;

static class Scenario
{
    // Synthetic databases only. Keep version boundaries independent of the production migration code.
    public static void Downgrade(Ledger db,int version)
    {
        if(version is <101 or >109 || (long?)db.One("PRAGMA user_version")!=Ledger.SchemaVersion)
            throw new ArgumentOutOfRangeException(nameof(version));
        db.Run("""
            DROP TABLE book_file; DROP TABLE book_credit; DROP TABLE book_spend; DROP TABLE book_entry; DROP TABLE wallet_peer;
            DROP INDEX session_page; DROP INDEX history_window; DROP TABLE sync_identity; DROP TABLE sync_link; DROP TABLE sync_dirty; DROP TABLE sync_outbox;
            DROP TABLE sync_sent_day; DROP TABLE sync_part; DROP TABLE sync_inbox; DROP TABLE sync_cache; DROP TABLE sync_heads; DROP TABLE sync_peer_day; DROP TABLE sync_peer_state;
            DROP TABLE sync_shared; DROP TABLE sync_retired; DROP TABLE sync_exclusion;
            """);
        db.Run("DROP TABLE receipt_signal; DROP TABLE receipt_evidence; DROP TABLE receipt_run");
        db.Run("""
            DROP TABLE frozen_pending; DROP TABLE wallet_entry; DROP TABLE wallet_coverage; DROP TABLE wallet_supplement; DROP TABLE wallet_baseline;
            DROP TABLE wallet_command; DROP TABLE wallet_day; DROP TABLE wallet_state; DROP TABLE wallet_period;
            """);
        if(version<109)db.Run("DROP TABLE branch_archive; DROP TABLE receipt_sources");
        if(version<108)db.Run("DROP TABLE remote_days; DROP TABLE session_numbers; DROP TABLE manual_routes");
        if(version==107)db.Run("""
            CREATE TABLE session_slots(session TEXT PRIMARY KEY,slot INTEGER NOT NULL) WITHOUT ROWID;
            INSERT INTO session_slots SELECT DISTINCT session,1 FROM branches
            """);
        if(version<107)db.Run("""
            DROP INDEX adjustment_day; DROP TABLE route_proof; DROP TABLE dirty; DROP TABLE staged;
            DROP TABLE published; DROP TABLE progress; DROP TABLE speed_input; DROP TABLE speed_dirty;
            DROP TABLE speed_daily; DROP TABLE speed_stage; DROP TABLE staged_sessions; DROP TABLE published_adjustment;
            """);
        if(version<106)db.Run("DROP TABLE import_files; DROP TABLE reprice_members; DROP TABLE file_stamps");
        if(version<105)db.Run("DROP TABLE calibrations; DROP INDEX provider_time");
        if(version<104)db.Run("DROP TABLE price_history; DROP TABLE remote_reports; DROP INDEX branch_pending; DROP INDEX last_activity");
        if(version<103)db.Run("""
            DROP TABLE codex_pairs; DROP TABLE actuals; DROP TABLE price_groups;
            DROP INDEX evidence_page; DROP INDEX evidence_period; DROP INDEX movement_page
            """);
        if(version<102)db.Run("DROP TABLE imports; DROP TABLE evidence; DROP INDEX money_day; DROP INDEX bucket_provider");
        db.Run($"PRAGMA user_version={version}");
    }

    public static readonly Quote Standard = new("USD",1_000_000,new(2,.2m,1,10));

    public static void Live(this Ledger db,string source,Usage item,string path="fixture") =>
        db.LiveBatch(source,[item],path);

    public static void LiveBatch(this Ledger db,string source,List<Usage> items,string path="fixture") =>
        db.Commit(db.Get(source),path,new(new(),items,false,0),false,null);

    public static string Folder(string root,string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;

    public static void Link(this Ledger db,string provider,string group,string remote,bool enabled=false,long tokenId=1,string? tokenMask=null)
    {
        var v=Ledger.Unpack<Edition>(db.Rows("SELECT data FROM versions ORDER BY rowid DESC")
            .First(r=>Ledger.Unpack<Edition>(r[0]) is {} v && v.Provider==provider && v.Group==group)[0]);
        if(db.Remote(provider)==null)db.Bind(provider,"New API","https://"+provider+".invalid","1");
        if(!db.MatchCandidates().Any(x=>x.Group==v.GroupId))db.SetGroupKey(v.GroupId,new("fixture-"+v.GroupId,"••••"));
        db.LinkToken(db.Target(provider,v.GroupId),tokenId,tokenMask,new(remote,v.Factor),enabled,false);
    }
    public static Report PublishedStats(this Ledger db,Filter filter)
    {
        db.Summarize();
        return db.Stats(filter);
    }
}
