using Deck;
using Deck.Sources;
using System.Text.Json;
using static System.IO.Path;

static class CodexTimingChecks
{
    public static void Run(string root,Action<bool,string> check)
    {
        LongRequests(root,check);
        var time=new ManualClock();
        time.Set("2026-12-15T13:00:00+08:00");
        using(var resumed=new Ledger(Scenario.Folder(root,"resume-rate"),time))
        {
            resumed.Configure("Codex",Scenario.Folder(root,"resume-input"),true,false,true);
            time.Step(20);
            resumed.Live("Codex",new("first","chat","m",resumed.Now,new(1,0,0,200),10000,Started:resumed.Now-10000));
            var first=resumed.ReadMonitor("Codex",null).Sessions.Single();
            time.Step(480);
            check(resumed.ReadMonitor("Codex",null).Sessions.Single() is {Tps:null,AverageTps:20},"frozen live clock clears without losing average");
            time.Step(750);
            resumed.Live("Codex",new("second","chat","m",resumed.Now,new(1,0,0,600),120,Started:resumed.Now-20000));
            var active=resumed.ReadMonitor("Codex",null).Sessions.Single();
            check(first.Session==active.Session && active.Tps==30 && active.AverageTps==800000m/30000 &&
                resumed.UsageSessions("Codex",true,0).Sessions.Single().Tps==30,"resumed branch uses fresh 20s not the 120ms final item; one weighted session");
            time.Step(1300);
            resumed.Live("Codex",new("third","chat","m",resumed.Now,new(1,0,0,900),150));
            check(resumed.ReadMonitor("Codex",null).Sessions.Single() is {Tps:null,Tokens:1703} &&
                (long)resumed.One("SELECT count(*) FROM speed_input")! ==1,"missing resume boundary does not invent TPS or discard billed tokens");
        }
        time.Set("2026-12-15T13:00:00+08:00");
        var input=Scenario.Folder(root,"timing-input");
        var path=Combine(input,"session.jsonl");
        var home=Combine(root,"timing-book");
        const string source="Codex";
        long start=time.GetUtcNow().ToUnixTimeMilliseconds()+1000;
        string Line(long delta,string type,object payload)=>JsonSerializer.Serialize(new{type,timestamp=start+delta,payload});
        string Call(string kind)=>Line(40000,"response_item",new{type=kind});
        string UsageLine(int output)=>Line(42000,"token_usage_record",new{turn_id="turn",response_id="result",
            usage=new{input_tokens=500,output_tokens=output,reasoning_output_tokens=300}});
        string[] prefix=[
            Line(0,"session_meta",new{id="test-session",source="vscode",originator="codex_desktop"}),
            Line(0,"turn_context",new{turn_id="turn",model="m"}),
            Line(39200,"event_msg",new{type="item_completed",turn_id="turn",item=new{type="Reasoning"},
                started_at_ms=start+39000,completed_at_ms=start+39200})
        ];
        File.WriteAllLines(path,[..prefix,Call("custom_tool_call"),UsageLine(1200)]);
        var parsed=Reader.Read(source,Reader.Freeze(path),new(),default);
        var tool=parsed.Items.Single();
        check(tool is {Duration:null,HasToolCall:true} && tool.OutputEnd-tool.Started==40000,
            "tool output includes argument generation and excludes late Codex usage reporting");

        // Simulate the previous release's saved partial duration and unchanged file stamp.
        decimal balance;
        using(var db=new Ledger(home,time))
        {
            db.Configure(source,input,true,false,true);
            db.Create(new("local","Local","USD"),100);
            db.Model("m","OpenAI",new("USD",1000,new(1,1,1,1)));
            db.Switch(source,db.Publish("local","one",1,["m"]).Id);
            time.Step(70);
            db.Commit(db.Get(source),path,parsed with {Items=[tool with {Duration=1000}]},false,null);
            balance=db.WalletOf("local").Balance;
            check(db.ReadMonitor(source,null).Sessions.Single().Tps==1200,"reproduce inflated partial item rate");
        }
        using(var db=new Ledger(home,time))
        {
            db.Scan();
            var monitor=db.ReadMonitor(source,null);
            check(monitor.Sessions.Single() is {Tps:30,AverageTps:30,AverageBasis:"请求估算"} &&
                monitor.Minutes.Last() is {Tps:30,Basis:"请求估算"},"startup repairs old tool timing from matching evidence");
            check(db.Usage(source,false,null,true).Total is {Count:1,Tps:30,Output:1200} &&
                db.Usage(source,true,null,false).Total.Tps==30 && db.WalletOf("local").Balance==balance,
                "hour, rolling and session timing agree without a second debit");
            time.Step(610);db.Scan();db.Summarize();
            check(db.ModelsReport(new(IncludeToday:true),true,null).Rows.Single().Speed is {Tps:30,Basis:"请求估算"} &&
                db.PublishedStats(new(IncludeToday:true)).Total is {Tps:30,Count:1},"corrected timing reaches both reports");
        }
        using(var db=new Ledger(home,time))
        {
            db.Scan();
            check(db.Usage(source,false,null,true).Total.Tps==30 && db.WalletOf("local").Balance==balance &&
                db.LastScan(source)?.Parsed==0,"repeat startup keeps exact charges and timing");
        }
        // A checkpoint can be persisted between the tool call and its usage record.
        File.WriteAllLines(path,[..prefix,Call("function_call")]);
        var split=Combine(root,"timing-split");
        time.Set("2026-12-15T13:00:00+08:00");
        using(var db=new Ledger(split,time))
        {
            db.Configure(source,input,true,false,true);
            time.Step(41);db.Scan();
        }
        File.AppendAllText(path,UsageLine(1200)+"\n");
        time.Step(30);
        using(var db=new Ledger(split,time))
        {
            db.Scan();
            check(db.ReadMonitor(source,null).Sessions.Single() is {Tps:30,AverageTps:30,Tokens:1700},
                "mid-turn restart preserves tool context and uses log times for offline completions");
        }
    }

    internal static async Task RepublishedTiming(string root,Action<bool,string> check)
    {
        var time=new ManualClock();
        time.Set("2026-12-15T09:59:59+08:00");
        var folder=Scenario.Folder(root,"republish-input");
        var log=Combine(folder,"turns.jsonl");
        var book=Combine(root,"republish-book");
        var space=Ledger.Id();
        var store=new MemorySyncStore();
        using var peer=new Ledger(Combine(root,"republish-peer"),time);
        peer.ConnectSync(space,new("peer"));
        var pull=new SyncCoordinator(peer,store);
        Filter scope;
        using(var db=new Ledger(book,time))
        {
            db.ConnectSync(space,new("source",Unassigned:true,Models:true));
            scope=new(IncludeToday:true,Space:space,Device:db.Identity!.Device,Lineage:db.Identity.Lineage);
            db.Configure("Codex",folder,true,false,true);
            var start=db.Now+1000;
            string Row(long second,string type,object payload)=>JsonSerializer.Serialize(new{timestamp=start+second*1000,type,payload});
            File.WriteAllLines(log,[
                Row(0,"session_meta",new{id="s",source="vscode",originator="codex_desktop"}),
                Row(0,"turn_context",new{turn_id="first",model="m"}),
                Row(10,"token_usage_record",new{turn_id="first",response_id="one",usage=new{input_tokens=100,output_tokens=100}}),
                Row(610,"turn_context",new{turn_id="next",model="m"}),
                Row(1810,"token_usage_record",new{turn_id="next",response_id="two",usage=new{input_tokens=100,output_tokens=36200}})]);
            time.Step(2500);
            var batch=Reader.Read("Codex",Reader.Freeze(log),new(),default);
            // Earlier releases rejected every resumed interval of at least eight minutes.
            db.Commit(db.Get("Codex"),log,batch with {Items=[batch.Items[0],batch.Items[1] with {Duration=0}]},false,null);
            await new SyncCoordinator(db,store).RunAsync();
            await pull.RunAsync(pullOnly:true);
            check(peer.Stats(scope).Total is {Count:2,Total:36500,Tps:10} &&
                peer.ModelsReport(scope,true,null).Rows.Single().Speed is {Tps:10,Missing:1},
                "peer sees old missing timing before verified correction");
        }
        using(var db=new Ledger(book,time))
        {
            db.Scan();
            var publish=new SyncCoordinator(db,store);
            await publish.RunAsync();await pull.RunAsync(pullOnly:true);
            check(db.Stats(new(IncludeToday:true)).Total.Tps==30 &&
                peer.Stats(scope).Total is {Count:2,Total:36500,Tps:30} &&
                peer.ModelsReport(scope,true,null).Rows.Single().Speed is {Tps:30,Missing:0} &&
                (await publish.RunAsync()).Uploaded==0 && (await pull.RunAsync(pullOnly:true)).Downloaded==0,
                "republished 20-minute timing excludes user idle time and replaces peer statistics once");
        }
    }

    static void LongRequests(string root,Action<bool,string> check)
    {
        const string source="Codex";
        var time=new ManualClock();
        time.Set("2026-12-15T12:59:59+08:00");
        var folder=Scenario.Folder(root,"long-input");
        var path=Combine(folder,"rollout.jsonl");
        var home=Combine(root,"long-book");
        long start=time.GetUtcNow().ToUnixTimeMilliseconds()+1000;
        string Line(long second,string type,object payload)=>JsonSerializer.Serialize(new{type,timestamp=start+second*1000,payload});
        string Bill(long second,string response,int output)=>Line(second,"token_usage_record",new{turn_id="t",response_id=response,
            usage=new{input_tokens=100,cached_input_tokens=80,output_tokens=output,reasoning_output_tokens=output/2}});
        using(var db=new Ledger(home,time))
        {
            db.Configure(source,folder,true,false,true);
            db.Create(new("p","Local","USD"),100);
            db.Model("m","OpenAI",new("USD",1000,new(1,1,1,1)));
            db.Switch(source,db.Publish("p","one",1,["m"]).Id);
            File.WriteAllLines(path,[
                Line(0,"session_meta",new{id="slow",source="vscode",originator="codex_desktop"}),
                Line(0,"turn_context",new{turn_id="t",model="m"})]);
            time.Step(290);db.Scan();
            check(db.ReadMonitor(source,null).Sessions.Length==0,"no speculative output during a silent turn");
            File.AppendAllLines(path,[
                Line(300,"event_msg",new{type="item_completed",turn_id="t",item=new{type="Reasoning"},
                    started_at_ms=start+298000,completed_at_ms=start+300000}),
                Bill(312,"first",9000)]);
            time.Step(23);db.Scan(true);
            var m=db.ReadMonitor(source,null);
            check(m.Sessions.Single() is {Tps:30,AverageTps:30,Basis:"请求估算",Tokens:9100} &&
                m.Minutes.TakeLast(5).All(x=>x is {Tps:30,Cost:null,Rate:null}) && m.Minutes.Count(x=>x!=null)==5,
                "five minutes of billed reasoning use the full request, not the last two seconds or a late report");
            time.Step(48);
            var closed=db.ReadMonitor(source,null);
            check(closed.Minutes.Last() is {Tps:null,Rate:80} && closed.Minutes.Last()!.Cost!["USD"]==9.1m &&
                closed.Minutes.Count(x=>x?.Cost!=null)==1 && closed.Minutes.Count(x=>x?.Tps==30)==5,
                "closing the billing minute posts price and cache once without moving historical speed");
        }
        using(var db=new Ledger(home,time))
        {
            time.Step(1140);
            check(db.ReadMonitor(source,null).Sessions.Single().Tps==null,"a silent branch freezes before a delayed completion");
            File.AppendAllLines(path,[Line(1512,"response_item",new{type="function_call"}),Bill(1517,"second",36000)]);
            time.Step(17);db.Scan();
            var m=db.ReadMonitor(source,null);
            check(m.Sessions.Single() is {Tps:30,AverageTps:30,Tokens:45200} &&
                m.Minutes.TakeLast(19).All(x=>x is {Tps:30,Rate:null,Cost:null}) &&
                db.UsageSessions(source,true,0).Sessions.Single().Tps==30,
                "same-turn checkpoint survives restart and backfills cached minutes after a twenty minute tool call");
            File.AppendAllLines(path,[
                Line(1697,"response_item",new{type="function_call_output"}),
                Line(1707,"response_item",new{type="message",role="assistant"}),Bill(1727,"third",300),
                Line(1728,"event_msg",new{type="task_complete",turn_id="t"}),Bill(1729,"unbounded",8000)]);
            time.Step(283);db.Scan(true);
            var result=db.ReadMonitor(source,null);
            check(result.Sessions.Single() is {Tps:30,AverageTps:30,Tokens:53700} &&
                result.Minutes[^3]==null && result.Minutes[^2] is {Tps:30,Rate:80} &&
                db.Usage(source,true,null,true).Total is {Count:4,Output:53300,Tps:30} &&
                db.WalletOf("p").Balance==46.3m,
                "tool wait, reporting delay and unbounded tokens do not affect speed or duplicate charges");
            time.Step(610);db.Scan();db.Summarize();
            check(db.StatisticsFor(new(2026,12,15))!.Rows.Single() is
                {Requests:4,Output:53300,EstimatedOutput:45300,EstimatedMilliseconds:1510000} &&
                db.ModelsReport(new(IncludeToday:true),true,null).Rows.Single().Speed is {Tps:30,Missing:1},
                "daily report exports weighted timing separately from billed output");
        }
        time.Set("2026-12-15T12:59:59+08:00");
        var bundled=Scenario.Folder(root,"bundled-input");
        var log=Combine(bundled,"bundled.jsonl");
        var book=Combine(root,"bundled-book");
        File.WriteAllLines(log,[
            Line(0,"session_meta",new{id="bundled",source="vscode",originator="codex_desktop"}),
            Line(599,"event_msg",new{type="task_started",turn_id="t",started_at=start/1000}),
            Line(599,"turn_context",new{turn_id="t",model="m"}),
            Line(599,"event_msg",new{type="user_message",turn_id="t"}),
            Bill(600,"bundled",18000),Bill(601,"tail",1000)]);
        using(var db=new Ledger(book,time))
        {
            db.Configure(source,bundled,true,false,true);
            time.Step(662);
            var parsed=Reader.Read(source,Reader.Freeze(log),new(),default);
            check(parsed.Items.First().Started==start+599000 && parsed.Items.First().EstimateMs==600000,
                "payload task time recovers the silent interval without moving the billing boundary");
            // Simulate an older fact and its exact aggregates, before the v2 once-only repair.
            db.Commit(db.Get(source),log,parsed with {Items=[parsed.Items[0] with {EstimateMs=null},parsed.Items[1]]},false,null);
            check(db.ReadMonitor(source,null).Sessions.Single().AverageTps==18000,"reproduce late task-start flush");
            db.Run("INSERT INTO config VALUES('codex-tool-timing-v1','true')");
        }
        using(var db=new Ledger(book,time))
        {
            db.Scan();
            var m=db.ReadMonitor(source,null);
            check(m.Sessions.Single() is {AverageTps:30,Tps:30,Tokens:19200} &&
                m.Minutes.Count(x=>x?.Tps==30)==10 && db.Usage(source,false,null,true).Total is {Count:2,Tps:30} &&
                (long)db.One("SELECT missing FROM speed_input")! ==1,
                "repair bundled timestamps without counting adjacent unanchored bills as one-second bursts");
        }
    }
}
