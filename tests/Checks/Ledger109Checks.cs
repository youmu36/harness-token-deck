using Deck;
using Deck.Sources;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using static System.IO.Path;

static class Ledger109Checks
{
    static readonly ManualClock time=new();
    public static async Task Run(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        string Lab(string name)=>Directory.CreateDirectory(Combine(root,"109-"+name)).FullName;
        time.Set("2026-12-18T10:00:00+08:00");
        string profile=Lab("home");
        long now=time.GetUtcNow().ToUnixTimeMilliseconds();
        string Seed(string path,params object[] lines)
        {
            var log=Combine(Directory.CreateDirectory(Combine(profile,path)).FullName,"test.jsonl");
            File.WriteAllLines(log,lines.Select(line=>JsonSerializer.Serialize(line)));
            File.SetLastWriteTimeUtc(log,time.GetUtcNow().AddMinutes(-1).UtcDateTime);
            return log;
        }
        var codex=Seed(".codex/sessions",
            new{type="turn_context",timestamp=now-5000,payload=new{model="GPT_5.4"}},
            new{type="turn_context",timestamp=now-8000,payload=new{model="gpt 5.4"}},
            new{type="turn_context",timestamp=now-7*86400000L,payload=new{model="old"}});
        var claude=Seed(".claude/projects",new{type="assistant",timestamp=now-1000,message=new{model="Claude_Sonnet-4",usage="do not read"}});
        Seed(".dsh/sessions",new{type="request/header",time=now-1500,data=new{header=new{config=new{model="DeepSeek_V4"}}}});
        Seed(".workbuddy/projects",new{timestamp=now-1000,requestModelId="Kimi K2"},new{timestamp=now-2000,requestModelId="Odd_Model"});
        var zpath=Combine(Directory.CreateDirectory(Combine(profile,".zcode/cli/db")).FullName,"db.sqlite");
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
            check(db.All.All(s=>s.Reviewed&&!s.Paused) && db.All.All(s=>db.LastScan(s.Name)?.Bytes==0),"first launch locates five sources without parsing past usage");
            var pool=db.Rows("SELECT name,category FROM models").ToDictionary(x=>(string)x[0]!,x=>x[1]);
            check(pool.Count==6 && (string?)pool["gpt-5.4"]=="OpenAI" && (string?)pool["kimi-k2"]=="月之暗面" &&
                (string?)pool["deepseek-v4"]=="DeepSeek" && (string?)pool["qwen3"]=="阿里巴巴" &&
                (string?)pool["odd-model"]=="待分组" && (string?)pool["claude-sonnet-4"]=="Anthropic" &&
                db.One("SELECT 1 FROM facts")==null,"seven-day metadata only, case folding, deduplication and no historical costs");
            check(Rules.Group("GLM_4.5")=="智谱" && Rules.Group("MiniMax M2")=="MiniMax" &&
                Rules.Group("GROK_4")=="xAI" && Rules.Group("gemini-3")=="Google" && Rules.Group("ungpt")=="待分组","built-in family rules");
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
        using(var db=new Ledger(Lab("session"),time))
        {
            db.Configure("Codex",Lab("events"),true,false,true);
            db.Create(new("a","Example","USD"),1000);
            db.Model("gpt-X","OpenAI",new("USD",1000,new(1,1,1,1)));
            var v=db.Publish("a","first",1,["gpt-x"]);db.Switch("Codex",v.Id);
            void Add(string k,string s,long input,long? read,bool compact=false,string model="GPT X")
            {
                db.Commit(db.Get("Codex"),"fake",new(new(),[new Usage(k,s,model,db.Now,new(input,read,0,1),Compact:compact)],false,0),false,null);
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
            db.Run("DROP TABLE branch_archive; DROP TABLE receipt_sources; DELETE FROM categories WHERE name='智谱'; PRAGMA user_version=108");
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
            check((long)reopened.One("PRAGMA user_version")! ==109 && Directory.GetFiles(Lab("calendar"),"before-108-*").Length==1,
                "mixed line endings reopen without a second upgrade");
            reject(()=>{using var duplicate=new Ledger(Lab("calendar"),time);},"same ledger remains exclusive");
            reopened.Run("ALTER TABLE buckets ADD COLUMN unexpected TEXT");
        }
        reject(()=>{using var broken=new Ledger(Lab("calendar"),time);},"real DDL differences still prevent startup");
        await Receipts(Lab("deposits"),check,reject);
        MeasureMonitor(Lab("perf"),Lab("perf-input"),check);
    }

    static void MeasureMonitor(string path,string source,Action<bool,string> check)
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
            db.Commit(db.Get("Claude Code"),"fixture",new Batch(new(),events,false,0),false,null);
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
    }
    sealed class Http(Func<HttpRequestMessage,object> respond):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var result=respond(request);
            return Task.FromResult(new HttpResponseMessage { Content=new StringContent(JsonSerializer.Serialize(result)) });
        }
    }
    static async Task Receipts(string path,Action<bool,string> check,Action<Action,string> reject)
    {
        time.Set("2026-12-18T14:00:00+08:00");
        using var db=new Ledger(path,time);
        db.Create(new("n","New","USD"));
        var b=db.Bind("n","New API","https://example.invalid","5");
        var from=db.Now;
        db.Observe(b,new(from,10,0,1000));
        time.Step(60);
        var next=new Reading(db.Now,14.70m,.30m,1000);
        using var site=new HttpClient(new Http(req=>
        {
            if(req.Headers.Authorization==null || req.Headers.GetValues("New-Api-User").Single()!="5" ||
                req.RequestUri!.AbsolutePath!="/api/user/topup/self")throw new Exception("unexpected receipt access");
            var items=new[]{"epay","creem","stripe","waffo","waffo_pancake","stripe"}.Select((p,i)=>
                new{id=i+1,status="success",user_id=5,trade_no="test-"+i,payment_provider=p,
                    amount=i==5?0:i==1?3000:2, money=0.35m,complete_time=from/1000+5+i*30}).ToArray();
            return new{success=true,data=new{items,total=items.Length,page=1}};
        }));
        var api=new RemoteClient(site,_=>"test");
        var batch=await api.Deposits(b,next,from,default);
        var all=await api.Deposits(b,next with {At=from+300000},from,default);
        check(all.Items.Select(i=>i.Amount).SequenceEqual([2m,3m,.35m,2m,2m]),"provider-specific credit units, subscription mirror excluded");
        db.Observe(b,next,batch);
        check(db.WalletOf("n").Balance==5 && db.Movements("n").Length==2 && db.Remote("n")!.Period!.Debit==.30m,"two verified orders and simultaneous consumption");
        check(db.Wallets().Accounts.Single().Paid.Count==0,"New API credit amounts alone do not imply a payment");
        time.Step(2);
        db.Observe(b,next with {At=db.Now},batch);
        check(db.Movements("n").Length==2 && db.Diary("n",0,default,true).Single() is {Income:5,Expense.Amount:.3m},"repeated receipt page is idempotent and preserves debit");
        var e=db.Observations("n").Single(x=>x.Observation.Net==2).Observation;
        db.Annotate(e.Id,new("混合",1.1m,3,"CNY"),1.25m,e.Revision);
        check(db.WalletOf("n") is {Balance:4.25m,Gift:.15m} && db.Wallets().Accounts.Single().Paid["CNY"]==3 &&
            db.Remote("n")!.Last!.Balance==14.70m && db.Diary("n",0,default,true).Single().Income==4.1m,"remote correction applies delta once and preserves observation and paid currency");
        reject(()=>db.Annotate(e.Id,new("充值"),3,e.Revision),"concurrent receipt correction rejected");
        time.Step(10);long after=db.Now;
        db.Observe(b,new(after,19.70m,.30m,1000));
        time.Step(15);
        var late=new ReceiptBatch("5",[new("new:late1",after-5000,2,"明细"),new("new:late2",after-2000,3,"明细")],"OK");
        db.Observe(b,new(db.Now,19.70m,.30m,1000),late);
        check(db.Movements("n").Length==4 && db.WalletOf("n").Balance==9.25m,"late split replaces unconfirmed estimate without double credit");
        db.Fund("manual","n",.25m,0,null,null);time.Step(5);
        db.Observe(b,new(db.Now,19.95m,.30m,1000),new("5",[new("new:tiny",db.Now-2000,.25m,"明细")],"OK"));
        check(db.PendingFunds("n",0).Single().Observation.Net==.25m && db.WalletOf("n").Balance==9.5m,"verified sub-unit amount matches hand entry and awaits review");
        db.Annotate(db.PendingFunds("n",0).Single().Observation.Id,new("关联",Link:"manual"));
        check(db.WalletOf("n").Balance==9.5m,"link doesn't re-credit");
        db.Create(new("s","Sub","USD"));
        var sub=db.Bind("s","sub2api 账户","https://other.invalid",null);
        int renewed=0,signed=0;
        bool captcha=false,otp=false;
        int owner=8;
        var timestamp=time.GetUtcNow();
        using var web=new HttpClient(new Http(req=>
        {
            var route=req.RequestUri!.AbsolutePath;
            if(route.Contains("/auth/login"))signed++;
            if(route.Contains("/auth/refresh"))renewed++;
            if(route.Contains("/orders/") || route.EndsWith("history"))
                if(req.Headers.Authorization?.Parameter!="renewed")throw new Exception("incorrect grant");
            object data=route switch{
                "/api/v1/settings/public"=>new{turnstile_enabled=captcha},
                "/api/v1/auth/login" when otp=>new{requires_2fa=true,temp_token="one-shot"},
                "/api/v1/auth/login" or "/api/v1/auth/login/2fa"=>new{access_token="initial",refresh_token="temporary",expires_in=1,user=new{id=8}},
                "/api/v1/auth/refresh"=>new{access_token="renewed",refresh_token="rotated",expires_in=3600},
                "/api/v1/auth/me" when req.Headers.Authorization?.Parameter is "initial" or "renewed"=>new{id=owner,balance=10,total_recharged=50},
                "/api/v1/payment/orders/my"=>new{total=2,items=new[]{
                    new{id=1,user_id=8,order_type="balance",status="COMPLETED",amount=5m,bonus_amount=1,pay_amount=20,currency="CNY",completed_at=timestamp},
                    new{id=2,user_id=8,order_type="subscription",status="COMPLETED",amount=4m,bonus_amount=0,pay_amount=20,currency="CNY",completed_at=timestamp}}},
                "/api/v1/redeem/history"=>new{total=2,items=new[]{
                    new{id=3,used_by=8,type="balance",status="used",value=5m,used_at=timestamp},
                    new{id=4,used_by=8,type="balance",status="used",value=.25m,used_at=timestamp}}},
                _=>throw new Exception(route)};
            return new{code=0,data};
        }));
        string stored="";
        var client=new RemoteClient(web,_=>stored,saveGrant:(_,value)=>stored=value);
        stored=await client.SignIn(sub.Address,"sample@example.invalid","not-saved",()=>null,default);
        check(!stored.Contains("not-saved")&&!stored.Contains("example.invalid") && signed==1,"manual login stores neither password nor email");
        var readings=await Task.WhenAll(client.Query(sub,default),client.Query(sub,default));
        check(renewed==1 && readings.All(r=>r.AccountId==8 && r.Recharged==null),"single refresh and rotated grant reused");
        var deposits=await client.Deposits(sub,readings[0] with {At=db.Now},db.Now-60000,default);
        check(deposits.Items.Length==2 && deposits.Items.Sum(d=>d.Amount)==5.25m,"sub2api order/redeem collision and subscription excluded");
        db.Observe(sub,new(db.Now-60000,10,AccountId:8,Recharged:20));
        db.Observe(sub,new(db.Now,15.25m,AccountId:8,Recharged:25.25m),deposits);
        check(db.WalletOf("s") is {Credit:4.25m,Gift:1} && db.Wallets().Accounts.Single(a=>a.Provider.Id=="s").Paid["CNY"]==20,"bonus already included, pay_amount and actual currency retained");
        captcha=true;
        try{await client.SignIn(sub.Address,"sample@example.invalid","not-saved",()=>null,default);throw new Exception("captcha guard");}
        catch(InvalidDataException){check(signed==1,"challenge site receives no automated login");}
        captcha=false;owner=9;
        try{await client.SignIn(sub.Address,"sample@example.invalid","not-saved",()=>null,default);throw new Exception("wrong owner");}
        catch(InvalidDataException){check(signed==2,"sign-in refuses a different account from the profile endpoint");}
        owner=8;otp=true;
        stored=await client.SignIn(sub.Address,"sample@example.invalid","not-saved",()=>"123456",default);
        var saved=stored;
        check(signed==4 && !stored.Contains("one-shot") && !stored.Contains("123456"),"second factor handled without retaining one-time credentials");
        owner=9;
        try{await client.Query(sub,default);throw new Exception("rotated owner");}
        catch(InvalidDataException){check(renewed==2 && stored==saved,"renewal verifies account before persisting an updated grant");}
        time.Step(10);
        db.Observe(sub,new(db.Now,15.5m,AccountId:8,Recharged:25.50m));
        check(db.WalletOf("s").Balance==5.50m,"comparable cumulative increase is not rounded");
        time.Step(5);
        reject(()=>db.Observe(sub,new(db.Now,999,AccountId:10)),"sub2api identity mismatch");
        int attempts=0;
        await using var timer=new BalanceClock(db,time,(_,_)=>Task.FromResult(new Reading(0,22.95m,.30m,1000)),
            (_,_,_,_)=>{attempts++;throw new HttpRequestException("unavailable",null,System.Net.HttpStatusCode.Forbidden);});
        await timer.Refresh("n");
        check(attempts==1 && db.Remote("n") is {Last.Balance:22.95m,Stale:false} && db.WalletOf("n").Balance==12.5m,"order permission failure preserves binding and rounded balance fallback");
        time.Step(5);await timer.Refresh("n");
        check(attempts==1,"quiet balance checks don't poll orders");
        time.Step(5);await timer.Refresh("n",true);
        check(attempts==2,"manual check requests details without a new balance delta");
        time.Step(5);
        db.Fund("aggregate","n",5,0,null,null);time.Step(10);
        db.Observe(b,new(db.Now,27.95m,.30m,1000),new("5",[new("x",db.Now-3000,2,"订单"),new("y",db.Now-2000,3,"订单")],"ok"));
        check(db.PendingFunds("n",0).Length==2 && db.WalletOf("n").Balance==17.5m,"manual aggregate and two remote orders do not double credit");
        time.Step(5);db.Observe(b,new(db.Now,33.95m,.3m,1000));
        var prior=db.Observations("n").First().Observation;
        db.Annotate(prior.Id,new("赠送"));
        var verified=new ReceiptBatch("5",[new("z",db.Now-1000,6,"订单")],"ok");
        time.Step(5);db.Observe(b,new(db.Now,33.95m,.3m,1000),verified);
        check(db.Observations("n").Single(r=>r.Observation.Id==prior.Id) is {Mark.Kind:"赠送",Observation.VerifiedAmount:6} &&
            db.WalletOf("n").Balance==23.5m,"late single proof retains an explicitly confirmed gift");
        time.Step(10);db.Observe(sub,new(db.Now,100,AccountId:8,Recharged:1));
        check(db.WalletOf("s").Balance==5.50m && db.Remote("s")!.Period==null,"counter reset establishes a new baseline");
        time.Step(5);
        db.Observe(b,new(db.Now,34.45m,.3m,1000),new("5",[new("ambiguous",db.Now-1000,.5m,"未知渠道",Review:true)],"ok"));
        check(db.PendingFunds("n",0).Length==3 && db.WalletOf("n").Balance==23.5m,"unknown payment channel is pending even below the inference threshold");
        time.Step(30);
        var voucher=new Deposit("redeem:9",db.Now-1000,7,"兑换");
        db.Observe(sub,new(db.Now,107,AccountId:8,Recharged:8),new("8",[voucher],"ok"));
        var initial=db.Wallets().Accounts.Single(a=>a.Provider.Id=="s");
        check(initial.Wallet.Balance==12.50m && initial.Paid["USD"]==.25m,"redeemed value does not imply cash payment");
        time.Step(2);
        var order=new Deposit("order:7",db.Now-1000,7,"订单与兑换同额同期",2,35,"CNY",OtherReference:voucher.Reference);
        db.Observe(sub,new(db.Now,107,AccountId:8,Recharged:8),new("8",[order],"ok"));
        time.Step(2);
        db.Observe(sub,new(db.Now,107,AccountId:8,Recharged:8),new("8",[order],"ok"));
        var enriched=db.Wallets().Accounts.Single(a=>a.Provider.Id=="s");
        check(enriched.Wallet is {Balance:12.50m,Gift:3} && enriched.Paid["CNY"]==55 && enriched.Paid["USD"]==.25m,
            "later matching order supplies bonus and paid currency once without re-crediting the code");
        time.Step(12);
        db.Observe(sub,new(db.Now,110,AccountId:8,Recharged:11),new("8",[new("order:12",db.Now,3,"订单")],"ok"));
        time.Step(6);
        db.Observe(sub,new(db.Now,110,AccountId:8,Recharged:11),new("8",[new("redeem:12",db.Now,3,"兑换")],"ok"));
        check(db.WalletOf("s").Balance==15.50m && db.PendingFunds("s",0).Single().Observation.Net==3,
            "separate order and redemption responses with no shared key cannot double credit");
        var replacement=db.Bind("n","New API","https://example.invalid","5");
        time.Step(5);db.Observe(replacement,new(db.Now,0,0,1000));
        time.Step(5);db.Observe(replacement,new(db.Now,6,0,1000),new("5",[new("z",db.Now,6,"订单")],"ok"));
        check(db.WalletOf("n").Balance==23.5m,"same site account and order cannot be credited again after rebind");
    }
}
