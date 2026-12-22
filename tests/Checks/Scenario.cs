using Deck;

static class Scenario
{
    public static void Downgrade(Ledger db)
    {
        db.Run("""
            DROP TABLE branch_archive; DROP TABLE receipt_sources; DROP TABLE session_numbers; DROP TABLE manual_routes; DROP TABLE remote_days;
            DROP INDEX adjustment_day; DROP TABLE route_proof; DROP TABLE dirty; DROP TABLE staged;
            DROP TABLE published; DROP TABLE progress; DROP TABLE speed_input; DROP TABLE speed_dirty;
            DROP TABLE speed_daily; DROP TABLE speed_stage; DROP TABLE staged_sessions; DROP TABLE published_adjustment;
            PRAGMA user_version=106;
            """);
    }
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
