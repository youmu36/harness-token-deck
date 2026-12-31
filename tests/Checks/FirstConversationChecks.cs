using Deck;
using Deck.Sources;
using System.Text.Json;
using static System.IO.Path;

static class FirstConversationChecks
{
    public static void Run(string root, Action<bool,string> check, Action<Action,string> reject)
    {
        var time = new ManualClock();
        time.Set("2026-12-23T12:00:00Z");
        const string source = "Codex";
        var profile = Combine(root,"new-profile");
        Directory.CreateDirectory(profile);
        using(var pending=new Ledger(Combine(root,"manual-before-codex"),time))
        {
            check(Locations.Locate(source,profile,_=>null)==null,"do not automatically enable absent installations");
            var expected=Combine(profile,".codex");
            pending.Configure(source,expected,true,false,true);
            pending.Scan();
            check(!Directory.Exists(expected) && pending.Get(source).Status=="等待首次对话",
                "manual registration before Codex creates the profile does not write to it");
            pending.Configure(source,Combine(expected,"sessions"),true,true);
        }
        var home = Scenario.Folder(profile,".codex");
        var sessions = Combine(home,"sessions");
        var book = Combine(root,"first-book");
        var since = time.GetUtcNow().ToUnixTimeMilliseconds();
        check(Locations.Locate(source,profile,_ => null)==sessions && !Directory.Exists(sessions),
            "empty Codex home is located without creating a directory");
        check(Locations.Locate(source,profile,_ => "relative")==null, "invalid override does not fall back");
        var alternate = Scenario.Folder(root,"custom-profile");
        check(Locations.Locate(source,profile,_=>alternate)==null,"empty unrelated override cannot silently enable collection");
        File.WriteAllText(Combine(alternate,"config.toml"),"");
        check(Locations.Locate(source,profile,_ => alternate)==Combine(alternate,"sessions"),"custom Codex profile before first session");
        Directory.CreateDirectory(Combine(alternate,"sessions"));
        check(Locations.Locate(source,profile,s=>s=="CODEX_HOME"?alternate:null)==Combine(alternate,"sessions"),
            "CODEX_HOME overrides user profile");
        using (var db = new Ledger(book,time))
        {
            reject(()=>db.Configure(source,Combine(home,"typo"),true,false,true),"reject arbitrary missing paths");
            db.LocateFirstRun(profile,_ => null);
            db.Scan();
            check(db.Get(source) is {Reviewed:true,Paused:false,Behind:false,Status:"等待首次对话"} &&
                db.Plan(source).Files==0 && !Directory.Exists(sessions),"empty first launch and backfill");
            db.Configure(source,home,true,false,true);
            check(db.Get(source).Root==sessions,"profile selection is restricted to session logs");
        }

        string Row(long delta,string type,object payload)=>JsonSerializer.Serialize(new{timestamp=since+delta,type,payload});
        string[] Turn(long delta,string id) => [
            Row(delta,"turn_context",new{turn_id=id,model="m"}),
            Row(delta+500,"token_usage_record",new{turn_id=id,response_id=id,
                usage=new{input_tokens=60,cached_input_tokens=30,output_tokens=20}})
        ];
        time.Step(20);
        string job;
        using (var db = new Ledger(book,time))
        {
            db.Scan();
            var path=Combine(Directory.CreateDirectory(sessions).FullName,"first.jsonl");
            File.WriteAllLines(path,[Row(-10000,"session_meta",new{id="one",source="vscode",originator="codex_desktop"}),
                ..Turn(-5000,"old"),..Turn(-100,"cross"),..Turn(1000,"first"),..Turn(2000,"second")]);
            db.Run("CREATE TEMP TRIGGER fail BEFORE INSERT ON speed_dirty BEGIN SELECT RAISE(ABORT,'test'); END");
            db.Scan();
            check(db.Get(source).Behind && db.One("SELECT 1 FROM seen UNION ALL SELECT 1 FROM checkpoints UNION ALL SELECT 1 FROM facts UNION ALL SELECT 1 FROM buckets UNION ALL SELECT 1 FROM file_stamps UNION ALL SELECT 1 FROM speed_input")==null,
                "speed failure rolls back live facts, stamps, totals and cursor");
            job=db.Plan(source).Id;
            reject(()=>db.Import(job),"failed historical write is resumable");
            check(db.PendingImport(source) is {Index:0,Count:0},"failed import progress does not advance");
        }
        using (var db = new Ledger(book,time))
        {
            db.Scan();
            check(db.Get(source).Since==since && db.Usage(source,false,null,false).Total is {Count:2,Output:40} &&
                (long?)db.One("SELECT missing FROM speed_input WHERE output=0 AND ms=0")==2,
                "live replay preserves activation and both outputs without inferring speed from 500ms log intervals");
            check(db.Import(job)==1 && db.PendingImport(source)==null,"resume original frozen history and skip cross-boundary use");
            db.Scan(true);
            check(db.Import(db.Plan(source).Id)==0 && db.Usage(source,false,null,false).Total.Count==3 &&
                (long?)db.One("SELECT count(*) FROM branches")==1 && db.One("PRAGMA quick_check") as string=="ok",
                "replay and repeated import are idempotent");
        }
    }
}
