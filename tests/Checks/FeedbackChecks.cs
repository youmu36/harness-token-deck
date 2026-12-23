using Deck;
using Deck.Sources;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using static System.IO.Path;

sealed class FeedbackChecks(string root,ManualClock time,Action<bool,string> check,Action<Action,string> reject)
{
    string Lab(string name)=>Scenario.Folder(root,name);
    public void Run()
    {
        SessionSpeeds();
        CodexOutputBoundaries();
        NamedProviders();
        ParallelWallets();
    }

    void SessionSpeeds()
    {
        time.Set("2026-12-17T10:00:00+08:00");
        var path=Lab("speed-replay");
        using(var db=new Ledger(path,time))
        {
            db.Configure("Claude Code",Lab("speed-input"),true,false,true);
            void Add(string id,int output,long? duration,string session="timed")
            {
                db.Live("Claude Code",
                    new(id,session,"m",db.Now,new(500,100,0,output),duration));
            }
            SessionInfo Read()=>db.ReadMonitor("Claude Code",null).Sessions.First(s=>s.Model=="m"&&s.Serial==1);
            time.Step(12); Add("one",1000,10000);
            check(Read() is {Tps:100,AverageTps:100},"current response visible before a minute closes");
            time.Step(180); Add("two",200,10000);
            time.Step(60); Add("three",300,10000);
            time.Step(60); Add("four",400,10000);
            check(Read() is {Tps:30,AverageTps:47.5m},"recent three output minutes and whole session weighted separately");
            time.Step(60);Add("silent",0,null);time.Step(180);Add("bad",1000000,99);
            check(Read() is {Tps:30,AverageTps:47.5m},"thinking, zero output and invalid timing cannot dilute recent rate");
            Add("other",600,null,"other");time.Step(5);Add("later",100,null,"other");
            check(db.ReadMonitor("Claude Code",null).Sessions.First(s=>s.Serial!=1).AverageTps==700000m/65000,
                "estimate uses source time within one branch");
            time.Step(1);Add("mixed",100,1000,"other");
            check(db.ReadMonitor("Claude Code",null).Sessions.First(s=>s.Serial!=1).AverageTps==800000m/66000,
                "native and approximate samples both contribute");
        }
        using(var db=new Ledger(path,time))
            check(db.ReadMonitor("Claude Code",null).Sessions.Single(s=>s.Serial==1) is {Tps:30,AverageTps:47.5m},
                "cold replay uses original timestamps, preserves both values");
    }

    void CodexOutputBoundaries()
    {
        var parser=new Parser();
        Usage? Parse(string type,long stamp,object payload)
        {
            var row=JsonSerializer.SerializeToElement(new{type,timestamp=stamp,payload});
            return parser.Parse("Codex",row);
        }
        var now=time.GetUtcNow().ToUnixTimeMilliseconds();
        Parse("session_meta",now,new{id="codex",source="vscode",originator="codex_desktop",model_provider="edge"});
        Parse("turn_context",now,new{turn_id="t",model="m"});
        Parse("event_msg",now+182000,new{type="item_completed",turn_id="t",item=new{type="Reasoning",started_at_ms=now+180000,completed_at_ms=now+182000}});
        parser=Ledger.Unpack<Parser>(Ledger.Pack(parser));
        Parse("event_msg",now+183000,new{type="item_completed",turn_id="t",item=new{type="AgentMessage",started_at_ms=now+182000,completed_at_ms=now+183000}});
        var usage=new{input_tokens=200,output_tokens=120,reasoning_output_tokens=90};
        var result=Parse("token_usage_record",now+200000,new{response_id="first",turn_id="t",usage});
        check(result is {Duration:3000,ProviderTag:"edge",Tokens.Output:120} && result.OutputEnd==now+183000,
            "Codex stream excludes initial wait and late report, reasoning already included");
        Parse("response_item",now+240000,new{type="function_call_output"});
        Parse("response_item",now+245000,new{type="message",role="assistant"});
        check(Parse("token_usage_record",now+260000,new{response_id="second",turn_id="t",usage}) is {Duration:null} second &&
            second.OutputEnd-second.Started==5000,"tool return and assistant completion bound request");
        Parse("response_item",now+270000,new{type="function_call_output"});
        Parse("event_msg",now+271000,new{type="user_message",turn_id="t"});
        check(Parse("token_usage_record",now+272000,new{response_id="third",turn_id="t",usage})?.Duration==0,
            "interrupted timing excluded without losing usage");
    }

    void NamedProviders()
    {
        time.Set("2026-12-17T12:00:00+08:00");
        string profile=Lab("profile/sessions");
        File.WriteAllText(Combine(root,"profile","config.toml"),
            "model_provider='other'\n[model_providers.edge]\nenv_key='LOCAL_ALIAS'\nbase_url='https://edge.invalid/v1'");
        var codex=new Source("Codex",profile);
        KeyMatch Match(string tag)=>Locations.Identify(codex,n=>n=="LOCAL_ALIAS"?"local-test":null,
            (key,address)=>key=="local-test" && address=="https://edge.invalid/v1"?"g":null,tag);
        check(Match("edge").GroupId=="g" && Match("other").GroupId==null && Match("missing").GroupId==null,
            "named Codex profile resolves without borrowing another provider");
    }

    void ParallelWallets()
    {
        var book=Lab("parallel-book");
        string log=Combine(Lab("zcode/cli/db"),"db.sqlite");
        void Sql(string sql)
        {
            using var site=new SqliteConnection($"Data Source={log};Pooling=False");
            site.Open();using var cmd=site.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();
        }
        Sql(File.ReadAllText(Combine(AppContext.BaseDirectory,"fixtures","zcode","schema-native.sql"))+
            "ALTER TABLE model_usage ADD provider_id TEXT; ALTER TABLE model_usage ADD first_token_at INTEGER; ALTER TABLE model_usage ADD started_at INTEGER;");
        void Insert(string id,string tag,long at,long? first=null)=>Sql($$"""
             INSERT INTO model_usage(id,session_id,logical_request_id,model_id,status,completed_at,raw_usage_json,provider_id,first_token_at,started_at)
             VALUES('{{id}}','session-{{tag}}','{{id}}','m','completed',{{at}},'{"inputTokens":0,"outputTokens":100}','{{tag}}',{{first??at-2000}},{{at-2100}})
             """.Replace("''", "NULL"));
        var config=Combine(root,"zcode","settings.json");
        File.WriteAllText(config,"""{"providers":{"a":{"apiKey":"test-A"},"b":{"apiKey":"test-B"}}}""");
        KeyMatch Named(string tag)=>Locations.Identify(new("Zcode",log),_=>null,(key,_)=>key=="test-A"?"A":null,tag);
        check(Named("a").GroupId=="A" && Named("b").Conflict && Named("absent").GroupId==null,
            "Zcode provider map isolates local settings and missing keys");
        File.WriteAllText(config,"""{"providers":[{"id":"a","apiKey":"test-A"},{"id":"a","apiKey":"test-B"}]}""");
        check(Named("a").Conflict,"ambiguous provider settings never select first entry");
        string ga,gb;
        using(var db=new Ledger(book,time))
        {
            db.Configure("Zcode",log,true,false,true);
            db.Model("m","待分组",new("USD",1000,new(0,0,0,10)));
            db.Create(new("a","A","USD"),10);db.Create(new("b","B","USD"),20);
            ga=db.Publish("a","same",1,["m"]).GroupId;
            gb=db.Publish("b","same",2,["m"]).GroupId;
            db.SetGroupKey(ga,new("file-a","••••"));
            db.SetGroupKey(gb,new("file-b","••••"));
            db.IdentifyProvider=(_,tag)=>new(tag=="a"?ga:tag=="b"?gb:null,0);
            db.Link("a","same","fixed");db.Link("b","same","fixed");
            db.Automatic("Zcode",true);
            db.BindRoute("Zcode","a",ga,null);
            db.BindRoute("Zcode","b",gb,null);
            reject(()=>db.BindRoute("Zcode","a",gb,null),"stale provider edit");
            reject(()=>db.BindRoute("Zcode","https://example.invalid",ga,null),"refuse URL in local provider identifier");
            time.Step(20);
            Insert("one","a",db.Now);Insert("two","b",db.Now);Insert("none","",db.Now);Insert("unknown","other",db.Now);
            db.Scan();
            check(db.WalletOf("a").Balance==9 && db.WalletOf("b").Balance==18 &&
                db.Usage("Zcode",false,null,false).Total is {Count:4,Unknown:2},"parallel same-model Zcode sessions debit separate wallets");
            var sessions=db.ReadMonitor("Zcode",null).Sessions;
            check(sessions.Count(x=>x.GroupId==ga)==1 && sessions.Count(x=>x.GroupId==gb)==1 &&
                sessions.All(x=>x.Tps==50),"per-session latest group and first token timing");
            db.Profile("a","A");
            db.IdentifyProvider=(_,tag)=>new(null,0,true,Reason:"配置不唯一");db.ConfigurationStamp=_=>"changed";
            time.Step(3);Insert("wrong-api","a",db.Now);db.Scan();
            check(db.Routes("Zcode").Single(x=>x.Tag=="a").Notice=="配置不唯一" && db.WalletOf("a").Balance==9,
                "manual mapping cannot override conflicting key evidence");
            var account=db.Wallets().Accounts.Single(x=>x.Provider.Id=="a");
            check(account is {PendingSpend:1,PostedSpend:0,PostedTotal:0,Wallet.Balance:9},"unposted costs already included in balance");
            db.IdentifyProvider=(_,tag)=>tag=="a"?new(gb,0):new(null,0);
            time.Step(5);Insert("conflict","a",db.Now,db.Now+100);db.Scan();
            check(db.Routes("Zcode").Single(x=>x.Tag=="a").Notice!=null && db.WalletOf("a").Balance==9 &&
                db.WalletOf("b").Balance==18 && db.ReadMonitor("Zcode",null).Sessions.First().Tps==50,
                "conflicting evidence kept unpriced and broken timing ignored");
            db.IdentifyProvider=(_,tag)=>tag=="other"?new(gb,db.Now-3000):new(null,0);
            db.ConfigurationStamp=_=>"other updated";time.Step(10);Insert("named","other",db.Now);db.Scan();
            check(db.WalletOf("b").Balance==16 && db.WalletOf("a").Balance==9,"matching named provider does not change the source default");
            db.Summarize();var actual=db.ModelsReport(new(Provider:"b",IncludeToday:true),false,null).Rows.Single().Cost;
            check(actual is {TokensPerUnit:50,Tokens:200,Priced:2},"actual token volume per USD");
            db.Publish("b","free",0,["m"]);
            check(db.ModelsReport(new(),false,new(0,0,0,100)).Rows.Single().Cost is {Free:true,TokensPerUnit:null},
                "zero-cost offers distinct from unpriced usage");
            var history=db.Branches("Zcode").Single(x=>x.Session==sessions.Single(s=>s.GroupId==gb).Session);
            db.Confirm(db.Preview(new("Zcode",db.Publish("a","same",1,["m"]).Id,[history.Id])).Id);
            check(db.Wallets().Accounts.All(a=>a.PendingSpend==2 && a.PostedSpend==0),"before posting, repricing moves pending amounts between wallets");
        }
        using(var db=new Ledger(book,time))
        {
            check(db.Routes("Zcode").Single(x=>x.Tag=="b").GroupId==gb && db.Wallets().Accounts.All(a=>a.PendingSpend==2),
                "pending and provider binding survive restart");
            time.Step(490);db.Scan();db.Scan();
            check(db.Wallets().Accounts.All(a=>a is {PendingSpend:0,PostedSpend:2} && a.Wallet.Balance==a.Wallet.Opening-2),
                "settlement clears pending exactly once");
            var account=db.Bind("a","sub2api","https://example.invalid",null);
            db.Observe(account,new(db.Now,8,0));time.Step(3);db.Observe(account,new(db.Now,7,1));
            check(db.Wallets().Accounts.Single(x=>x.Provider.Id=="a") is {PendingRemote:1,PostedSpend:2},
                "remote pending independent from local totals");
            time.Step(3);db.Observe(account,new(db.Now,7,1));
            check(db.Wallets().Accounts.Single(x=>x.Provider.Id=="a").PendingRemote==null,"remote posting clears pending");
            db.Fund("manual","a",5,0,null,null);time.Step(3);db.Observe(account,new(db.Now,12,1));
            check(db.Wallets().Accounts.Single(x=>x.Provider.Id=="a") is {PendingReceipt:5,Credit:5},"possible duplicate incoming funds shown separately");
            var backup=Combine(root,"routes.deck");db.Backup(backup);
            Ledger.Restore(backup,Combine(root,"restore-routes"));
            using(var copy=new Ledger(Combine(root,"restore-routes"),time))
                check(!copy.Get("Zcode").AutoGroup && copy.Routes("Zcode").Length==0,"restored book has no live provider mapping");
            db.ChangeState("b",gb,"archived");time.Step(5);Insert("archive","b",db.Now);db.Scan();
            check(db.WalletOf("b").Balance==18 && db.Routes("Zcode").Single(r=>r.Tag=="b").GroupId==null,"archive stops bound group immediately");
            db.Switch("Zcode",db.Publish("a","same",1,["m"]).Id);time.Step(3);Insert("manual","b",db.Now);db.Scan();
            check(db.WalletOf("a").Balance==12,"manual selection overrides later per-request tags");
        }
    }
}
