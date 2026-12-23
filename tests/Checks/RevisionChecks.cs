using Deck;
using static System.IO.Path;

sealed class RevisionChecks(string root,ManualClock time,Action<bool,string> check,Action<Action,string> reject)
{
    string Lab(string name)=>Scenario.Folder(root,name);

    public void Run()
    {
        MinuteWeights();
        Upgrade104();
        var path=Lab("minute");
        var serial=TimingAndCalibration(path);
        RestartAndRelocate(path,serial);
    }

    void MinuteWeights()
    {
        var accumulated=new Speed();
        var completedHour=new Speed();
        completedHour.Add(600,null,null,60000);
        accumulated.Merge(completedHour);
        accumulated.Add(600,null,null,3660000);
        check(accumulated.Value==10 && accumulated.Count==2,"current minute preserves previous hours in speed denominator");
    }

    void Upgrade104()
    {
        time.Set("2026-12-01T09:00:00+08:00");
        var prior=Lab("version-104");
        using(var db=new Ledger(prior,time))
        {
            db.Create(new("p","previous","USD"),25);
            var day=Rules.Day(db.Now,480);
            var receipt=new Evidence("original","p","b",db.Now-1000,db.Now,day,35,0,10,"远程到账");
            db.Run("INSERT INTO remote_reports VALUES('original','p',$0)",Ledger.Pack(receipt));
            db.Run("INSERT INTO movements VALUES('remote:original','p',$0,$1)",day,
                Ledger.Pack(new Movement("remote:original","p",day,"远程混合",10,7,Unit:"USD")));
            db.Run("INSERT INTO config VALUES('mark:original',$0)",Ledger.Pack(new Marker("混合",7,Unit:"USD")));
            Scenario.Downgrade(db,104);
        }
        using(var db=new Ledger(prior,time))
        {
            check(db.WalletOf("p") is {Balance:25,Credit:7,Gift:3},"104 old default receipts never inflate opening balance");
            db.Annotate("original",new("混合",8));
            check(db.WalletOf("p") is {Balance:25,Credit:8,Gift:2},"old credit reclassification is balance neutral");
        }
        using(var db=new Ledger(prior,time))
            check(db.WalletOf("p") is {Balance:25,Credit:8,Gift:2},"104 upgrade is idempotent");
    }

    long TimingAndCalibration(string path)
    {
        var logs=Lab("minute-source");
        time.Set("2026-12-01T23:57:00+08:00");
        long serial;
        using(var db=new Ledger(path,time))
        {
            db.Configure("Codex",logs,true,false,true);
            db.Create(new("p","test","USD"),50);
            db.Create(new("other","other","USD"));
            db.Model("m","待分组",Scenario.Standard);
            var v=db.Publish("p","standard",1,["m"]);
            var load=new Tokens(900000,800000,0,100000);
            check(db.ModelsReport(new(Model:"m"),false,load).Rows.Single().Cost?.TokensPerUnit==1000000m/1.36m,"standard tokens per unit without TPS");
            db.SetGroupKey(v.GroupId,new("mock","mask"));
            var b=db.Bind("p","New API","https://example.invalid","10");
            db.Link("p","standard","fixed");
            db.Automatic("Codex",true);db.SelectBalanceProvider("Codex","other");
            check(db.Get("Codex") is {BalanceProvider:"other",Version:null,AutoGroup:true},"balance-only supplier selection does not set prices");
            var modified=db.Now;
            db.Identify=_=>new(v.GroupId,modified);db.ConfigurationStamp=_=>"refresh";
            db.Scan();
            check(db.Get("Codex").BalanceProvider=="p" && db.Get("Codex").Version==v.Id,"automatic resolution switches supplier");
            db.Observe(b,new(db.Now,50,0));
            time.Step(20);
            void Add(string id,long at,long output,long? duration=null,long? start=null)
            {
                db.Live("Codex",new(id,"session","m",at,new(100,80,0,output),duration,Started:start),"minute");
                db.Scan();
            }
            Add("r1",db.Now-1,600);Add("r2",db.Now,600);
            time.Step(2);
            check(db.ReadMonitor("Codex",null).Minutes.All(t=>t==null),"exclude unfinished minute");
            time.Step(38);
            var report=db.ReadMonitor("Codex",null);
            serial=report.Sessions.Single().Serial;
            check(report.Minutes.Last() is {Rate:80,Tps:10,Basis:"请求估算"} && report.Sessions[0].Tps==10,"batched completions give independent estimates, never a 1ms denominator");
            db.Summarize();check(db.ModelsReport(new(IncludeToday:true),true,null).Rows.Count==0,"model samples wait for inactivity");
            var cost=db.ModelsReport(new(Model:"m",IncludeToday:true),false,null).Rows.Single();
            check(cost.Key==v.GroupId && cost.Speed==null && cost.Cost is {Tokens:1400,Priced:2},"model detail uses priced volume and stable group");
            time.Step(10);
            Add("r3",db.Now,100,null,db.Now-5000);
            time.Step(50);
            check(db.ReadMonitor("Codex",null).Minutes.Last() is {Tps:20,Basis:"请求估算"},"request duration is distinct from direct generation");
            time.Step(10);db.Scan();time.Step(51);
            Add("r4",db.Now,100,2500);
            time.Step(59);
            check(db.ReadMonitor("Codex",null).Minutes.Last() is {Tps:40,Basis:"生成计时"},"timing survives midnight");
            db.Observe(b,new(db.Now,49,1));
            time.Step(500);db.Scan();db.Observe(b,new(db.Now,49,1));
            var before=db.Comparisons("p",0).Single();
            var estimate=db.WalletOf("p").Spent;
            check(before.Estimate==estimate && before.Exact && before.Remote==1 && before.Count==4,"same account settled comparison");
            var preview=db.Calibrate("p",before,1,false);
            check(preview.Balance==49 && db.WalletOf("p").NetSpent==estimate,"calibration preview has no side effects");
            db.Calibrate("p",before,1,true);
            reject(()=>db.Calibrate("p",before,1,true),"stale calibration cannot double debit");
            check(db.WalletOf("p") is {Balance:49,NetSpent:1} && db.Diary("p",0,default).Sum(d=>d.Local)==1 &&
                db.PublishedStats(new(Analysis:true,IncludeToday:true)).Total.Cost["USD"]==estimate,"calibrate across days, preserve model estimates");
            db.Calibrate("p",db.Comparisons("p",0).Single(),.5m,true);
            check(db.WalletOf("p").NetSpent==.5m,"replace target once");
            db.Calibrate("p",db.Comparisons("p",0).Single(),null,true);
            check(db.WalletOf("p").NetSpent==estimate,"undo restores local estimate");
            db.Fund("f","p",10,1,null,null);
            db.Fund("f","p",9,3,null,null,expected:0);
            check(db.WalletOf("p") is {Gift:3,Credit:9} && db.WalletOf("p").Balance==62-estimate,"edit manual credit and gift totals");
            reject(()=>db.Fund("f","p",8,2,null,null,expected:0),"reject stale manual receipt");
            for(int i=0;i<20;i++){time.Step(1);db.Observe(b,new(db.Now,49,1));}
            check((long)db.One("SELECT count(*) FROM evidence")!<=2 && db.Observations("p").Length==2,"flat polling does not accumulate noise");
        }
        return serial;
    }

    void RestartAndRelocate(string path,long serial)
    {
        using(var db=new Ledger(path,time))
        {
            var report=db.ReadMonitor("Codex",null);
            check(report.Sessions.Single().Serial==serial && report.Minutes.Any(t=>t?.Tps==20),"cold replay stable serial and speed");
            time.Step(3600);
            check(db.ReadMonitor("Codex",null).Sessions.Length==0 && db.Branches("Codex").Length>0,"closed session removed only from monitor");
            var busy=Lab("existing");
            File.WriteAllText(Combine(busy,"deck.sqlite"),"preserve");
            reject(()=>db.RelocateOnExit(busy),"never overwrite a second ledger");
            db.RelocateOnExit(Lab("moved"));
        }
        using(var db=new Ledger(path,time))
        {
            check(!File.Exists(Combine(path,"deck.sqlite")) && db.WalletOf("p").Gift==3 && db.Bindings().Length==1,"database migration preserves settings and accounts");
            db.RelocateOnExit(path);
        }
        using(var db=new Ledger(path,time))
            check(db.DatabaseFolder==path && db.WalletOf("p").Credit==9,"return to original folder after migration");
    }
}
