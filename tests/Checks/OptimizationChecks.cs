using Deck;
using Deck.Sources;
using System.Text.Json;
using static System.IO.Path;

static class OptimizationChecks
{
    const string source="WorkBuddy";

    public static async Task Run(string root,ManualClock time,Action<bool,string> check,Action<Action,string> reject)
    {
        time.Set("2026-12-17T12:00:00+08:00");
        await CheckWatcher(root,time,check);
        CheckPreviewAndKeys(root,time,check,reject);
        await CheckRouting(root,time,check);
        await CheckTimers(root,check);
    }

    static async Task CheckWatcher(string root,ManualClock time,Action<bool,string> check)
    {
        var input=Scenario.Folder(root,"watch-input");
        var dbPath=Scenario.Folder(root,"watch-test");
        string Line(int n,long at,string tag="edge")=>JsonSerializer.Serialize(new {id=n.ToString("D5"),sessionId="s"+n,timestamp=at,
            requestModelId="m",provider_id=tag,providerData=new {rawUsage=new {prompt_tokens=10,completion_tokens=5}}})+"\n";
        string file=Combine(input,"0.jsonl");
        using(var db=new Ledger(dbPath,time))
        {
            db.Configure(source,input,true,false,true);
            for(int i=0;i<1000;i++)File.WriteAllText(Combine(input,i+".jsonl"),"");
            db.Scan();
            check(db.LastScan(source) is {Full:true,Files:1000,Parsed:32,Behind:true},"bounded first directory scan");
            for(int i=0;i<31;i++)db.Scan();
            check(!db.Get(source).Behind && (long)db.One("SELECT count(*) FROM file_stamps")! ==1000,"unchanged backlog retained until all 1000 stamps committed");
            db.Scan();
            check(db.LastScan(source) is {Full:false,Files:0,Parsed:0,Bytes:0,Behind:false},"no candidate opened on quiet scan");
            File.WriteAllText(file,Line(1,db.Now));
            await Task.Delay(120);
            check(db.Usage(source,false,null,false).Total.Count==0,"watcher cannot ingest before deadline");
            db.Scan();
            check(db.LastScan(source) is {Full:false,Files:1,Parsed:1,Bytes:>0},"one changed path in a 1000 file tree");
            var before=File.GetLastWriteTimeUtc(file);
            string swap=Combine(input,"temp");
            File.WriteAllText(swap,Line(2,db.Now));
            File.SetLastWriteTimeUtc(swap,before);
            File.Move(swap,file,true);
            await Task.Delay(100);
            db.Scan();
            check(db.Usage(source,false,null,false).Total.Count==2,"same stamp and name replacement uses physical identity");
            File.AppendAllText(file,Line(3,db.Now));
            db.Scan(true);
            check(db.LastScan(source) is {Full:true,Files:1000,Parsed:1} && db.Usage(source,false,null,false).Total.Count==3,
                "manual discovery verifies all identities without replay");
            time.Step(600);db.Scan();
            check(db.LastScan(source) is {Full:true,Files:1000,Parsed:0},"scheduled complete verification");
            db.Configure(source,input,true,true);
            File.AppendAllText(file,Line(4,db.Now));
            db.Scan();
            check(db.Usage(source,false,null,false).Total.Count==3,"paused watchers do not consume logs");
            db.Configure(source,input,true,false);db.Scan();
            check(db.LastScan(source) is {Full:true,Parsed:1},"resume reconciles changes while paused");
            // Reuse this tree for both an in-place rewrite and a truncation after the backlog drained.
            File.WriteAllText(file,Line(5,db.Now)+Line(6,db.Now)+Line(7,db.Now));
            File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddSeconds(1));db.Scan(true);
            File.WriteAllText(file,"");db.Scan(true);File.WriteAllText(file,Line(8,db.Now));db.Scan(true);
            check(db.Usage(source,false,null,false).Total.Count==8,"same-size rewrite and truncate resume");
            var draft=db.Plan(source);
            check((long)db.One("SELECT count(*) FROM import_files")! ==1000,"import freezes paths separately from progress");
            db.DiscardImport(draft.Id);
            check(db.One("SELECT 1 FROM import_files")==null,"dismissed import releases disk manifest");
            Scenario.Downgrade(db,105);
        }
        using(var db=new Ledger(dbPath,time))
        {
            db.Scan();
            check(db.LastScan(source) is {Full:true,Parsed:0} && db.Usage(source,false,null,false).Total.Count==8,
                "105 upgrade rebuilds disk stamp index without replay");
            var sessions=Scenario.Folder(root,"watch-codex/sessions");
            db.Configure("Codex",sessions,true,false,true);db.Scan();
            var archive=Scenario.Folder(root,"watch-codex/archived_sessions");
            File.WriteAllText(Combine(archive,"old.jsonl"),"");db.Scan();
            check(db.LastScan("Codex") is {Full:true,Parsed:1},"archive created after launch included");
        }
    }

    static void CheckPreviewAndKeys(string root,ManualClock time,Action<bool,string> check,Action<Action,string> reject)
    {
        var book=Scenario.Folder(root,"opt-cache");
        var dir=Scenario.Folder(root,"opt-cache-input");
        var quote=new Quote("USD",1000,new(1,1,1,10));
        string previewId,second,first;
        using(var db=new Ledger(book,time))
        {
            db.Configure(source,dir,true,false,true);
            db.Create(new("p","P","USD"),100);
            db.Model("m","待分组",quote);
            var g=db.Publish("p","old",1,["m"]);
            var h=db.Publish("p","new",2,["m"]);
            first=g.Id;second=h.Id;
            db.Switch(source,g.Id);
            void Add(string id,long at)=>db.Live(source,new(id,"session","m",at,new(10,2,0,10),1000));
            Add("1",db.Now);
            time.Step(60);
            var a=db.ReadMonitor(source,null);
            check(a.Minutes.Last()?.Cost?["USD"]==.11m,"initial minute cost");
            Add("2",db.Now);
            check(db.Usage(source,false,null,true).Total is {Count:2,Tps:10} && db.Usage(source,true,null,true).Total.Tps==10,"current minute excluded from speed in both windows");
            time.Step(60);
            var b=db.ReadMonitor(source,null);
            check(ReferenceEquals(b.Minutes[^2],a.Minutes[^1]) && b.Minutes[^1]?.Cost?["USD"]==.11m,"monitor shifts existing minutes");
            Add("late",db.Now-10000);
            check(db.ReadMonitor(source,null).Minutes[^1]?.Cost?["USD"]==.22m,"late member rebuilds retained minute");
            Scope scope=new(source,h.Id,From:db.Now-120000,Until:db.Now);
            var previous=db.Preview(scope);
            var latest=db.Preview(scope);
            db.DiscardPreview(previous.Id);
            reject(()=>db.Confirm(previous.Id),"superseded draft can never commit");
            check(db.PendingPreview()?.Id==latest.Id && (long)db.One("SELECT count(*) FROM reprice_members")! ==3,"only one exact frozen member set on disk");
            previewId=latest.Id;
            var backup=Combine(root,"no-preview.deck");
            db.Backup(backup);Ledger.Restore(backup,Combine(root,"no-preview"));
            using var copy=new Ledger(Combine(root,"no-preview"),time);
            check(copy.PendingPreview()==null && copy.One("SELECT 1 FROM reprice_members")==null,"backup excludes draft metadata and members");
        }
        using(var db=new Ledger(book,time))
        {
            check(db.PendingPreview()?.Id==previewId,"cold restart restores latest valid draft");
            db.ReadMonitor(source,null);
            db.Confirm(previewId);db.Confirm(previewId);
            check(db.ReadMonitor(source,null).Minutes[^1]?.Cost?["USD"]==.44m && db.PendingPreview()==null &&
                db.One("SELECT 1 FROM reprice_members")==null && db.WalletOf("p").Spent==.66m,"one correction invalidates minute costs and clears draft");
            var p=db.Preview(new(source,first,From:db.Now-120000,Until:db.Now));
            db.DiscardPreview(p.Id);
            reject(()=>db.Confirm(p.Id),"dismissed draft is gone");
            p=db.Preview(p.Scope);
            time.Step(480);db.Scan();
            reject(()=>db.Confirm(p.Id),"changed settlement invalidates before-image");
            check(db.PendingPreview()==null,"invalidated draft pruned on recovery");
            var alias=db.Version(second).GroupId;
            var old=db.Version(first).GroupId;
            const string origin="https://example.invalid";
            db.SetGroupKey(alias,new("beta","••••"));
            db.SetGroupKey(old,new("alpha","••••"));
            db.Link("p",db.Version(first).Group,"a");db.Link("p",db.Version(second).Group,"b",tokenId:2);
            check(db.MatchKey("one",null,_=>"one").Conflict,"duplicate full keys never pick first");
            foreach(var address in new[]{origin,"https://else.invalid"})
                check(db.MatchKey("one",address,x=>x=="alpha"?"one":"two").GroupId==old,
                    "full-key match independent of address and identical masks at "+address);
            reject(()=>db.Bind("p","New API","https://example.invalid","1",keyGroup:old,expectedFile:"alpha"),"account endpoints reject group key");
            reject(()=>db.Bind("p","sub2api","https://else.invalid",null,keyGroup:old,expectedFile:"alpha"),"reuse cannot change domain");
            reject(()=>db.Bind("p","sub2api","https://else.invalid",null,keyGroup:old,expectedFile:"alpha",confirmedSite:origin),"stale domain approval rejected");
            var account=db.Bind("p","sub2api",origin,null,keyGroup:old,expectedFile:"alpha",confirmedSite:origin);
            reject(()=>db.Bind("p","sub2api","https://else.invalid",null,keyGroup:old,expectedFile:"alpha",confirmedSite:"https://else.invalid"),"site pinned to authorized key");
            check(account.Id!="alpha" && db.CredentialFile(account)=="alpha","separate baseline and explicit key reference");
            db.SetGroupKey(old,new("alpha2","••••"));
            reject(()=>db.CredentialFile(account),"replacement revokes remote key permission");
            reject(()=>db.Bind("p","sub2api","https://example.invalid",null,keyGroup:old,expectedFile:"alpha",confirmedSite:origin),"stale permission rejected");
            var renewed=db.Bind("p","sub2api",origin,null,keyGroup:old,expectedFile:"alpha2",confirmedSite:origin);
            db.Profile("p","renamed");
            check(db.CredentialFile(renewed)=="alpha2","rename keeps the approved balance site");
            reject(()=>db.CredentialFile(renewed with {Address="https://else.invalid"}),"cannot forward previous permission");
            db.ChangeState("p",old,"archived");
            check(db.Remote("p")==null,"archive stops group-backed balance checks");
        }
    }

    static async Task CheckRouting(string root,ManualClock time,Action<bool,string> check)
    {
        var logs=Scenario.Folder(root,"opt-codex/sessions");
        var config=Combine(root,"opt-codex","config.toml");
        var auth=Combine(root,"opt-codex","auth.json");
        var src=new Source("Codex",logs);
        KeyMatch Detect()=>Locations.Identify(src,_=>null,(_,_)=>"ok");
        File.WriteAllText(config,"model_provider='edge'\n[model_providers.edge]\nbase_url='https://example.invalid'");
        File.WriteAllText(auth,"""{"auth_mode":"chatgpt","OPENAI_API_KEY":"fixture"}""");
        check(Detect().Conflict,"OAuth is never inferred as a local API key");
        File.WriteAllText(auth,"""{"OPENAI_API_KEY":"fixture"}""");
        File.AppendAllText(config,"\napi_key_helper='ignored'");
        check(Detect().Conflict,"credential helpers are neither executed nor bypassed");
        File.WriteAllText(config,"model_provider='a'\nmodel_provider='b'");
        check(Detect().Conflict,"duplicate TOML selection refused");
        File.WriteAllText(config,"model_provider='edge'");
        File.WriteAllText(auth,"""{"OPENAI_API_KEY":"aaaa…bbbb"}""");
        check(Detect().Conflict,"mask alone is not a key");
        using var db=new Ledger(Combine(root,"opt-routes"),time);
        db.Create(new("p","P","USD"),20);
        db.Model("m","待分组",new("USD",1000,new(1,1,1,10)));
        var g=db.Publish("p","first",1,["m"]);var h=db.Publish("p","second",2,["m"]);
        db.SetGroupKey(g.GroupId,new("a","••••"));db.SetGroupKey(h.GroupId,new("b","••••"));
        db.Configure(src.Name,logs,true,false,true);
        KeyMatch key=new(g.GroupId,db.Now);
        db.Identify=_=>key;db.IdentifyProvider=(_,_)=>key;
        db.Link("p","first","a");db.Link("p","second","b",tokenId:2);
        db.Automatic(src.Name,true);
        void Add(string id,long at,long? start,string? tag=null)=>db.Live(src.Name,
            new Usage(id,id,"m",at,new(1000,0,0,0),Started:start){ProviderTag=tag},"log");
        time.Step(10);Add("1",db.Now,db.Now-1000);
        db.Scan();time.Step(10);
        key=new(h.GroupId,db.Now-3000);
        Add("cross",db.Now,db.Now-5000);Add("late",db.Now-12000,null);Add("future",db.Now+1,db.Now);
        Add("2",db.Now,db.Now-1000);
        check(db.WalletOf("p").Spent==3,"changed default rejects cross-key, late and future requests");
        check(db.Routes(src.Name).Single().Previous is {} previous && previous.Group==g.GroupId && previous.Until==key.Modified,
            "key rotation retains the last interval without raw configuration");
        db.Live(src.Name,new Usage("concurrent","1","m",db.Now,new(1000,0,0,0),Started:db.Now-1000),"log");
        check(db.WalletOf("p").Spent==3 && db.Routes(src.Name).Single().Notice!=null,"active session across a key swap is ambiguous");
        db.Scan();time.Step(1);db.BindRoute(src.Name,"edge",g.GroupId,null);
        db.IdentifyProvider=(_,_)=>new(null,0);
        Add("missing",db.Now,null,"edge");
        check(db.WalletOf("p").Spent==3 && db.Routes(src.Name).Single(r=>r.Tag=="edge").Notice!=null,"legacy mapping cannot price without a key");
        var firstDir=Scenario.Folder(root,"dedup");
        db.Configure("WorkBuddy",firstDir,true,false,true);
        db.Configure("Claude Code",firstDir,true,false,true);
        db.Switch("WorkBuddy",g.Id);db.Switch("Claude Code",h.Id);
        db.Bind("p","New API","https://example.invalid","11");
        db.Link("p","first","a",true);db.Link("p","second","b",true,2);
        int balances=0,factors=0;
        await using var balance=new BalanceClock(db,time,(_,_)=>{balances++;return Task.FromResult(new Reading(0,10));});
        await using var factor=new FactorClock(db,time,(_,l,_)=>{factors++;return Task.FromResult(new SiteRatio(l.Remote,1));});
        db.AccountStarted+=p=>balance.Refresh(p).GetAwaiter().GetResult();
        db.SessionStarted+=(p,g)=>factor.Check(p,g).GetAwaiter().GetResult();
        time.Step(4);
        for(int i=1;i<=3;i++)
        {
            var stamp=time.GetUtcNow().ToString("O");
            File.WriteAllLines(Combine(firstDir,i+".jsonl"),[
                JsonSerializer.Serialize(new {id=i.ToString(),sessionId="s"+i,timestamp=stamp,requestModelId="m",providerData=new {rawUsage=new {prompt_tokens=10,completion_tokens=5}}}),
                JsonSerializer.Serialize(new {type="assistant",sessionId="s"+i,timestamp=stamp,message=new {id=i.ToString(),model="m",usage=new {input_tokens=10,output_tokens=5}}})]);
        }
        db.Scan();
        check(balances==1 && factors==2 && db.Usage("WorkBuddy",false,null,false).Total.Count==3 &&
            db.Usage("Claude Code",false,null,false).Total.Count==3,"six sessions across files and sources query one account and two groups once each");
        db.Scan(true);
        check(balances==1 && factors==2,"empty manual scan cannot repeat network queries");
    }

    sealed class ScheduleTime:TimeProvider
    {
        DateTimeOffset current=DateTimeOffset.Parse("2026-12-17T12:00:20Z");
        public override DateTimeOffset GetUtcNow()=>current;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>current.UtcTicks;
        internal readonly List<Alarm> Timers=[];
        public override ITimer CreateTimer(TimerCallback callback,object? state,TimeSpan dueTime,TimeSpan period)
        {
            var timer=new Alarm(this,callback,state);
            Timers.Add(timer);
            timer.Change(dueTime,period);
            return timer;
        }
        public void Step(int seconds)
        {
            current=current.AddSeconds(seconds);
            foreach(var timer in Timers)timer.Fire();
        }
        internal sealed class Alarm(ScheduleTime time,TimerCallback callback,object? state):ITimer
        {
            public DateTimeOffset? Due;
            public TimeSpan Period;
            public int Calls;
            public bool Change(TimeSpan dueTime,TimeSpan period)
            {
                Period=period;
                Due=dueTime==Timeout.InfiniteTimeSpan?null:time.GetUtcNow()+dueTime;
                return true;
            }
            public void Fire()
            {
                if(Due==null || Due>time.GetUtcNow())return;
                Change(Period,Period);Calls++;callback(state);
            }
            public void Dispose()=>Due=null;
            public ValueTask DisposeAsync(){Dispose();return default;}
        }
    }
    static async Task CheckTimers(string root,Action<bool,string> check)
    {
        var time=new ScheduleTime();
        using var db=new Ledger(Combine(root,"timer-plan"),time);
        int count=0;
        await using var b=new BalanceClock(db,time,(_,_)=>++count==1?Task.FromException<Reading>(new TimeoutException()):Task.FromResult(new Reading(0,10)));
        await using var f=new FactorClock(db,time,(_,_,_)=>Task.FromResult(new SiteRatio("test",1)));
        b.Start();f.Start();
        time.Step(60);
        check(time.Timers.Count==0,"unbound clocks allocate no timers");
        db.Create(new("p","P","USD"));
        db.Bind("p","New API","https://example.invalid","1");
        await b.Wait();
        var account=time.Timers.Single();
        check(count==1 && account.Due==time.GetUtcNow().AddSeconds(15),"binding refreshes once and schedules one-shot retry");
        time.Step(14);check(account.Calls==0,"no one-second polling before retry");
        time.Step(1);await b.Wait();
        check(count==2 && account.Due==time.GetUtcNow().AddSeconds(285),"retry preserves original idle deadline");
        db.Publish("p","local",1,[]);
        db.Link("p","local","test",true);
        var factor=time.Timers.Last();
        check(factor.Due==time.GetUtcNow().AddSeconds(25) && factor.Period.TotalMinutes==1,"factor clock aligns with the next full minute");
        time.Step(25);time.Step(59);
        check(factor.Calls==1 && account.Calls==1,"one minute tick, no recurring SQL balance checks");
        db.ClearFactor("p","local");
        check(factor.Due==null,"last link disabled stops minute timer");
        db.Unbind("p");
        check(account.Due==null,"unbinding cancels outstanding deadline");
    }
}
