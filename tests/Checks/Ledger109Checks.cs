using Deck;
using Deck.Sources;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using static System.IO.Path;

static class Ledger109Checks
{

    public static void Run(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        var time=new ManualClock();
        string Lab(string name)=>Scenario.Folder(root,"109-"+name);
        SeedModels(Lab,time,check);
        Sessions(Lab,time,check);
        CalendarAndMigration(Lab,time,check,reject);
        MeasureMonitor(Lab("perf"),Lab("perf-input"),time,check);
    }

    static void SeedModels(Func<string,string> Lab,ManualClock time,Action<bool,string> check)
    {
        time.Set("2026-12-18T10:00:00+08:00");
        string profile=Lab("home");
        long now=time.GetUtcNow().ToUnixTimeMilliseconds();
        string Seed(string path,params object[] lines)
        {
            var log=Combine(Scenario.Folder(profile,path),"test.jsonl");
            File.WriteAllLines(log,lines.Select(line=>JsonSerializer.Serialize(line)));
            File.SetLastWriteTimeUtc(log,time.GetUtcNow().AddMinutes(-1).UtcDateTime);
            return log;
        }
        var codex=Seed(".codex/sessions",
            new{type="turn_context",timestamp=now-5000,payload=new{model="GPT_5.4"}},
            new{type="turn_context",timestamp=now-8000,payload=new{model="gpt 5.4"}},
            new{type="turn_context",timestamp=now-7*86400000L,payload=new{model="old"}});
        var claude=Seed(".claude/projects",new{type="assistant",timestamp=now-1000,message=new{model="Claude_Sonnet-4",usage="do not read"}});
        var dsh=Seed(".dsh/sessions",new{type="request/header",time=now-1500,data=new{header=new{config=new{model="DeepSeek_V4"}}}});
        var work=Seed(".workbuddy/projects",new{timestamp=now-1000,requestModelId="Kimi K2"},new{timestamp=now-2000,requestModelId="Odd_Model"});
        var zpath=Combine(Scenario.Folder(profile,".zcode/cli/db"),"db.sqlite");
        using(var z=new SqliteConnection($"Data Source={zpath};Pooling=false"))
        {
            z.Open();using var cmd=z.CreateCommand();
            cmd.CommandText=File.ReadAllText(Combine(AppContext.BaseDirectory,"fixtures/zcode/schema-native.sql"))+$"""
                INSERT INTO model_usage(id,model_id,status,completed_at) VALUES('x','Qwen3','completed',{now-12000}),('y','unseen','completed',{now-864000000});
                INSERT INTO model_usage(id,model_id,status,session_id,logical_request_id) VALUES('active','GLM_4.7','running','s','live');
                """;
            cmd.ExecuteNonQuery();
        }
        using(var db=new Ledger(Lab("first"),time))
        {
            db.LocateFirstRun(profile,_=>null);db.Scan();
            var expected=new Dictionary<string,string>{
                ["Claude Code"]=GetDirectoryName(claude)!,["Codex"]=GetDirectoryName(codex)!,
                ["DeepSeek Harness"]=GetDirectoryName(dsh)!,["WorkBuddy"]=GetDirectoryName(work)!,["Zcode"]=zpath};
            foreach(var (name,rootPath) in expected)
            {
                var source=db.Get(name);
                check(source.Reviewed && !source.Paused && source.Root==rootPath && db.LastScan(name)?.Bytes==0,
                    "first launch locates exact path without parsing past usage: "+name);
            }
            var pool=db.Rows("SELECT name,category FROM models").ToDictionary(x=>(string)x[0]!,x=>x[1]);
            check(pool.Count==6 && (string?)pool["gpt-5.4"]=="OpenAI" && (string?)pool["kimi-k2"]=="月之暗面" &&
                (string?)pool["deepseek-v4"]=="DeepSeek" && (string?)pool["qwen3"]=="阿里巴巴" &&
                (string?)pool["odd-model"]=="待分组" && (string?)pool["claude-sonnet-4"]=="Anthropic" &&
                db.One("SELECT 1 FROM facts")==null,"seven-day metadata only, case folding, deduplication and no historical costs");
            check(Rules.Group("GLM_4.5")=="智谱" && Rules.Group("MiniMax M2")=="MiniMax" &&
                Rules.Group("GROK_4")=="xAI" && Rules.Group("gemini-3")=="Google" && Rules.Group("ungpt")=="待分组","built-in family rules");
            File.AppendAllText(codex,JsonSerializer.Serialize(new{type="turn_context",timestamp=now-6*86400000L-36000000,payload=new{model="Manual_Model"}})+"\n"+
                JsonSerializer.Serialize(new{type="turn_context",timestamp=now-6*86400000L-36000001,payload=new{model="TooEarly"}})+"\n"+
                JsonSerializer.Serialize(new{type="turn_context",timestamp=now+1,payload=new{model="TooLate"}})+"\n");
            var cursors=db.Rows("SELECT * FROM checkpoints").Select(row=>JsonSerializer.Serialize(row)).ToArray();
            var scan=db.ScanLocalModels();
            check(scan.Names.Length==7 && scan.Names.Contains("manual-model") && scan.Skipped==0 && scan.Sources.Length==5 &&
                db.One("SELECT 1 FROM models WHERE name='manual-model'")==null && db.One("SELECT 1 FROM facts")==null &&
                cursors.SequenceEqual(db.Rows("SELECT * FROM checkpoints").Select(row=>JsonSerializer.Serialize(row))),
                "manual model scan respects exact calendar boundaries and leaves facts, pool and cursors alone");
            db.AddLocalModels(["manual-model","GPT 5.4","manual_model"],"待分组");
            check(db.One("SELECT category FROM models WHERE name='gpt-5.4'") as string=="OpenAI" &&
                (long)db.One("SELECT count(*) FROM models")! ==7,"manual model import skips existing entries and duplicates");
            db.Category("Anthropic",null);
            time.Step(2);
            File.AppendAllText(claude,JsonSerializer.Serialize(new{type="assistant",timestamp=db.Now,sessionId="s",
                message=new{id="new",model="Claude_XX",usage=new{input_tokens=9,output_tokens=4}}})+"\n");
            db.Scan(true,default);
            check((long)db.One("SELECT count(*) FROM facts")! ==1 && db.One("SELECT category FROM models WHERE name='claude-xx'") as string=="待分组","live append after seeded boundary and a removed built-in group");
            using(var z=new SqliteConnection($"Data Source={zpath};Pooling=false"))
            {
                z.Open();using var cmd=z.CreateCommand();
                cmd.CommandText=$"UPDATE model_usage SET status='completed',completed_at={db.Now},input_tokens=42 WHERE id='active'";
                cmd.ExecuteNonQuery();
            }
            db.Scan();db.Scan();
            check((long)db.One("SELECT count(*) FROM facts WHERE source='Zcode' AND model='glm-4.7'")! ==1 &&
                db.One("SELECT category FROM models WHERE name='glm-4.7'") as string=="智谱","Zcode in-place completion after first discovery collected once");
            db.Configure("Codex",GetDirectoryName(codex)!,true,true);
            check(!db.ScanLocalModels().Names.Contains("manual-model"),"manual scan skips paused sources");
        }
        using(var db=new Ledger(Lab("first"),time))
        {
            db.LocateFirstRun(profile,_=>null);
            check(db.Get("Codex").Paused && !db.Fresh,"reopening preserves disabled sources");
        }
        using(var db=new Ledger(Lab("empty"),time))
        {
            db.LocateFirstRun(Lab("absent"),_=>null);
            check(db.All.All(s=>s.Paused&&!s.Reviewed),"absent sources remain disabled");
        }
    }
    static void Sessions(Func<string,string> Lab,ManualClock time,Action<bool,string> check)
    {
        using(var db=new Ledger(Lab("session"),time))
        {
            db.Configure("Codex",Lab("events"),true,false,true);
            db.Create(new("a","Example","USD"),1000);
            db.Model("gpt-X","OpenAI",new("USD",1000,new(1,1,1,1)));
            var v=db.Publish("a","first",1,["gpt-x"]);db.Switch("Codex",v.Id);
            void Add(string k,string s,long input,long? read,bool compact=false,string model="GPT X")
            {
                db.Live("Codex",new Usage(k,s,model,db.Now,new(input,read,0,1),Compact:compact),"fake");
            }
            Add("1","s",50000,1);time.Step(60);
            Add("2","s",100000,50000);time.Step(60);
            Add("3","s",100000,0,true);time.Step(60);
            Add("4","s",30000,0);Add("5","s",30000,0);time.Step(60);
            Add("6","s",90000,null);time.Step(60);
            var m=db.ReadMonitor("Codex",null);
            check(m.Minutes.TakeLast(5).Select(x=>x?.Flags).SequenceEqual([1,2,4,0,0]),"per-request cache flags, compression wins, unknown reads stay neutral");
            check(m.Sessions.Single() is {Tokens:400006,Unknown:0} && m.Sessions[0].Cost["USD"]==400.006m,"session amount and tokens reuse monitor samples");
            time.Step(510);Add("7","s",1000,0);Add("8","other",100,0,model:"missing");time.Step(61);
            var refreshed=db.ReadMonitor("Codex",m.Selected);
            check(refreshed.Sessions.Single(s=>s.Session==m.Selected).Cost["USD"]==401.007m &&
                refreshed.Sessions.Single(s=>s.Session!=m.Selected) is {Unknown:1,Cost.Count:0} &&
                m.Sessions.Single().Cost["USD"]==400.006m,"incremental cost and missing quote isolated across sessions");
            var target=db.Publish("a","other",2,["gpt-x"]);
            var branch=db.Branches("Codex").Single(b=>b.Number==2);
            var preview=db.Preview(new("Codex",target.Id,[branch.Id]));
            db.Confirm(preview.Id);
            check(db.ReadMonitor("Codex",m.Selected).Sessions.Single(s=>s.Session==m.Selected).Cost["USD"]==402.008m,"repricing invalidates aggregate and chart");
            var filter=new Filter(IncludeToday:true);
            var rows=db.SessionCosts(filter);
            check(rows.Sessions.Length==2 && rows.Sessions.Single(s=>s.Branches.Count==2).Cost["USD"]==402.008m &&
                rows.Unassigned==0 && db.SessionCosts(new()).Sessions.Length==0,"on-demand range and two branches");
            var part=db.SessionCosts(filter with {Provider="a",GroupId=target.GroupId});
            check(part.Sessions.Single().Branches.Single().Value.Cost["USD"]==2.002m,"group filters apply before session aggregation");
            time.Step(9*86400);db.Scan();db.Summarize();db.Compact();
            var old=db.SessionCosts(new(Mode:"30"));
            check(db.One("SELECT 1 FROM facts")==null && old.Sessions.Count()==2 && old.Unassigned==0 &&
                old.Sessions.Single(s=>s.Branches.Count==2).Cost["USD"]==402.008m,"monthly branch totals survive fact compaction exactly once");
            for(int i=0;i<26;i++)Add("extra"+i,"extra"+i,10,0);
            check(db.SessionCosts(filter) is {More:true,Sessions.Length:25} && db.SessionCosts(filter with {Page=1}) is {More:false,Sessions.Length:1},"lazy session pages");
        }
    }
    static void CalendarAndMigration(Func<string,string> Lab,ManualClock time,Action<bool,string> check,Action<Action,string> reject)
    {
        using(var db=new Ledger(Lab("calendar"),time))
        {
            db.Create(new("p","Page","USD"));
            db.Fund("one","p",1,0,null,null);
            var b=db.Bind("p","New API","https://example.invalid","5");
            db.Observe(b,new(db.Now,10,0));time.Step(10);db.Observe(b,new(db.Now,9,1));time.Step(20);db.Observe(b,new(db.Now,9,1));
            var prior=db.Comparisons("p",0).Single();
            time.Step(6*86400);
            check(db.Comparisons("p",0).Length==1,"calibration includes sixth previous accounting day");
            time.Step(86400);
            check(db.Comparisons("p",0).Length==0,"calibration excludes day seven");
            reject(()=>db.Calibrate("p",prior,1,true),"stale seventh-day submission blocked");
            time.Step(30*86400);db.Fund("two","p",2,1,null,null);
            var dates=db.StatementDates("p",false,false);
            check(dates.Length==2 && db.StatementDates("p",true,false).Length==1 &&
                ((Movement[])db.Statement("p",dates[0],false,0)).Single().Id=="two","calendar contains only populated dates and selected flow");
            check(db.StatementDates("p",false,true).Length==2 && db.DiaryMonth("p",dates[1][..7],false).Single().Income==1,"calendar month boundary");
            db.Fund("two","p",3.25m,.15m,5,"CNY",expected:0);
            check(db.WalletOf("p").Balance==4.4m && db.Wallets().Accounts.Single().Paid["CNY"]==5,"manual correction preserves other days and explicit payment");
            db.Category(null,"My models");
            db.Run("INSERT INTO models VALUES('GPT_OLD','My models',$0)",Ledger.Pack(new Quote("USD",1000,new(1,1,1,1))));
            db.Run("INSERT INTO models VALUES('X_Y','My models',NULL),('X-Y','待分组',NULL)");
            db.Configure("Codex",Lab("upgrade-input"),true,false,true);
            db.Switch("Codex",db.Publish("p","legacy",1,["GPT_OLD"]).Id);
            Scenario.Downgrade(db,108);
            db.Run("DELETE FROM categories WHERE name='智谱'");
            // Recreate the empty multi-line table as emitted by a differently checked-out 108 build.
            var ddl=(string)db.One("SELECT sql FROM sqlite_master WHERE name='buckets'")!;
            var other=ddl.Contains("\r\n")?ddl.Replace("\r\n","\n"):ddl.Replace("\n","\r\n");
            db.Run("DROP TABLE buckets; "+other+"; CREATE INDEX bucket_provider ON buckets(provider,day,history)");
            check(ddl!=other && (string?)db.One("SELECT sql FROM sqlite_master WHERE name='buckets'")==other,"fixture crosses LF and CRLF builds");
        }
        using(var db=new Ledger(Lab("calendar"),time))
        {
            check(!db.Fresh && Directory.GetFiles(Lab("calendar"),"before-108-*").Length==1 &&
                db.WalletOf("p").Balance==4.4m && db.One("SELECT 1 FROM categories WHERE name='智谱'")!=null,"108 rollback copy, new categories and unchanged amounts");
            time.Step(2);
            var c=db.Get("Codex");
            db.Commit(c,"fixture",new(new(),[new Usage("request","thread","GPT Old",db.Now,new(1000,0,0,0)) {Turn="1"}],false,0),false,null);
            check((long)db.One("SELECT count(*) FROM models")! ==3 && db.One("SELECT category FROM models WHERE name='gpt-old' AND quote IS NOT NULL") as string=="My models" &&
                db.Version(c.Version!).Quotes.ContainsKey("GPT_OLD") && db.Compare(c.Version!,"gpt-old",new(1000,0,0,0))==1 &&
                db.ReadMonitor("Codex",null).Sessions.Single().Cost["USD"]==1,"unique legacy spelling preserves custom pool, snapshot and group price; ambiguous spellings untouched");
            db.Run("UPDATE codex_pairs SET signature=replace(signature,'gpt-old','GPT_OLD')");
            db.Commit(c,"fixture",new(new(),[new Usage("response","thread","GPT-OLD",db.Now,new(1000,0,0,0)){Turn="1",Response="response"}],false,0),false,null);
            check((long)db.One("SELECT count(*) FROM facts")! ==1 && db.One("SELECT response FROM codex_pairs") as string=="response","legacy Codex pair matched after normalization");
        }
        using(var reopened=new Ledger(Lab("calendar"),time))
        {
            check((long)reopened.One("PRAGMA user_version")! ==Ledger.SchemaVersion && Directory.GetFiles(Lab("calendar"),"before-108-*").Length==1,
                "mixed line endings reopen without a second upgrade");
            reopened.Run("ALTER TABLE buckets ADD COLUMN unexpected TEXT");
        }
        reject(()=>{using var broken=new Ledger(Lab("calendar"),time);},"real DDL differences still prevent startup");
    }

    static void MeasureMonitor(string path,string source,ManualClock time,Action<bool,string> check)
    {
        using var db=new Ledger(path,time);
        db.Configure("Claude Code",source,true,false,true);
        db.Create(new("p","Example","USD"));
        db.Model("claude-x","Anthropic",new("USD",1000,new(1,1,1,1)));
        db.Switch("Claude Code",db.Publish("p","standard",1,["claude-x"]).Id);
        long at=db.Now;
        for(int i=0;i<8;i++)
        {
            time.Step(500);
            var events=Enumerable.Range(500*i,500).Select(k=>new Usage(k.ToString(),"single","Claude_X",at+k*1000,new(900,600,0,100))).ToList();
            db.LiveBatch("Claude Code",events,"fixture");
        }
        time.Step(60);
        var sw=System.Diagnostics.Stopwatch.StartNew();
        var first=db.ReadMonitor("Claude Code",null);
        var cold=sw.Elapsed.TotalMilliseconds;
        var timings=new List<double>();
        for(int i=0;i<25;i++)
        {
            sw.Restart();
            var current=db.ReadMonitor("Claude Code",first.Selected);
            timings.Add(sw.Elapsed.TotalMilliseconds);
            if(current.Sessions.Single().Cost["USD"]!=4000)throw new Exception("monitor drift");
        }
        sw.Restart();
        var report=db.SessionCosts(new(IncludeToday:true));
        var detail=sw.Elapsed.TotalMilliseconds;
        check(report.Sessions.Single().Tokens==4000000 && first.Sessions.Single().Cost["USD"]==4000,
            "4000 requests, no duplicate cost after 25 incremental reads");
        Console.WriteLine($"Monitor test: first {cold:F2} ms, warm median {timings.Order().ElementAt(12):F2} ms, session detail {detail:F2} ms");
        time.Step(600);
        db.Live("Claude Code",new("late","single","Claude_X",at+3999000,new(60000,0,0,100)));
        sw.Restart();
        var resumed=db.ReadMonitor("Claude Code",first.Selected);
        var restore=sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        var rolling=db.Usage("Claude Code",true,null,true);
        check(resumed.Sessions.Single().Tokens==4060100 && resumed.Minutes.Count(m=>m?.Flags==1)==1 &&
            rolling.Total.Total==4060100 && rolling.Total.Cost["USD"]==4060.1m,
            "ten-minute restore includes a late cache bust exactly once in the selected session and rolling totals");
        Console.WriteLine($"4001 requests after idle: monitor {restore:F2} ms, rolling day {sw.Elapsed.TotalMilliseconds:F2} ms");
    }
}
