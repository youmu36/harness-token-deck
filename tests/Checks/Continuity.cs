using Deck;
using Microsoft.Data.Sqlite;
using Deck.Sources;
using System.Text.Json;
using static System.IO.Path;

static class Continuity
{
    public static void Run(string root, ManualClock time, Quote quote, Action<bool,string> check, Action<Action,string> reject)
    {
        string Make(string name)=>Directory.CreateDirectory(Combine(root,name)).FullName;
        time.Set("2026-12-01T12:00:00+08:00");
        var home=Make("isolated-profile");
        var sources=new Dictionary<string,string>{
            ["Claude Code"]=".claude/projects",["Codex"]=".codex/sessions",["WorkBuddy"]=".workbuddy/projects",
            ["DeepSeek Harness"]=".dsh/sessions",["Zcode"]=".zcode/cli/db/db.sqlite"};
        foreach(var (name,relative) in sources)
        {
            string file=GetFullPath(Combine(home,relative));
            Directory.CreateDirectory(name=="Zcode"?GetDirectoryName(file)!:file);
            if(name=="Zcode")
            {
                using var source=new SqliteConnection($"Data Source={file};Pooling=False");
                source.Open();using var create=source.CreateCommand();
                create.CommandText="CREATE TABLE model_usage(id TEXT)";create.ExecuteNonQuery();
            }
            check(Locations.Locate(name,home,_=>null)==file,"locate "+name);
        }
        var alternate=Make("override");
        check(Locations.Locate("Codex",home,_=>alternate)==null,"invalid override does not pick an unrelated log");
        var logs=Directory.CreateDirectory(Combine(alternate,"sessions")).FullName;
        check(Locations.Locate("Codex",home,s=>s=="CODEX_HOME"?alternate:null)==logs,"CODEX_HOME overrides user profile");
        var path=Make("groups");
        using(var db=new Ledger(path,time))
        {
            db.Configure("Codex",logs,true,false,true);
            db.Create(new("p","alpha","USD"),80,100,20);
            db.Model("m","待分组",quote);
            var v=db.Publish("p","common",1,["m"]);
            db.SetGroupKey(v.GroupId,new("test-reference","••••"));
            File.WriteAllText(Combine(alternate,"config.toml"),"model_provider='local'\n[model_providers.local]\nenv_key='DEMO'\nbase_url='https://example.invalid/v1'");
            File.SetLastWriteTimeUtc(Combine(alternate,"config.toml"),time.GetUtcNow().UtcDateTime);
            string? input="example";
            db.Identify=s=>Locations.Identify(s,n=>n=="DEMO"?input:null,(key,address)=>
                key=="example"&&address=="https://example.invalid/v1"?v.GroupId:null);
            db.Link("p","common","fixed");
            db.Automatic("Codex",true);
            check(db.Get("Codex").Version==v.Id && db.MatchCandidates().Length==1,"unique group selected from active provider settings");
            void Add(string id)=>db.Commit(db.Get("Codex"),"x",new(new(),[new(id,"s","m",db.Now,new(1000000,0,0,0))],false,0),false,null);
            time.Step(1);Add("one");
            check(db.WalletOf("p").Balance==78,"auto-selected group debits once");
            time.Step(1);input="unknown";db.ConfigurationStamp=_=>"changed";db.Scan();Add("two");
            check(db.Get("Codex") is {Version:null,GroupNotice:not null} && db.WalletOf("p").Balance==78 &&
                db.Usage("Codex",false,null,false).Total.Unknown==1,"unmatched key leaves usage intact and unpriced");
            db.Switch("Codex",v.Id);time.Step(1);db.Scan();Add("three");
            check(!db.Get("Codex").AutoGroup && db.WalletOf("p").Balance==76,"manual selection persists");
            var preview=db.Correct("p","历史消费",20,10,true,76,false,null);
            check(preview.BalanceDelta==10 && db.WalletOf("p").Balance==76,"correction preview is read-only");
            db.Correct("p","历史消费",20,10,true,76,true,null);
            reject(()=>db.Correct("p","历史消费",20,10,true,76,true,null),"reject stale correction");
            db.Correct("p","累计消费",4,3,false,86,true,null);
            check(db.WalletOf("p") is { Balance:86, TotalSpent:13, Spent:4, NetSpent:3 } &&
                db.Usage("Codex",false,null,false).Total.Cost["USD"]==4,"corrections preserve usage and optional balance");
            db.Correct("p","消费总额",13,12,true,86,true,"test");time.Step(1);Add("four");
            check(db.WalletOf("p") is { Balance:85, TotalSpent:14, Spent:6 } && db.Movements("p").Length==3,"further usage after correction");
            db.Profile("p","renamed");
            var archive=Combine(root,"no-keys.deck");db.Backup(archive);Ledger.Restore(archive,Combine(root,"no-keys"));
            using(var copy=new Ledger(Combine(root,"no-keys"),time))
                check(copy.MatchCandidates().Length==0 && !copy.Get("Codex").AutoGroup,"backup drops key references and automatic selection");
            db.ChangeState("p",v.GroupId,"archived");
            check(db.Get("Codex").Version==null && db.MatchCandidates().Length==0,"archive detaches active group");
            reject(()=>db.Switch("Codex",v.Id),"no new use of archived price");
            db.ChangeState("p",v.GroupId,"active");
            check(db.ChangeState("p",v.GroupId,"deleted").Single()=="test-reference","delete returns only affected key for cleanup");
            var other=db.Publish("p","common",2,["m"]);
            check(other.GroupId!=v.GroupId && other.Number==1 && db.Version(v.Id).Factor==1,"name reuse has independent group identity");
            db.ChangeState("p",null,"deleted");
            check(db.PublishedStats(new(GroupId:v.GroupId,Analysis:true,IncludeToday:true)).Total.Cost["USD"]==6 && db.WalletOf("p").Balance==85,"delete leaves facts, reports and wallet intact");
            reject(()=>db.Publish("p","common",1,["m"]),"deleted provider cannot publish");
        }
        using(var db=new Ledger(path,time))
            check(db.Movements("p").Length==3 && db.WalletOf("p").TotalSpent==14,"archived ledger survives reopening");
        using(var db=new Ledger(Make("income"),time))
        {
            db.Create(new("p","Example","USD"),20);
            var binding=db.Bind("p","sub2api","https://example.invalid",null);
            Account Account()=>db.Wallets().Accounts.Single();
            db.Observe(binding,new(db.Now,20)); time.Step(1);
            db.Fund("manual","p",100,0,68,"CNY");time.Step(1);
            db.Observe(binding,new(db.Now,120));
            var pending=db.PendingFunds("p",0).Single();
            check(Account().Available is {Amount:120,Pending:1} && Account().Credit==100 && Account().Paid.Count==1,"potential duplicate held for review");
            db.Annotate(pending.Observation.Id,new("关联",Link:"manual"));
            time.Step(1);db.Observe(binding,new(db.Now,220));
            var row=db.Observations("p").First();
            check(Account().Credit==200 && Account().Paid["USD"]==100 && row.Mark?.Kind=="充值","linked transfer cannot intercept new income");
            db.Annotate(row.Observation.Id,new("赠送"));
            check(Account().Credit==100 && Account().Available.Amount==220 && Account().Paid.Count==1,"reclassification preserves balance and removes default payment");
            var start=DateTimeOffset.Parse("2026-12-01T00:00:00+08:00").ToUnixTimeMilliseconds();
            ActualInput[] batch=[new(start,start+3600000,4),new(start+3600000,db.Now,6)];
            db.ImportActuals("p",batch,false);
            check(db.Reconciliations("p").Length==0,"batch preview writes nothing");
            reject(()=>db.ImportActuals("p",[batch[0],batch[0]],true),"reject overlapping batch atomically");
            check(db.Reconciliations("p").Length==0,"failed batch rollback");
            var entries=db.ImportActuals("p",batch,true);db.ImportActuals("p",batch,true);
            check(Account().Today.Amount==10 && Account().ThisMonth.Source=="实扣" && db.Reconciliations("p").Length==2,"complete day/month favors actuals without double counting");
            db.Refund(entries[0].Id,0,1.25m);
            check(db.Diary("p",0,default,true).Single().Expense.Amount==8.75m && Account().Available.Amount==220,"refund nets only referenced interval");
            reject(()=>db.Refund(entries[0].Id,1.25m,5),"cannot refund more than the debit");
            using var cancel=new CancellationTokenSource();cancel.Cancel();
            try {db.Diary("p",0,cancel.Token);throw new Exception("cancellation ignored");}
            catch(OperationCanceledException) {check(true,"cancel journal read");}
        }
        using(var db=new Ledger(Make("cross-day"),time))
        {
            db.Create(new("p","example","USD"));
            var start=DateTimeOffset.Parse("2026-12-01T00:00:00+08:00").ToUnixTimeMilliseconds();
            var split=db.Now;
            db.Reconcile("p",start,split,8,true);
            time.Step(86400);
            db.Reconcile("p",split,db.Now,9,true);
            check(db.Wallets().Accounts.Single() is {Today.Amount:null,ThisMonth.Amount:17},"do not split cross-day actuals");
        }
        TestLogChanges(root,time,check);
        using(var db=new Ledger(Make("overflow"),time))
        {
            var file=Combine(root,"late.sqlite");
            using var sqlite=new SqliteConnection($"Data Source={file};Pooling=False");sqlite.Open();
            using var command=sqlite.CreateCommand();
            command.CommandText=File.ReadAllText(Combine(AppContext.BaseDirectory,"fixtures","zcode","schema-native.sql"))+
                """
                WITH RECURSIVE stack(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM stack WHERE i<2300)
                INSERT INTO model_usage(id,session_id,logical_request_id,model_id,status)
                SELECT 'id'||i,'session','r'||i,'fixture','running' FROM stack;
                """;
            command.ExecuteNonQuery();
            var frozen=Reader.Discover("Zcode",file,default).Single();
            var cursor=new Cursor();
            for(int i=0;i<8;i++) Reader.Read("Zcode",frozen,cursor,default,db.Now);
            check(cursor.Pending.Count==2000 && cursor.Overflow!=0,"Zcode bounded pending queue");
            command.CommandText=$"UPDATE model_usage SET status='completed',input_tokens=10,output_tokens=2,completed_at={db.Now}";
            command.ExecuteNonQuery();
            var keys=new HashSet<string>();bool behind=true;
            for(int i=0;i<30 && behind;i++)
            {
                var part=Reader.Read("Zcode",frozen,cursor,default,db.Now);
                foreach(var u in part.Items) keys.Add(u.Key);
                behind=part.More;
            }
            check(!behind && keys.Count==2300 && cursor.Overflow==0,"Zcode late overflow drains and stops replaying");
        }
        CheckConcurrentBalances();
        void CheckConcurrentBalances()
        {
            using var db=new Ledger(Make("sleep"),time);
            using var hold=new ManualResetEventSlim();
            using var active=new CountdownEvent(2);
            int calls=0;
            var clock=new BalanceClock(db,time,async(_,cancel)=>{
                if(Interlocked.Increment(ref calls)<=2)active.Signal();
                await Task.Run(()=>hold.Wait(cancel),cancel);
                return new Reading(0,2);
            });
            foreach(var id in new[]{"one","two"})
            {
                db.Create(new(id,id,"USD"));db.Bind(id,"sub2api","https://example.invalid",null);
                _=clock.Refresh(id);_=clock.Refresh(id);
            }
            try { check(active.Wait(TimeSpan.FromSeconds(5)) && calls==2,"parallel accounts, single flight per binding"); }
            finally {hold.Set();clock.Wait().GetAwaiter().GetResult();}
            time.Step(7200);clock.Tick();clock.Wait().GetAwaiter().GetResult();clock.Tick();
            check(calls==4,"simulated sleep skips missed remote polling cycles");
            clock.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        var previous=Make("upgrade102");
        using(var db=new Ledger(previous,time))
        {
            db.Create(new("p","example","USD"));
            db.Model("m","待分组",quote);
            var original=db.Publish("p","first",1,["m"]);
            var updated=db.Publish("p","first",2,["m"]);
            db.Switch("Codex",updated.Id);
            var entry=db.Reconcile("p",db.Now-5000,db.Now,10,true);
            db.Run("INSERT INTO config VALUES($0,$1)","actual:"+entry.Id,JsonSerializer.Serialize(entry,Ledger.Json));
            Scenario.Downgrade(db);
            db.Run("DROP TABLE import_files; DROP TABLE reprice_members; DROP TABLE file_stamps; DROP TABLE calibrations; DROP INDEX provider_time; DROP TABLE price_history; DROP TABLE remote_reports; DROP INDEX branch_pending; DROP INDEX last_activity; DROP TABLE codex_pairs; DROP TABLE actuals; DROP TABLE price_groups; DROP INDEX evidence_page; DROP INDEX evidence_period; DROP INDEX movement_page; PRAGMA user_version=102;");
        }
        using(var db=new Ledger(previous,time))
            check(db.Reconciliations("p").Length==1 && (long)db.One("SELECT count(*) FROM price_groups")! == 1 && db.Version(db.Get("Codex").Version!).Number==2,"upgrade 102 retains price timeline and reconciliations");
    }
    static void TestLogChanges(string root,ManualClock time,Action<bool,string> check)
    {
        var folder=Directory.CreateDirectory(Combine(root,"mixed-source")).FullName;
        var path=Combine(root,"mixed-db");
        var stamp=time.GetUtcNow().ToUnixTimeMilliseconds();
        var native=new Usage("native","session","m",stamp,new(100,0,0,1)){Turn="t",Response="native"};
        void Add(Ledger store,Usage u)=>store.Commit(store.Get("Codex"),u.Key,new(new(),[u],false,0),false,null);
        using(var db=new Ledger(path,time))
        {
            db.Configure("Codex",folder,true,false,true);
            Add(db,native with {Key="legacy",Response=null});
        }
        using(var db=new Ledger(path,time))
        {
            Add(db,native with {Compact=true});
            Add(db,native);
            check(db.Usage("Codex",false,null,false).Total is { Count:1,Compact:1 } &&
                db.PublishedStats(new(Analysis:true,IncludeToday:true)).Total.Compact==1,"cross-file snapshot and late native compression after restart");
            Add(db,native with {Key="second",Response="second"});
            check(db.Usage("Codex",false,null,false).Total.Count==2,"equal native counts remain distinct");
            Add(db,native with {Key="other",Response=null});
            check(db.Usage("Codex",false,null,false).Total.Count==2,"late snapshot pairs once");
        }
        using(var db=new Ledger(Combine(root,"rotation-lab"),time))
        {
            db.Configure("WorkBuddy",folder,true,false,true);
            string Sample(int n)=>JsonSerializer.Serialize(new {id=n.ToString("D4"),sessionId="s",timestamp=stamp,requestModelId="m",
                providerData=new {rawUsage=new {prompt_tokens=10,completion_tokens=5}}})+"\n";
            for(int n=0;n<256;n++) File.WriteAllText(Combine(folder,n+".jsonl"),Sample(n));
            for(int n=0;n<9;n++)db.Scan();
            check(db.Usage("WorkBuddy",false,null,false).Total.Count==256 && !db.Get("WorkBuddy").Behind,"rotate through directory and drain backlog");
            string item=Combine(folder,"0.jsonl");
            File.WriteAllText(item,Sample(300));File.SetLastWriteTimeUtc(item,DateTime.UtcNow.AddSeconds(1));db.Scan();
            File.WriteAllText(item,"");db.Scan();File.WriteAllText(item,Sample(301));db.Scan();
            check(db.Usage("WorkBuddy",false,null,false).Total.Count==258,"same-size rewrite and truncate resume");
        }
    }
}
