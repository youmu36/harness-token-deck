using Deck;
using Deck.Sources;
using System.Text.Json;
using static System.IO.Path;
sealed class ReleaseChecks(string root,ManualClock time,Action<bool,string> check,Action<Action,string> reject)
{
    public void Run()
    {
        RestartAndSettlement();
        AutomaticRouting();
        LockedConfig();
        VerifiedCorrection();
        PublicationRecovery();
        Upgrade106();
        ProviderIdentity();
    }

    string Folder(string name)=>Scenario.Folder(root,"release-"+name);
    const string source="Codex";
    void Setup(Ledger db)
    {
        db.Configure(source,Folder("logs"),true,false,true);
        db.Create(new("p","P","USD"),100);
        db.Model("m","待分组",new("USD",1000,new(1,1,1,1)));
        db.Switch(source,db.Publish("p","A",1,["m"]).Id);
    }
    (Edition A, Edition B) SetupTwoGroups(Ledger db)
    {
        Setup(db);
        return (db.Version(db.Get(source).Version!),db.Publish("p","B",2,["m"]));
    }
    void Add(Ledger db,string key,string session,long? at=null,long output=100,long ms=1000,string? tag=null)
        =>db.Live(source,new Usage(key,session,"m",at??db.Now,new(1000-output,0,0,output),ms)
            {ProviderTag=tag},"sample");

    void RestartAndSettlement()
    {
        time.Set("2026-12-10T20:00:00+08:00");
        var path=Folder("slots");
        long last;
        string first,second;
        using(var db=new Ledger(path,time))
        {
            Setup(db);Add(db,"1","old");time.Step(2400);Add(db,"2","busy");
            var sessions=db.ReadMonitor(source,null).Sessions;
            first=sessions.Single(x=>x.Serial==1).Session;
            second=sessions.Single(x=>x.Serial==2).Session;
            time.Step(1199);
            check(db.ReadMonitor(source,first).Sessions.Single(s=>s.Session==first).State=="冻结","frozen serial retained");
        }
        using(var db=new Ledger(path,time))
        {
            time.Step(1);Add(db,"3","new");last=db.Now;
            var monitor=db.ReadMonitor(source,first);
            check(monitor.Sessions.Single(s=>s.Serial==3).Session!=first && monitor.Sessions.Single(s=>s.Serial==2).Session==second &&
                monitor.Selected!=first && monitor.Minutes.All(x=>x==null),"daily sequence after restart, no inherited chart");
            db.Scan();db.Flush();
            check(db.Movements("p").Length==2 && db.WalletOf("p").Balance==97,"close before third branch settlement");
        }
        time.Step(40*86400);
        using(var db=new Ledger(path,time))
        {
            db.Scan();db.Scan();db.Flush();
            check(db.Movements("p").Length==3 && db.Movements("p").Single(x=>x.At==last).Amount==-1 &&
                db.WalletOf("p").Balance==97,"after 40 days post once at last request, no second debit");
        }
    }

    void LockedConfig()
    {
        foreach(var tag in new string?[]{null,"local"})
        {
            time.Set("2026-12-15T10:00:00+08:00");
            var folder=Folder("locked-"+(tag??"default"));
            using var db=new Ledger(Combine(folder,"data"),time);
            var (a,_)=SetupTwoGroups(db);
            db.Configure(source,Scenario.Folder(folder,"sessions"),true,false,true);
            db.SetGroupKey(a.GroupId,new("a","••••"));
            db.Bind("p","New API","https://example.invalid","1");
            db.Link("p","A","alpha",true,1);
            var file=Combine(folder,"config.toml");
            File.WriteAllText(file,"model_provider='local'\n[model_providers.local]\nenv_key='DEMO'\nbase_url='https://example.invalid/v1'");
            File.SetLastWriteTimeUtc(file,time.GetUtcNow().UtcDateTime);
            KeyMatch Identify(Source s,string? name)=>Locations.Identify(s,k=>k=="DEMO"?"fixture":null,
                (key,_)=>key=="fixture"?a.GroupId:null,name);
            db.ConfigurationStamp=Locations.Stamp;
            db.Identify=s=>Identify(s,null);
            db.IdentifyProvider=Identify;
            db.Automatic(source,true);
            time.Step(1);Add(db,"initial","session",tag:tag);
            check(db.WalletOf("p").Balance==99,"automatic match before the exclusive lock");
            for(int i=0;i<9;i++){time.Step(30);db.Scan();}
            using(File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None))
            {
                time.Step(30);db.Scan();
                Add(db,"locked","session",tag:tag);
            }
            time.Step(1);
            var recoveredAt=db.Now;
            time.Step(29);
            Add(db,"recovered","session",recoveredAt,tag:tag);
            db.Scan();
            Add(db,"recovered","session",tag:tag);
            check(db.WalletOf("p").Balance==98 && db.Usage(source,false,null,false).Total is {Unknown:1,Count:3},
                "retry locked "+(tag??"default")+" configuration on next scan without stale debit or retroactive pricing");
        }
    }

    void AutomaticRouting()
    {
        time.Set("2026-12-15T10:00:00+08:00");
        using(var db=new Ledger(Folder("auto"),time,f=>f=="duplicate"?"a":f))
        {
            var (a,b)=SetupTwoGroups(db);
            var count=0;var probes=0;var stamp="first";
            db.Identify=_=>{count++;return new(a.GroupId,0);};
            db.IdentifyProvider=(_,_)=>{count++;return new(a.GroupId,0);};
            db.ConfigurationStamp=_=>{probes++;return stamp;};
            db.SetGroupKey(a.GroupId,new("a","••••"));
            reject(()=>db.Automatic(source,true),"key alone cannot enable routing");
            db.Bind("p","sub2api","https://example.invalid",null);
            reject(()=>db.Automatic(source,true),"balance-only account cannot route");
            reject(()=>db.SetGroupKey(b.GroupId,new("duplicate","••••")),"different protected files with equal full key");
            db.SetGroupKey(b.GroupId,new("b","••••"));
            db.Bind("p","New API","https://example.invalid","1");
            db.Link("p","A","alpha",true,1);
            reject(()=>db.Link("p","B","beta",true,1),"duplicate remote token");
            reject(()=>db.Link("p","B","alpha",true,2),"duplicate fixed group");
            check(db.Links().Length==1 && db.CanMatch,"no partial conflicting binding");
            db.Link("p","B","beta",true,2);
            db.Configure("WorkBuddy",Folder("logs"),true,false,true);
            reject(()=>db.Automatic("WorkBuddy",true),"WorkBuddy manual even with candidate");
            db.Scan();Add(db,"manual","manual");
            check(db.MatcherCount==0 && count==0 && probes==0,"unchecked no matcher, config probes or decryption");
            db.Automatic(source,true);time.Step(1);
            Add(db,"x","s",tag:"one");db.Scan();
            var reads=count;
            for(int i=0;i<9;i++){time.Step(30);db.Scan();}
            check(count==reads,"active cache reused below five minutes");
            time.Step(30);db.Scan();
            check(count==reads+1,"active named configuration rechecked at five minutes");
            stamp="changed";time.Step(30);db.Scan();
            check(count==reads+2,"file metadata invalidates before next deadline");
            time.Step(151);db.Scan();stamp="frozen";db.Scan();
            check(count==reads+2,"frozen config not decrypted");
            time.Step(1);Add(db,"active","s",tag:"one");
            check(count==reads+3,"resume verifies before use");
            var original=db.Branches(source).First();
            var wrong=db.Preview(new(source,b.Id,[original.Id]));
            db.Confirm(wrong.Id);
            var suggestion=db.Suggestions(source).Single(x=>x.Branch==original.Id);
            var plan=db.Preview(new(source,suggestion.Target,[suggestion.Branch],Session:suggestion.Session,VerifiedOnly:true));
            var balance=db.WalletOf("p").Balance;
            check(plan.Count==1 && plan.Impacts.Last().Group=="A" && balance==96,"only proven mismatch proposed, no preview debit");
            time.Step(1);Add(db,"additional","s",tag:"one");db.Confirm(plan.Id);db.Confirm(plan.Id);
            check(db.WalletOf("p").Balance==96 && db.Suggestions(source).Length==0,"proof-scoped correction excludes added member, idempotent");
            db.Automatic(source,false);
            var stopped=(count,probes);
            time.Step(30);db.Scan();Add(db,"off","s",tag:"one");
            check(db.MatcherCount==0 && (count,probes)==stopped && db.Get(source).Version==a.Id,"uncheck restores the manual selection");
            db.Automatic(source,true);db.Switch(source,b.Id);
            check(!db.Get(source).AutoGroup && db.MatcherCount==0,"manual switch releases matcher");
            db.Automatic(source,true);
            var link=db.Links().Single(x=>x.Group=="A");
            db.Apply(link,new("beta",3),null);
            check(db.Links().Single(x=>x.Group=="A") is {Blocked:true,Enabled:false,Remote:"alpha"} && db.Get(source).AutoGroup,
                "remote move conflict pauses one group, retains original");
            db.ClearFactor("p","B");
            check(!db.Get(source).AutoGroup && db.MatcherCount==0 && db.Get(source).Version==null,"last valid candidate lost");
            db.Link("p","B","beta",false,2);
            check(!db.Get(source).AutoGroup,"rebind requires explicit enable");
            db.Automatic(source,true);
            db.Configure(source,Folder("logs"),true,true);
            check(db.MatcherCount==0 && !db.Get(source).AutoGroup,"pause releases matcher");
        }
    }

    void VerifiedCorrection()
    {
        using(var db=new Ledger(Folder("manual-conflict"),time))
        {
            var (a,b)=SetupTwoGroups(db);
            db.Link("p","A","alpha",true,21);
            db.IdentifyProvider=(_,_)=>new(a.GroupId,0);
            db.Automatic(source,true);
            void Referenced(string id)
            {
                time.Step(1);
                db.Live(source,new Usage(id,"s","m",db.Now,new(1000,0,0,0),1000)
                    {Credential=new("edge",21),ProviderTag="edge"},"sample");
            }
            Referenced("matched");
            db.ConfirmReference(source,"edge",21,a.GroupId);
            db.Switch(source,b.Id);
            Referenced("manual-error");Add(db,"unknown","s",tag:"edge");
            check(db.MatcherCount==0 && db.Suggestions(source).Length==0,"manual records need no live matching");
            db.Automatic(source,true);
            var s=db.Suggestions(source).Single();
            check(s.Count==1 && s.Target==a.Id && db.WalletOf("p").Spent==5,"confirmed numeric reference scopes manual mismatch");
            var plan=db.Preview(new(source,s.Target,[s.Branch],VerifiedOnly:true,Session:s.Session));
            db.Confirm(plan.Id);
            check(db.WalletOf("p").Spent==4 && db.Suggestions(source).Length==0,"manual correction never touches unverified member");
        }
    }

    void PublicationRecovery()
    {
        time.Set("2026-12-13T10:00:00+08:00");
        var publication=Folder("publication");
        using(var db=new Ledger(publication,time))
        {
            Setup(db);Add(db,"fast","a");Add(db,"slow","b",output:50);
            check(db.Stats(new(IncludeToday:true)).Total.Count==0 && db.HasPending && db.WalletOf("p").Balance==98,"instant money, delayed report");
            db.Summarize();
            check(db.Stats(new()).Total.Count==0 && db.Stats(new(IncludeToday:true)).Total.Count==2,"default complete days and provisional snapshot");
            time.Step(86400);Add(db,"third","c",output:45);
            for(int i=0;i<30;i++)
                db.Live(source,new("item"+i,"items","sample"+i,db.Now,new(1,0,0,0)),"test");
            db.Run("CREATE TEMP TRIGGER abort_publish BEFORE INSERT ON published BEGIN SELECT RAISE(ABORT,'simulated'); END");
            reject(()=>db.Summarize(),"interrupt after staged batches");
            check(db.HasPending && db.Stats(new(IncludeToday:true)).Total.Count==2,"previous complete revision remains visible");
        }
        using(var db=new Ledger(publication,time))
        {
            time.Step(86400);db.Summarize();
            var speed=db.ModelsReport(new(Model:"m"),true,null).Rows.Single();
            check(speed.Speed is {Tps:60,Samples:3,Days:2} && speed.Trend!["2026-12-13"].Tps==75,"session mean 75 then daily mean 60");
            var daily=db.Stats(new());
            var page=db.Stats(new(Page:1,Revision:daily.Revision));
            check(daily.Total.Count==33 && daily.Models.Count==25 && daily.More && page.Models.Count==6 && page.Total.Count==33 &&
                !daily.Models.Keys.Intersect(page.Models.Keys).Any() && !db.HasPending,"resume without duplication and stable model pages");
            var part=db.Details(new(Page:1,Revision:daily.Revision));
            check(part.Rows.Count==6 && part.Rows.Keys.SequenceEqual(page.Models.Keys) &&
                  db.Details(new(DetailDay:"2026-12-13",Revision:daily.Revision)).Rows.Count==1,"on-demand model and hourly detail queries");
            check(db.Summarize().Days.Length==0 && db.Stats(new()).Revision==daily.Revision,"empty publication skipped");
            var wrong=db.Publish("p","other",3,["m"]);
            db.Confirm(db.Preview(new(source,wrong.Id,[db.Branches(source).Last().Id])).Id);
            check(db.Stats(new()).Total.Cost["USD"]==3 && db.Stats(new()).Pending,"old report remains intact after repricing");
            db.Summarize();
            check(db.Stats(new(Page:1,Revision:daily.Revision)) is {Page:0} newer && newer.Total.Cost["USD"]==5,"new revision resets page and replaces dimensions");
        }
    }

    void Upgrade106()
    {
        using(var db=new Ledger(Folder("upgrade"),time))
        {
            Setup(db);Add(db,"one","session");db.Link("p","A","legacy");
            var link=db.Links().Single();
            db.Run("UPDATE config SET v=$0 WHERE k LIKE 'ratio:%'",Ledger.Pack(link with {TokenId=null,VerifiedFactor=null}));
            Scenario.Downgrade(db,106);
        }
        using(var db=new Ledger(Folder("upgrade"),time))
        {
            db.Summarize();
            check(db.Links().Length==0 && db.Get(source).Version!=null && db.Stats(new(IncludeToday:true)).Total.Count==1 &&
                db.WalletOf("p").Balance==99 && Directory.GetFiles(db.DatabaseFolder,"before-106-*.sqlite").Length==1,
                "106 migration retains manual billing, removes group-only binding, creates rollback");
        }
    }

    void ProviderIdentity()
    {
        var parser=new Parser();
        Usage? Parse(string src,string json)=>parser.Parse(src,JsonSerializer.Deserialize<JsonElement>(json));
        const string dsh="DeepSeek Harness";
        Parse(dsh,"""{"type":"session","id":"s","provider":"session"}""");
        Parse(dsh,"""{"type":"request/header","data":{"header":{"config":{"model":"old"}}}}""");
        check(Parse(dsh,"""{"type":"assistant/message","time":10,"data":{"turn":1,"step":1,"message":{"source":{"provider":"actual","model":"new"}},"usage":{"inputTokens":10,"outputTokens":1}}}""")
            is {ProviderTag:"actual",Model:"new"},"DSH message source takes priority");
        parser=new();
        Parse(source,"""{"type":"session_meta","payload":{"source":"vscode","originator":"codex_desktop","id":"x","model_provider":"old"}}""");
        Parse(source,"""{"type":"event_msg","timestamp":1,"payload":{"type":"thread_settings","model_provider_id":"new"}}""");
        Parse(source,"""{"type":"turn_context","timestamp":2,"payload":{"turn_id":"t","model":"m"}}""");
        check(Parse(source,"""{"type":"token_usage_record","timestamp":3,"payload":{"turn_id":"t","response_id":"r","usage":{"input_tokens":100,"output_tokens":10}}}""")
            is {ProviderTag:"new"},"Codex thread setting persists into next turn");
        var z=Folder("native/cli/db");
        File.WriteAllText(Combine(Folder("native/v2"),"provider_config.json"),
            """{"providerConfigRules":{"providerRules":[{"providerId":"z","authType":"api_key","apiKey":"fixture"}]}}""");
        check(Locations.Identify(new("Zcode",z),_=>null,(key,_)=>key=="fixture"?"matched":null,"z").GroupId=="matched","Zcode v2 provider rules");
        check(Locations.Identify(new("Claude Code",Folder("claude/projects")),_=>"global",(_,_)=>"wrong").GroupId==null,
            "no Claude fallback to invisible terminal configuration");
    }
}
