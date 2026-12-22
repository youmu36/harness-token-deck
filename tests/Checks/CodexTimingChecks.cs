using Deck;
using Deck.Sources;
using System.Text.Json;
using static System.IO.Path;

static class CodexTimingChecks
{
    public static void Run(string root,Action<bool,string> check)
    {
        var time=new ManualClock();
        time.Set("2026-12-15T13:00:00+08:00");
        var input=Directory.CreateDirectory(Combine(root,"timing-input")).FullName;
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
}
