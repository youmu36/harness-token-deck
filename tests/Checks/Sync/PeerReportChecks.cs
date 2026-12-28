using Deck;
using System.Text;

static partial class SyncChecks
{
    static async Task PeerReports(string root,Action<bool,string> check,Action<Action,string> reject)
    {
        var time=new ManualClock();
        time.Set("2026-12-01T10:00:00+08:00");
        var space=Ledger.Id();
        var store=new MemorySyncStore();
        using var a=new Ledger(Scenario.Folder(root,"report-publisher"),time);
        using var b=new Ledger(Scenario.Folder(root,"report-reader"),time);
        using var c=new Ledger(Scenario.Folder(root,"report-extra"),time);
        void Seed(Ledger db,string id,long output,bool cny=false)
        {
            db.Configure("Codex",Scenario.Folder(root,id+"-input"),true,false,true);
            db.Create(new(id,"设备供应商",cny?"CNY":"USD"),250);
            db.Model(id+"-model","待分组",Scenario.Standard with {Currency=cny?"CNY":"USD"});
            db.Switch("Codex",db.Publish(id,"历史折扣",.75m,[id+"-model"]).Id);
            time.Step(1);
            db.Live("Codex",new(id+"-private-id",id+"-private-session",id+"-model",db.Now,new(900,450,20,output),2000));
        }
        Seed(a,"alpha",100);
        time.Step(2);
        a.Live("Codex",new("never-visible","secret-branch","alpha-model",a.Now,new(300,150,0,200),1000));
        Seed(b,"beta",300);
        Seed(c,"gamma",700,true);
        time.Set("2026-12-02T10:00:00+08:00");
        b.Summarize();
        a.ConnectSync(space,new("笔记本",DailyUsage:true,Models:true,ReportGroups:true));
        b.ConnectSync(space,new("台式机"));
        c.ConnectSync(space,new("笔记本",DailyUsage:true));
        var publish=new SyncCoordinator(a,store);
        var receive=new SyncCoordinator(b,store);
        await publish.RunAsync();
        await new SyncCoordinator(c,store).RunAsync();
        await receive.RunAsync();
        var sender=a.Identity!;
        var filter=new Filter(Device:sender.Device,Lineage:sender.Lineage,Space:space);
        var reads=b.PeerDayReads;
        _=b.ReportDevices();
        check(b.PeerDayReads==reads,"source selector never scans daily reports");
        var remote=b.Stats(filter);
        var daily=remote.Periods["2026-12-01"];
        check(daily.Total==1500 && daily.Count==2 && daily.Rate==50 && daily.Tps==100 &&
            remote.Total.Cost["USD"]==a.Stats(new()).Total.Cost["USD"] && remote.Hours.Count==0 &&
            b.Stats(new()).Total.Total==1200,"remote daily bars use only the selected publisher and preserve local totals");
        var detail=b.Details(filter with {Revision=remote.Revision});
        _=b.ReportOptions(filter);
        _=b.Details(filter with {Revision=remote.Revision,Page=1});
        check(b.PeerDayReads==reads+1,"chart, filter and detail pages share one peer-day scan per revision");
        check(detail.Rows.Single().Key=="alpha-model" && detail.Rows.Single().Value.Total==1500 &&
            b.Stats(filter with {Mode="year"}).Periods["2026-12"].Total==1500,"model table and annual chart share the device scope");
        var analysis=filter with {Analysis=true,Topic="成本"};
        var report=b.Stats(analysis);
        var group=report.Groups.Single().Key;
        var supplier=report.Providers.Single().Key;
        check(group.Contains("历史折扣") && supplier.Contains("设备供应商") &&
            report.Trends[group]["2026-12-01"].Cost["USD"]==daily.Cost["USD"] &&
            report.Total.Components.SequenceEqual(a.Stats(new()).Total.Components) &&
            b.ReportOptions(analysis).Models.SetEquals(["alpha-model"]) &&
            b.Stats(analysis with {Provider=supplier,GroupId=group,Topic="缓存"}).Total.Rate==50,
            "publisher-only dimensions, components, trend, cache and model candidates are independent of local catalog");
        var speed=b.ModelsReport(filter,true,null).Rows.Single().Speed;
        check(speed==a.ModelsReport(new(),true,null).Rows.Single().Speed && speed is {Tps:125,Samples:2} &&
            b.ModelsReport(filter with {Model="alpha-model"},true,null).Rows.Single().Trend!["2026-12-01"].Tps==125 &&
            b.ModelsReport(filter,false,null).Rows.Single().Cost==a.ModelsReport(new(),false,null).Rows.Single().Cost,
            "model TPS uses the publisher's session average, not throughput, and cost performance uses priced tokens");
        var all=new Filter(Device:"all",Space:space);
        var sum=b.Stats(all);
        check(sum.Total is {Total:4300,Count:4,Rate:null,Tps:null} && sum.Periods["2026-12-01"].Rate==null &&
            sum.Total.Cost.Count==2 && sum.Total.Cost["USD"]==a.Stats(new()).Total.Cost["USD"]+b.Stats(new()).Total.Cost["USD"] &&
            b.Details(all with {Revision=sum.Revision}).Rows.Values.All(x=>x.Tps==null && x.Rate==null),
            "all devices include local once and keep USD and CNY separate without merged ratios");
        reject(()=>b.Stats(all with {Analysis=true}),"no cross-device analytical rates");
        reject(()=>b.ModelsReport(all,true,null),"all-devices model comparison rejected");
        reject(()=>b.SessionCosts(filter),"session rows cannot leak from local to remote");
        reject(()=>b.Details(filter with {DetailDay="2026-12-01"}),"remote hours cannot fall back to local rows");
        reject(()=>b.Stats(filter with {Space=Ledger.Id()}),"stale report cannot cross spaces");
        var reference=a.LastHead(sender,sender.Device,sender.Lineage)!.Files.Single();
        var bytes=store.Files[reference.Path];
        var plain=ReportCompression.UnpackPart(bytes);
        var json=Encoding.UTF8.GetString(plain);
        check(bytes.Length<plain.Length && !json.Contains("private-session") && !json.Contains("secret-branch") &&
            !json.Contains("never-visible") && !json.Contains("slots") && !json.Contains("hour"),
            "compressed daily report carries no raw session, branch, hour or minute keys");
        reject(()=>SyncFormat.Decode<MonthPart>("{\"brotli\":\"AA==\",\"length\":\"99999999\"}"u8.ToArray()),
            "oversized expanded payload rejected");
        var legacy=a.ExportMonth("usage","2026-12");
        var old=legacy with {Schema=2,Days=legacy.Days.Select(d=>d with {Speeds=null,Rows=[..d.Rows.Select(row=>row with {Report=null})]}).ToArray()};
        check(SyncFormat.Decode<MonthPart>(SyncFormat.Encode(old)).Days.Single().Rows[0].Report==null,
            "legacy uncompressed daily JSON remains readable");
        await receive.RunAsync();
        check(b.Stats(all).Total.Total==4300 && b.Stats(filter).Revision==remote.Revision,"duplicate pull does not repeat chart contributions");
        b.ExcludeUsage(sender.Device,sender.Lineage,"Codex","2026-12-01","2026-12-01",true);
        check(b.Stats(filter).Total.Count==0 && b.Stats(all).Total.Total==2800 &&
            b.Details(filter with {Revision=remote.Revision}).Revision!=remote.Revision &&
            b.ModelsReport(filter,true,null).Rows.Count==0,"source exclusion invalidates pages, speed and charts together");
        b.ExcludeUsage(sender.Device,sender.Lineage,"Codex","2026-12-01","2026-12-01",false);
        a.ChangeSync(sender.Settings with {ReportGroups=false,Models=false});
        await publish.RunAsync();await receive.RunAsync();
        var privateDay=a.ExportMonth("usage","2026-12");
        var privateText=Ledger.Pack(privateDay);
        check(!privateText.Contains("历史折扣") && !privateText.Contains("设备供应商") && !privateText.Contains("alpha-model") &&
            b.Stats(filter).Models.Single().Key=="未共享模型名" &&
            b.Stats(analysis).Providers.Single().Key=="" && b.Stats(all).Total.Total==4300,
            "withdrawn model and group names disappear without losing aggregate usage");

        Seed(a,"yuan",150,true);
        await publish.RunAsync();await receive.RunAsync();
        var mixed=b.Stats(analysis with {IncludeToday=true});
        var parts=mixed.Dimensions!.Components;
        check(parts.Count==2 && parts["USD"].Sum()==mixed.Total.Cost["USD"] && parts["CNY"].Sum()==mixed.Total.Cost["CNY"] &&
            b.ModelsReport(filter with {IncludeToday=true},false,null).Rows.Count==2,
            "hidden supplier names keep component prices and value comparisons separated by currency");
        var prior=b.Stats(filter with {IncludeToday=true});
        time.Step(660);
        check((await publish.RunAsync()).Uploaded>0,"newly finalized session speed triggers a daily upload without additional usage");
        await receive.RunAsync();
        check(b.Stats(filter with {IncludeToday=true}).Revision!=prior.Revision &&
            b.ModelsReport(filter with {IncludeToday=true},true,null).Rows.Single().Speed?.Days==2,
            "late speed publication invalidates the old day and adds only finalized samples");

        time.Set("2026-12-03T10:00:00+08:00");
        a.ChangeSync(sender.Settings with {Unassigned=true});
        a.Switch("Codex",null);
        time.Step(1);
        a.Live("Codex",new("a0","shared-sample","alpha-model",a.Now,new(100,50,0,10),1000));
        a.Switch("Codex",a.Publish("alpha","新组",1,["alpha-model"]).Id);
        time.Step(1);
        a.Live("Codex",new("a1","shared-sample","alpha-model",a.Now,new(100,50,0,990),9000));
        time.Step(660);
        await publish.RunAsync();await receive.RunAsync();
        var current=filter with {IncludeToday=true};
        var value=b.ModelsReport(current,true,null).Rows.Single(x=>x.Key=="alpha-model").Speed;
        var source=a.ModelsReport(new(IncludeToday:true),true,null).Rows.Single(x=>x.Key=="alpha-model").Speed;
        check(value==source && b.ModelsReport(current with {Model="alpha-model"},true,null).Rows.Any(x=>x.Key==""),
            "a session spanning assigned and unassigned requests contributes once to the publisher's model overview");
        a.ChangeSync(sender.Settings);
        await publish.RunAsync();await receive.RunAsync();
        check(a.ExportMonth("usage","2026-12").Days.SelectMany(x=>x.Speeds??[]).All(x=>!x.IncludesUnassigned) &&
            b.Stats(current).Total.Total==a.Stats(new(IncludeToday:true)).Total.Total-110,
            "revoking unassigned use also removes those speed samples from the model overview");
    }
}
