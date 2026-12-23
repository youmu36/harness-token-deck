using Deck;
using Deck.Sources;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using ZstdSharp;
using static System.IO.Path;

// Optional compatibility lane. Only this test process redirects the Windows provider.
if (args is ["--sqlite", var library])
{
    var handle = System.Runtime.InteropServices.NativeLibrary.Load(GetFullPath(library));
    System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(
        typeof(SQLitePCL.SQLite3Provider_winsqlite3).Assembly,
        (name, _, _) => name is "winsqlite3" or "winsqlite3.dll" ? handle : IntPtr.Zero);
}
var dir = Combine(GetFullPath(".verify"), "case-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
string Make(string name) => Directory.CreateDirectory(Combine(dir, name)).FullName;
string Fixture(string name) => Combine(AppContext.BaseDirectory, "fixtures", name);
int checks = 0;
void Assert(bool result, string title)
{
    if (!result) throw new Exception("FAIL: " + title);
    Console.WriteLine($"{++checks} OK {title}");
}
void Reject(Action action, string title)
{
    try { action(); } catch (Exception e) when (e is InvalidDataException or IOException or SqliteException) { Assert(true, title); return; }
    throw new Exception("Not rejected: " + title);
}
var time = new ManualClock();
int reads = 0;
using var signal = new ManualResetEventSlim(true);
await using (var clock = new ScanClock(time, _ => { Interlocked.Increment(ref reads); signal.Wait(); return "ok"; }))
{
    clock.Request(false); await clock.Completion;
    time.Step(8); clock.Request(false); Assert(reads == 1, "no early scan");
    time.Step(10); var r = clock.Request(); await clock.Completion; time.Step(.4);
    Assert(clock.Request().Deadline == r.Deadline && reads == 2, "manual debounce");
    time.Step(11.6); clock.Request(false); Assert(reads == 2, "cancel old deadline");
    time.Step(18); signal.Reset(); var due = clock.Request(false); time.Step(2);
    var duplicate = clock.Request(); signal.Set(); await clock.Completion;
    Assert(reads == 3 && due == duplicate, "single flight");
}
var totals = new Totals(); totals.Add(new(100,90,0,100),1000,null,null); totals.Add(new(900,0,0,90),9000,null,null);
Assert(totals.Rate == 9 && totals.Tps == 19 && totals.Unknown == 2, "weighted metrics");
var q = new Quote("USD", 1000000, new(2, .2m, 1, 10));
Assert(q.Cost(new(900000,800000,0,100000),1) == 1.36m, "standard workload");
Assert((q with { Final = true }).Cost(new(1000000,0,300000,0),3) == 1.7m, "cache creation and final price");
Assert(q.Cost(new(100,null,0,1),1) == null && q.Cost(new(100,0,0,1),0) == 0, "unknown vs free");
var root = Make("ledger"); var codex = Make("codex"); var dsh = Make("dsh"); var claude = Make("claude"); var work = Make("work"); var z = Make("zcode");
time.Set("2026-08-01T00:00:00Z");
using (var db = new Ledger(root, time))
{
    var sqliteVersion = (string)db.One("SELECT sqlite_version()")!;
    Console.WriteLine($"SQLite {sqliteVersion}");
    if (args.Length > 0 && Version.Parse(sqliteVersion) >= new Version(3,35))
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
    void Add(string id,string raw="test") => db.Commit(db.Get("Codex"),"test",new(new(),[new(id,raw,"gpt-t",db.Now,new(1000000,0,0,0))],false,0),false,null);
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
using (var db = new Ledger(Make("retention"), time))
{
    time.Set("2026-12-16T00:00:00Z");
    var live = Make("live"); db.Configure("WorkBuddy",live,true,false,true);
    db.Create(new("x","X","USD"),10); db.Model("m","待分组",q);
    var v=db.Publish("x","v",1,["m"]); db.Switch("WorkBuddy",v.Id);
    var history = db.PublishedStats(new()); var analysis = db.PublishedStats(new(Analysis:true,IncludeToday:true));
    Assert(history.From=="2026-12-09" && history.To=="2026-12-15" && analysis.From=="2026-12-10" && analysis.To=="2026-12-16", "distinct analysis and history dates");
    var src = db.Get("WorkBuddy");
    var at = db.Now;
    void Insert(string id,long ms) => db.Commit(src,"fixture",new(new(),[new(id,"session","m",ms,new(900000,800000,0,100000),5000)],false,0),false,null);
    db.Run("CREATE TEMP TRIGGER fail_checkpoint BEFORE INSERT ON checkpoints BEGIN SELECT RAISE(ABORT,'test'); END");
    Reject(()=>Insert("a",at),"checkpoint failure");
    Assert(db.WalletOf("x").Balance==10 && (long)db.One("SELECT count(*) FROM seen")! == 0, "fact, wallet and cursor rollback");
    db.Run("DROP TRIGGER fail_checkpoint"); Insert("a",at); Insert("b",at+60000); time.Step(120);
    var p = db.Preview(new("WorkBuddy",v.Id,From:at,Until:at+60000));
    Assert(p.Count==0 && p.Skipped==1, "minute is half open, no-op skipped");
    db.Model("m","待分组",null); Assert(db.Compare(v.Id,"m",new(900000,800000,0,100000))==1.36m,"frozen version after quote removal");
    db.Save(db.Settings with { Offset=-420 }); Insert("late",at+1);
    Assert((long)db.One("SELECT count(*) FROM facts WHERE day='2026-12-16'")! == 3, "original timezone on late response");
    db.Save(db.Settings with { Offset=480 });
    var f = new Filter(Mode:"month",Month:"2026-12",Hours:true,DetailDay:"2026-12-16",IncludeToday:true);
    var before = db.PublishedStats(f).Total; time.Step(8*86400); db.Scan();
    Assert((long)db.One("SELECT count(*) FROM facts")! == 0 && db.PublishedStats(f).Hours.Count==1,"hour retention");
    time.Step(23*86400); db.Scan(); Insert("a",at);
    var after = db.PublishedStats(f);
    Assert(after.Hours.Count==0 && after.Total.Total == before.Total && after.Total.Cost["USD"]==4.08m && after.Total.Components.Sum()==4.08m && after.Total.Tps==before.Tps && after.Total.Rate==before.Rate, "daily retention, preserved identity and weighted evidence");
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
    var tier = q with {Threshold=1000000,Above=new Rates(3,2,1,1),StartMinute=1380,EndMinute=120,Peak=new Rates(5,4,3,2)};
    Assert(tier.Cost(new(1000000,0,0,0),1,120)==2 && tier.Cost(new(1000001,0,0,0),1,121)==3.000003m && tier.Cost(new(1000000,0,0,0),1,0)==5 && tier.Cost(new(1000000,0,0,0),1)==null,"strict tier and overnight pricing");
}

time.Set("2026-12-09T23:50:00+08:00");
using (var db = new Ledger(Make("edges"),time))
{
    var path = Make("input");
    foreach (var s in new[]{"Codex","WorkBuddy"}) db.Configure(s,path,true,false,true);
    db.Create(new("a","USD","USD"),9007199254740993.0123456789m);
    db.Create(new("b","other","USD"),20);
    db.Model("m","待分组",q);
    var a = db.Publish("a","v",1,["m"]); var b = db.Publish("b","v",2,["m"]);
    db.Switch("Codex",a.Id); db.Switch("WorkBuddy",a.Id);
    void Add(string id,string source="Codex",bool missing=false) => db.Commit(db.Get(source),"x",new(new(),
        [new(id,"raw","m",db.Now,missing?new(10000,null,0,900):new(100,90,0,100),missing?9000:1000)],false,0),false,null);
    Add("old"); time.Step(900); Add("new"); time.Step(60); Add("unknown",missing:true);
    var first = db.Branches("Codex").Last(); var last = db.Branches("Codex").First();
    time.Set("2026-12-16T10:00:00+08:00");
    var branches=db.Branches("Codex");
    Assert(first.Session==last.Session && !branches.Last().Eligible && branches.First().Eligible,"P-03 per-branch eligibility");
    Reject(()=>db.Preview(new("Codex",b.Id,[first.Id,last.Id])),"reject mixed scope");
    var subset=db.PublishedStats(new(Analysis:true,IncludeToday:true)).Groups[a.GroupId].Priced;
    Assert(subset is { Count:1, Rate:90, Tps:100, Total:200 },"A-03 only priced observations contribute");
    var stale=db.Preview(new("Codex",b.Id,[last.Id]));
    var p=db.Preview(new("Codex",b.Id,[last.Id]));
    db.Confirm(p.Id); Reject(()=>db.Confirm(stale.Id),"P-04 changed old value");
    Assert(!db.PublishedStats(new(Analysis:true,IncludeToday:true)).Groups[a.GroupId].Cost.ContainsKey("USD"),"last priced member removed does not invent free usage");
    var before=db.WalletOf("a").Balance;
    db.Fund("large","a",.1m,.2m,68.000000001m,"CNY");
    Reject(()=>db.Adjust("a",before,0),"stale calibration rejected");
    Assert(db.WalletOf("a").Balance==before+.3m,"decimal adjustment and payment");
    var report=db.Wallets();
    Assert(report.Overview.Single(x=>x.Currency=="CNY") is {Balance:null,Day:null,Month:null,Paid:68.000000001m}
        && report.Overview.Single(x=>x.Currency=="USD") is {Day:null, Paid:null, MonthMissing:1},"W-04 payment-only currency has no quota");
    var file=Combine(dir,"incompatible.deck");
    db.Backup(file);
    using(var broken = new SqliteConnection($"Data Source={file};Pooling=False"))
    {
        broken.Open();using var cmd=broken.CreateCommand();cmd.CommandText="DROP TABLE audit";cmd.ExecuteNonQuery();
    }
    Reject(()=>Ledger.Restore(file,Combine(dir,"rejected")),"incompatible structure");
    Assert(!Directory.EnumerateDirectories(dir,"rejected*").Any(),"no staging residue on restore failure");
    Add("one"); time.Step(240); Add("two","WorkBuddy"); time.Step(240); db.Scan();
    Assert(db.Movements("a").Count(m=>m.Kind=="本地消费")==2,"W-02 settled Codex branches despite active WorkBuddy");
    time.Step(240);
    File.WriteAllLines(Combine(path,"backlog.jsonl"),Enumerable.Range(1,501).Select(n=>
        $$$$"""{"sessionId":"s","id":"w{{{{n}}}}","requestModelId":"other","timestamp":1788220801000,"providerData":{"rawUsage":{"prompt_tokens":25,"completion_tokens":10}}}"""));
    db.Scan();Assert(db.Get("WorkBuddy").Behind && db.Movements("a").Count(m=>m.Kind=="本地消费")==2 && db.Movements("b").Length==1,"W-02 backlog limited to provider");
    db.Scan();db.Scan();
    Assert(db.Movements("a").Count(m=>m.Kind=="本地消费")==3,"W-02 settle once per branch");
}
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
        db.Commit(db.Get("Codex"),delta.ToString(),new(new(),[new("r"+delta,"s","m",at+delta*1000,new(10,3,0,1))],false,0),false,null);
    Assert(db.ReadMonitor("Codex",null).Sessions.Single().Serial==1 && db.Branches("Codex").Single().Serial==1,"late branch merge preserves session number");
    Assert(db.Branches("Codex").Single().First==at && db.Usage("Codex",false,null,false).Total.Count==3,"out-of-order bridge joins both branches");
}
using(var db=new Ledger(Make("remote"),time))
{
    db.Create(new("p","Provider","USD"),20);
    var b=db.Bind("p","New API","https://example.invalid","42");
    using var http=new HttpClient(new FakeSite(Fixture));
    var api=new RemoteClient(http,_=>"sample");
    Assert(await api.Query(b,default)==new Reading(0,1.97531m,1.02469m,500000),"New API separate public unit, quota and cumulative");
    Assert((await api.Query(b with {Kind="sub2api",User=null},default)).Balance==1.2345678901239m,"sub2api balance, never remaining");
    Assert((await api.Query(b with {Kind="DeepSeek",Address="https://api.deepseek.com",User=null},default)).Balance==3.89m,"DeepSeek currency matched");
    db.Observe(b,new(db.Now,20,10));time.Step(60);
    db.Observe(b,new(db.Now,75,10));
    var inc=db.Observations("p").First().Observation;
    Account Account()=>db.Wallets().Accounts.Single();
    Assert(inc.Net==55 && Account().Available is {Amount:75,Pending:0} && Account().Paid["USD"]==55 && Account().Credit==55,"W-03 default recharge, balance immediately available");
    db.Annotate(inc.Id,new("混合",50));
    Assert(Account().Credit==50 && Account().Paid["USD"]==50 && Account().Available.Amount==75,"W-03 mixed credit, gift and default payment");
    db.Annotate(inc.Id,new("赠送"));
    Assert(Account().Credit==0 && Account().Paid.Count==0 && Account().Wallet.Balance==75 && Account().Wallet.Gift==55 && Account().Available.Amount==75,"W-03 revise gift without adding balance");
    db.Fund("manual","p",55,0,68,"CNY");
    db.Annotate(inc.Id,new("关联",Link:"manual"));
    db.Fund("manual","p",55,0,60,"CNY");
    Assert(Account().Credit==55 && Account().Paid["CNY"]==60 && Account().Available.Amount==75 && Account().Wallet.Balance==75,"W-04 linked payment counted once");
    var next=db.Bind("p","New API","https://example.invalid","42");
    time.Step(1);db.Observe(b,new(db.Now,300));
    Assert(Account().Available.Remote!.Last==null && Account().Available.Source=="本地估算","W-01 ignore delayed previous binding");
    db.Observe(next,new(db.Now,20,10));time.Step(1);
    db.Observe(next,new(db.Now,73,12));db.Observe(next,new(db.Now,73,12));
    Assert(db.Observations("p").Count(x=>x.Observation.Binding==next.Id)==2 && db.Observations("p").First().Observation is {Net:55,Debit:2},"R-05 monotone cumulative and repeat");
    time.Step(1);db.Observe(next,new(db.Now,126,3));
    Assert(db.Observations("p").First().Observation is {Net:null,Debit:null} && Account().Credit==110,"R-05 counter reset starts a fresh baseline");
    int tries=0;
    await using var remoteClock=new BalanceClock(db,time,(_,_)=>++tries<4?Task.FromException<Reading>(new TimeoutException()):Task.FromResult(new Reading(0,84)));
    await remoteClock.Refresh("p");
    time.Step(14);remoteClock.Tick();await remoteClock.Wait();
    Assert(tries==1 && Account().Available.Amount==126,"R-02 retry retains remote");
    time.Step(1);remoteClock.Tick();await remoteClock.Wait();time.Step(15);remoteClock.Tick();await remoteClock.Wait();
    Assert(tries==3 && Account().Available is {Amount:130,Source:"本地回退"},"R-01 two retries then fallback");
    time.Step(270);remoteClock.Tick();await remoteClock.Wait();
    Assert(tries==4 && Account().Available.Amount==84,"R-02 recovery on original cycle");
    var range=db.Reconcile("p",db.Now-10000,db.Now,12,true);
    db.Reconcile("p",range.From,range.Until,12,true);
    Assert(db.Reconciliations("p").Length==1,"interval idempotence");
    Reject(()=>db.Reconcile("p",range.From-1,range.Until,1,true),"overlapping debit");
    var backup=Combine(dir,"accounts.deck");
    db.Backup(backup); Ledger.Restore(backup,Combine(dir,"accounts-copy"));
    using var copy=new Ledger(Combine(dir,"accounts-copy"));
    Assert(copy.Bindings().Length==0 && copy.Observations("p").Length==db.Observations("p").Length,"D-03 preserve evidence, require rebind");
}
using(var db=new Ledger(Make("ratios"),time))
{
    db.Create(new("p","P","USD"),20);
    db.Bind("p","New API","https://example.invalid","42");
    db.Configure("Codex",files,true,false,true);
    db.Model("m","待分组",q);
    var v=db.Publish("p","standard",1,["m"]); db.Switch("Codex",v.Id);
    db.Link("p","standard","group",false);
    int requests=0;
    using var wait=new ManualResetEventSlim();
    await using var clock=new FactorClock(db,time,(_,_,_)=>{requests++;wait.Wait();return Task.FromResult(new SiteRatio("group",requests==1?.8m:0m));});
    await clock.Check("p","standard");Assert(requests==0,"R-03 disabled group");
    db.Link("p","standard","group",true);
    void Activity(string key)=>db.Commit(db.Get("Codex"),"x",new(new(),[new(key,"s","m",db.Now,new(1000000,0,0,0))],false,0),false,null);
    Activity("1");time.Step(1);
    var first=clock.Check("p","standard");var second=clock.Check("p","standard");
    wait.Set();await first;await second;
    var updated=db.Version(db.Get("Codex").Version!);
    Assert(requests==1 && updated.Number==2 && updated.Factor==.8m && db.WalletOf("p").Balance==18,"R-04 single flight and forward-only rate");
    time.Step(1801);clock.Tick();await clock.Wait();
    Assert(requests==1,"R-03 dormant group");
    Activity("2");clock.Tick();await clock.Wait();
    Assert(requests==2 && db.Get("Codex").Version==updated.Id && db.WalletOf("p").Balance==16.4m,"R-04 expired group resumes, invalid ratio ignored");
}
using(var db=new Ledger(Make("periods"),time))
{
    db.Create(new("p","P","USD"));
    db.Bind("p","sub2api","https://example.invalid",null);
    db.Configure("Codex",files,true,false,true);
    db.Model("m","待分组",q);db.Switch("Codex",db.Publish("p","group",1,["m"]).Id);
    db.Commit(db.Get("Codex"),"f",new(new(),[new("1","s","m",db.Now,new(10,2,0,1))],false,0),false,null);
    Reject(()=>db.Save(db.Settings with {Interval=0}),"R-01 reject zero");
    Reject(()=>db.Save(db.Settings with {Interval=6}),"R-01 reject six");
    for(int i=1;i<=5;i++)
    {
        db.Save(db.Settings with {Interval=i});int tries=0;
        await using var clock=new BalanceClock(db,time,(_,_)=>{tries++;return Task.FromException<Reading>(new TimeoutException());});
        await clock.Refresh("p");
        for(int n=0;n<2;n++){time.Step(15);clock.Tick();await clock.Wait();}
        Assert(tries==(i<=2?1:3),"R-01 active retry policy "+i);
    }
}
var legacy=Make("legacy");
using (var db = new Ledger(legacy,time))
{
    var input="m,USD,1000000,2,10,,";
    Assert(db.BatchQuotes(input+"\nbad",false).Last().Error!=null && db.One("SELECT 1 FROM models")==null,"batch validation is read-only");
    Reject(()=>db.BatchQuotes(input+"\nbad",true),"batch quote error prevents partial import");
    Assert(db.BatchQuotes(input,true).Single().Quote!.Prices is {Read:null,Write:0},"batch unknown vs zero");
    db.Create(new("old","兼容账本","USD"),100);
    Scenario.Downgrade(db);
            db.Run("DROP TABLE import_files; DROP TABLE reprice_members; DROP TABLE file_stamps; DROP TABLE calibrations; DROP INDEX provider_time; DROP TABLE price_history; DROP TABLE remote_reports; DROP INDEX branch_pending; DROP INDEX last_activity; DROP TABLE codex_pairs; DROP TABLE actuals; DROP TABLE price_groups; DROP INDEX evidence_page; DROP INDEX movement_page; DROP TABLE imports; DROP TABLE evidence; DROP INDEX money_day; DROP INDEX bucket_provider; PRAGMA user_version=101;");
}
using(var db = new Ledger(legacy,time))
    Assert((long)db.One("PRAGMA user_version")! == 109 && db.WalletOf("old").Balance==100,"101 upgrade preserves ledger");
Continuity.Run(dir,time,q,Assert,Reject);
await PricingChecks.Run(dir,time,q,Assert,Reject);
FieldChecks.Run(dir,time,Assert,Reject);
await ModelImportChecks.Run(dir,time,Assert,Reject);
RevisionChecks.Run(dir,time,Assert,Reject);
FeedbackChecks.Run(dir,time,Assert,Reject);
CodexTimingChecks.Run(dir,Assert);
FirstConversationChecks.Run(dir,Assert,Reject);
StatisticsChecks.Run(dir,Assert);
TrayChecks.Run(dir,time,Assert);
await OptimizationChecks.Run(dir,time,Assert,Reject);
ReleaseChecks.Run(dir,time,Assert,Reject);
Ledger108Checks.Run(dir,time,Assert,Reject);
await Ledger109Checks.Run(dir,Assert,Reject);
WebFactorChecks.Run(Make("web-factors"),Assert,Reject);
await ReportChecks.Run(Make("reports"),time,Assert,Reject);
Console.WriteLine($"{checks} checks passed");
sealed class ManualClock : TimeProvider
{
    DateTimeOffset current = DateTimeOffset.UnixEpoch;
    public override DateTimeOffset GetUtcNow() => current;
    public override long GetTimestamp() => current.UtcTicks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public void Step(double seconds) => current = current.AddMilliseconds(Math.Round(seconds * 1000));
    public void Set(string date) => current = DateTimeOffset.Parse(date);
}




sealed class FakeSite(Func<string,string> fixture):HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel)
    {
        var path=req.RequestUri!.AbsolutePath;
        if(req.Method!=HttpMethod.Get || (req.Headers.Authorization==null)!=(path=="/api/status")) throw new Exception("wrong request");
        var json=path switch
        {
            "/api/status"=>File.ReadAllText(fixture("remote/newapi/status.json")),
            "/api/user/self"=>File.ReadAllText(fixture("remote/newapi/user-self.json")),
            "/v1/usage"=>File.ReadAllText(fixture("remote/sub2api/usage.json")),
            "/user/balance"=>"""{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"60"},{"currency":"USD","total_balance":"3.89"}]}""",
            _=>throw new InvalidDataException()
        };
        return Task.FromResult(new HttpResponseMessage { Content=new StringContent(json) });
    }
}
