using Deck;
using Deck.Sources;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using ZstdSharp;
using static System.IO.Path;

sealed partial class CheckSuite
{
    void Collection()
    {
        var root = Make("ledger"); var codex = Make("codex"); var dsh = Make("dsh"); var claude = Make("claude"); var work = Make("work"); var z = Make("zcode");
        time.Set("2026-08-01T00:00:00Z");
        using (var db = new Ledger(root, time))
        {
            var sqliteVersion = (string)db.One("SELECT sqlite_version()")!;
            Console.WriteLine($"SQLite {sqliteVersion}");
            if (legacySQLite && Version.Parse(sqliteVersion) >= new Version(3,35))
                throw new Exception("Legacy SQLite was not loaded");
            Reject(() => new Ledger(root), "single writer");
            foreach (var file in Directory.GetFiles(Fixture("codex"))) File.Copy(file, Combine(codex, GetFileName(file)));
            var content = File.ReadAllBytes(Fixture("dsh/session.jsonl"));
            using (var codec = new Compressor()) File.WriteAllBytes(Combine(dsh,"session.jsonl.zstd"), codec.Wrap(content).ToArray());
            File.WriteAllText(Combine(claude,"x.jsonl"), """
                {"type":"assistant","timestamp":"2026-09-01T00:00:20Z","sessionId":"s","message":{"id":"m","model":"claude-4","usage":{"input_tokens":10,"cache_read_input_tokens":80,"cache_creation_input_tokens":10,"output_tokens":20}}}
                """ + "\n");
            File.Copy(Combine(claude,"x.jsonl"), Combine(claude,"copy.jsonl"));
            File.WriteAllText(Combine(work,"x.jsonl"), """
                bad json
                {"sessionId":"s","id":"w","requestModelId":"model","timestamp":1788220801000,"providerData":{"rawUsage":{"prompt_tokens":25,"completion_tokens":10}}}
                """);
            using var zdb = new SqliteConnection($"Data Source={Combine(z,"db.sqlite")};Pooling=False"); zdb.Open();
            using var cmd = zdb.CreateCommand(); cmd.CommandText = File.ReadAllText(Fixture("zcode/schema-native.sql")); cmd.ExecuteNonQuery();
            foreach (var j in JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(Fixture("zcode/terminal-cases.json")))!)
            {
                var fields = j.EnumerateObject().Where(x => x.Name != "expected").ToList();
                cmd.CommandText = $"INSERT INTO model_usage({string.Join(',',fields.Select(x=>x.Name))}) VALUES({string.Join(',',fields.Select(x=>"$"+x.Name))})";
                cmd.Parameters.Clear(); foreach (var f in fields) cmd.Parameters.AddWithValue("$"+f.Name, f.Value.ValueKind == JsonValueKind.Null ? DBNull.Value : f.Value.ToString()); cmd.ExecuteNonQuery();
            }
            cmd.CommandText = "INSERT INTO model_usage(id,session_id,logical_request_id,model_id,status) VALUES('late','s','late','claude-test','running')"; cmd.ExecuteNonQuery();
            foreach (var (s,path) in Rules.Sources.Zip(new[]{claude,codex,work,dsh,z})) db.Configure(s,path,s != "Codex",false,true);
            time.Set("2026-09-01T00:02:00Z"); Console.WriteLine(db.Scan());
            foreach (var s in db.All) Console.WriteLine(s.Name + " " + s.Status);
            Assert(db.Usage("Codex",false,null,false).Total.Count == 5, "Codex native, replay, child and duplicate snapshots");
            Assert(db.Usage("Claude Code",false,null,false).Total.Input == 100, "Claude cache and duplicate copies");
            Assert(db.Usage("WorkBuddy",false,null,false).Total.Count == 0, "partial line");
            var dshResult = db.PublishedStats(new(Source:"DeepSeek Harness",Mode:"month",Month:"2026-08",Hours:true,DetailDay:"2026-08-13")); Assert(dshResult.Total.Count == 2 && dshResult.Total.Total == 23312 && dshResult.Hours.Count == 1 && (long)db.One("SELECT count(*) FROM seen WHERE source='DeepSeek Harness'")! == 2, "compressed DSH");
            Assert(db.Usage("Zcode",false,null,false).Total.Count == 3, "Zcode attempts");
            cmd.CommandText = "UPDATE model_usage SET completed_at=1788220801000,raw_usage_json='{\"inputTokens\":20,\"cacheReadTokens\":80}',status='completed' WHERE id='late'"; cmd.ExecuteNonQuery();
            File.AppendAllText(Combine(work,"x.jsonl"), "\n"); db.Configure("WorkBuddy",work,true,true); db.Scan();
            Assert(db.Usage("WorkBuddy",false,null,false).Total.Count == 0 && db.Usage("Zcode",false,null,false).Models["claude-test"].Input == 100, "pause and pending to terminal");
            db.Configure("WorkBuddy",work,true,false);
            cmd.CommandText = """
                UPDATE model_usage SET status='completed',raw_usage_json='{"inputTokens":100,"cacheReadTokens":40,"totalTokens":100}' WHERE id='unknown-terminal';
                INSERT INTO model_usage(id,session_id,logical_request_id,model_id,status,completed_at,raw_usage_json) VALUES
                ('msg','s','msg','m','completed',1788220802000,'{"format":"messages","inputTokens":20,"cacheReadTokens":80,"cacheWriteTokens":10}'),
                ('all','s','all','grok','completed',1788220802000,'{"inputTokens":100,"cacheReadTokens":80,"totalTokens":100}');
                """;
            cmd.ExecuteNonQuery(); time.Step(60); db.Scan();
            var zusage=db.Usage("Zcode",false,null,false);
            Assert(zusage.Total.Count==7 && zusage.Models["grok"].Input==100 && zusage.Models["m"].Input==110,"Zcode quarantine recovery, Messages vs included cache");
        }
        using (var db = new Ledger(root, time))
        {
            db.Scan(); var w = db.Usage("WorkBuddy",false,null,false).Total;
            Assert(w.Count == 1 && w.Rate == null && db.Usage("Codex",false,null,false).Total.Count == 5, "restart, missing cache, no replays");
            db.Create(new("a","A","USD"),100); db.Create(new("a","A","USD"),100); db.Create(new("b","B","USD"),20);
            db.Model("gpt-t", "待分组", q); var a = db.Publish("a","main",1,["gpt-t"]); var b = db.Publish("b","main",2,["gpt-t"]);
            db.Switch("Codex",a.Id);
            void Add(string id,string raw="test") => db.Live("Codex",new(id,raw,"gpt-t",db.Now,new(1000000,0,0,0)),"test");
            Add("1"); time.Step(479); Add("2"); time.Step(480); Add("3"); time.Step(3599); Add("4"); time.Step(3600); Add("5");
            var branches = db.Branches("Codex").Where(x=>x.Model=="gpt-t").ToArray();
            Assert(branches.Length == 4 && branches[0].Number == 1 && branches[1].Number == 3 && branches[3].Number == 1, "8/60 minute boundaries");
            var preview = db.Preview(new("Codex",b.Id,[branches[0].Id])); time.Step(1); Add("6");
            db.Run("CREATE TEMP TRIGGER abort_test BEFORE INSERT ON changes BEGIN SELECT RAISE(ABORT,'test'); END");
            Reject(()=>db.Confirm(preview.Id),"injected rollback");
            Assert(db.WalletOf("a").Balance == 88 && db.WalletOf("b").Balance == 20,"money rolled back");
            db.Run("DROP TRIGGER abort_test"); db.Confirm(preview.Id); db.Confirm(preview.Id);
            Assert(db.WalletOf("a").Balance == 90 && db.WalletOf("b").Balance == 16 && db.Get("Codex").Version == a.Id, "locked members, idempotent confirmation");
            Assert(db.PublishedStats(new(Analysis:true,IncludeToday:true)).Total.Cost["USD"] == 14, "updated aggregate");
            db.Fund("fund","a",100,0,68,"CNY"); db.Fund("fund","a",100,0,60,"CNY");
            Assert(db.WalletOf("a").Balance == 190 && db.Movements("a").Single().Paid == 60, "payment edit");
            time.Step(480); db.Scan(); db.Scan(); Assert(db.Movements("a").Length == 5 && db.WalletOf("a").Balance==190, "settlement does not double charge");
            var planRoot = Make("past"); File.Copy(Combine(claude,"x.jsonl"), Combine(planRoot,"past.jsonl"));
            db.Configure("Claude Code",planRoot,true,false,true);
            var file = Combine(planRoot,"past.jsonl"); var line = File.ReadAllText(file).Replace("\"m\"","\"backfill\""); File.WriteAllText(file,line);
            var plan = db.Plan("Claude Code"); File.AppendAllText(file,line.Replace("backfill","tail"));
            Assert(db.Import(plan.Id,a.Id) == 1 && (long)db.One("SELECT count(*) FROM facts WHERE branch IS NULL")! == 1, "fixed backfill boundary");
            var backup = Combine(dir,"copy.deck"); db.Backup(backup); var restore = Combine(dir,"restore"); Ledger.Restore(backup,restore);
            using var copy = new Ledger(restore,time); Assert(copy.All.All(s=>s.Paused && !s.Reviewed) && copy.WalletOf("a").Balance == 190,"independent restore");
            Reject(()=>copy.Configure("Codex",codex,true,false),"cannot bypass review");
            Reject(()=>Ledger.Restore(Combine(z,"db.sqlite"),Combine(dir,"wrong")),"reject foreign database");
        }
    }

    void ParserReplay()
    {
        var parserLab=Make("parser");
        var streamPath=Combine(parserLab,"frames.jsonl.zstd");
        using(var codec = new Compressor())
        {
            var frames=System.Text.Encoding.UTF8.GetBytes("""
                {"type":"session","id":"d"}
                {"type":"request/header","data":{"header":{"config":{"model":"m"}}}}
                {"type":"step/turn","data":{"turn":1,"step":2},"time":500}
                {"type":"assistant/attempt","data":{"turn":1,"step":2,"stream":[{"type":"chunk","chunk":{"type":"reasoning-delta","text":"a"},"time":1000}]}}
                """+"\n");
            var end=System.Text.Encoding.UTF8.GetBytes("""
                {"type":"assistant/message","time":6000,"data":{"turn":1,"step":2,"stream":[{"type":"text-chunks","time0":2000,"dt":[500],"texts":["a","b"]}],"usage":{"inputTokens":10,"outputTokens":30}}}
                """);
            File.WriteAllBytes(streamPath,[..codec.Wrap(frames),..codec.Wrap(end)]);
        }
        var dshFile=Reader.Discover("DeepSeek Harness",parserLab,default).Single();
        Assert(Reader.Read("DeepSeek Harness",dshFile,new(),default).Items.Single().Duration==1500,"DSH consecutive frames, latest attempt and packed stream timing");
        var mixed=Combine(parserLab,"mixed.jsonl");
        var lines=File.ReadAllLines(Fixture("codex/desktop.jsonl"));
        File.WriteAllLines(mixed,[lines[0],lines[1],lines[3].Replace("\"info\":{","\"info\":{\"last_token_usage\":{\"input_tokens\":100,\"cached_input_tokens\":40,\"output_tokens\":10},"),lines[2],lines[2].Replace("turn-1","mismatch")]);
        var mixedBatch=Reader.Read("Codex",Reader.Discover("Codex",parserLab,default).Single(),new(),default);
        Assert(mixedBatch.Items.Select(x=>x.Key).Distinct().Count()==1,"Codex legacy followed by native, unrelated turn ignored");
    }

    void LargeLines(string input,string source,long timestamp)
    {
        var path=Combine(input,"large.jsonl");
        string line=JsonSerializer.Serialize(new{id="sample",sessionId="s",timestamp,requestModelId="m",
            providerData=new{rawUsage=new{prompt_tokens=10,completion_tokens=5}}});
        File.WriteAllText(path,"\uFEFF"+line+"\n"+new string('x',8388609)+"\n"+new string(' ',72000)+line);
        var batch=Reader.Read(source,Reader.Freeze(path),new(),default);
        Assert(batch.Items.Count==1 && batch.Invalid==1 && batch.Cursor.Position<new FileInfo(path).Length,
            "8 MiB limit, BOM and incomplete crossing line retain cursor");
        File.AppendAllText(path,"\n");
        var rest=Reader.Read(source,Reader.Freeze(path),batch.Cursor,default);
        Assert(rest.Items.Count==1 && rest.Cursor.Position==new FileInfo(path).Length && rest.Bytes<80000,"append resumes at partial line");
        File.WriteAllText(path,line+"\n");
        var rewrite=Reader.Read(source,Reader.Freeze(path),rest.Cursor,default);
        Assert(rewrite.Items.Count==1&&rewrite.Bytes==new FileInfo(path).Length,"truncation resets byte cursor");
    }

    void ReadBoundaries()
    {
        time.Set("2026-12-16T10:00:00+08:00");
        var live=Make("batch-input");
        using var db=new Ledger(Make("batch"),time);
        db.Configure("WorkBuddy",live,true,false,true);
        var line = "{\"sessionId\":\"s\",\"id\":\"k\",\"requestModelId\":\"model\",\"timestamp\":1788220801000,\"providerData\":{\"rawUsage\":{\"prompt_tokens\":25,\"completion_tokens\":10}}}";
        var path = Combine(live,"batch.jsonl"); File.WriteAllLines(path,Enumerable.Range(0,501).Select(i=>line.Replace("\"k\"",$"\"k{i}\"")));
        var frozen = Reader.Discover("WorkBuddy",live,default).Single(); File.AppendAllText(path,line+"\n");
        var batch = Reader.Read("WorkBuddy",frozen,new(),default);
        var tail = Reader.Read("WorkBuddy",frozen,batch.Cursor,default);
        Assert(batch.More && batch.Items.Count==500 && tail.Items.Count==1 && !tail.More,"bounded batch and fixed tail");
        var plan=db.Plan("WorkBuddy");
        try { db.Import(plan.Id,null,new CancellationToken(true)); throw new Exception("cancellation missing"); }
        catch(OperationCanceledException){Assert(true,"cancel backfill");}
        File.AppendAllText(path,"{\"sessionId\":"); var partial=Reader.Discover("WorkBuddy",live,default).Single();
        var last=Reader.Read("WorkBuddy",partial,tail.Cursor,default);
        Assert(last.Items.Count==1 && last.Cursor.Unchanged(partial) && last.Cursor.Position<partial.Length,"partial line does not use subsequent round budget");
        LargeLines(live,"WorkBuddy",db.Now);
    }

    void ImportRecovery()
    {
        time.Set("2026-12-16T10:30:00+08:00");
        var resume=Make("resume"); var files=Make("range");
        var rangePath=Combine(files,"r.jsonl");
        string Line(int n,long at)=>JsonSerializer.Serialize(new {sessionId="s",id="w"+n,requestModelId="m",timestamp=at,providerData=new {rawUsage=new {prompt_tokens=30,completion_tokens=20}}});
        File.WriteAllLines(rangePath,Enumerable.Range(0,503).Select(n=>Line(n,1788220800000+n)));
        using(var db=new Ledger(resume,time))
        {
            db.Configure("WorkBuddy",files,true,false,true);
            var p=db.Plan("WorkBuddy",from:1788220800001,until:1788220800502);
            db.Run("CREATE TEMP TRIGGER abort_import BEFORE INSERT ON facts WHEN (SELECT COUNT(*) FROM facts)>=499 BEGIN SELECT RAISE(ABORT,'stop'); END");
            Reject(()=>db.Import(p.Id),"interrupt after first import batch");
            Assert(db.PendingImport("WorkBuddy")?.Count==499,"only committed history checkpoints persist");
            File.AppendAllText(rangePath,Line(900,time.GetUtcNow().ToUnixTimeMilliseconds())+"\n");
        }
        using(var db=new Ledger(resume,time))
        {
            var plan=db.PendingImport("WorkBuddy")!;
            Assert(db.Import(plan.Id)==501 && db.PendingImport("WorkBuddy")==null && db.Branches("WorkBuddy").Length==0,"restart frozen half-open backfill without branches");
            db.Scan();db.Scan();
            Assert(db.Usage("WorkBuddy",false,null,false).Total.Count==1,"live tail retained across import");
        }
        using(var db=new Ledger(Make("unordered"),time))
        {
            db.Configure("Codex",files,true,false,true);
            var at=db.Now;
            time.Step(800);
            foreach(var delta in new[]{800,0,400})
                db.Live("Codex",new("r"+delta,"s","m",at+delta*1000,new(10,3,0,1)),delta.ToString());
            Assert(db.ReadMonitor("Codex",null).Sessions.Single().Serial==1 && db.Branches("Codex").Single().Serial==1,"late branch merge preserves session number");
            Assert(db.Branches("Codex").Single().First==at && db.Usage("Codex",false,null,false).Total.Count==3,"out-of-order bridge joins both branches");
        }
    }
}
