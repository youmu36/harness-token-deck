#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    sealed class FixtureTime : TimeProvider
    {
        public DateTimeOffset Value = DateTimeOffset.UtcNow.AddHours(-2);
        public override DateTimeOffset GetUtcNow() => Value;
    }
    void SeedReportPages()
    {
        const string source="Claude Code";
        var folder=Path.Combine(home+"-source","reports");
        Directory.CreateDirectory(folder);
        var lines=Enumerable.Range(0,37).Select(i=>JsonSerializer.Serialize(new {
            type="assistant",sessionId="past-"+i,timestamp=DateTimeOffset.UtcNow.AddDays(i%2==0?-3:-5).ToString("O"),
            message=new {id="past-"+i,model="table-"+i.ToString("00")+(i==36?new string('x',180):""),
                usage=new {input_tokens=200,cache_read_input_tokens=0,cache_creation_input_tokens=0,output_tokens=10}}
        }));
        File.WriteAllLines(Path.Combine(folder,"pages.jsonl"),lines);
        var plan=ledger.Plan(source);
        if(ledger.Import(plan.Id)!=37)throw new Exception("historical report fixture");
        ledger.Summarize();
    }

    static void Seed(string root)
    {
        var time = new FixtureTime();
        var folder = Directory.CreateDirectory(root + "-source").FullName;
        using var db = new Ledger(root,time);
        db.Configure("Claude Code",folder,true,false,true);
        db.Create(new("demo","示例账户","USD"),50);
        db.Create(new("exact","精度校验","USD"),9007199254740993.0123456789m);
        db.Fund("test-pay","exact",.1m,.2m,68.001m,"CNY");
        db.Model("claude-test", "Anthropic", new("USD",1000000,new(2,.2m,1,10)));
        var v = db.Publish("demo","常用价格组",1,["claude-test"]); db.Switch("Claude Code",v.Id);
        db.Publish("demo","常用价格组",.8m,["claude-test"]);
        db.Publish("demo","高速通道",1.25m,["claude-test"]);
        db.Publish("demo","日常对话",0.15m,["claude-test"]);
        var temporary=db.Bind("demo","sub2api","https://example.invalid",null);
        db.Observe(temporary,new(db.Now,10));db.Observe(temporary,new(db.Now+1000,65));
        db.Unbind("demo");
        db.Create(new("connected","倍率演示","USD"));
        db.Bind("connected","New API","https://example.invalid","22");
        db.SetGroupKey(db.Publish("connected","标准计费",1,[]).GroupId,new("fixture","••••"));
        for(int i=0;i<24;i++)db.Fund("payment"+i,"connected",1,0,null,null);
        time.Value = DateTimeOffset.UtcNow;
        var lines = Enumerable.Range(1,59).Where(i => i%9!=0).Select(i => JsonSerializer.Serialize(new
        {
            type="assistant",sessionId="local",timestamp=time.Value.AddMinutes(-i).ToString("O"),
            message=new { id="response-"+i,model="claude-test",usage=new { input_tokens=i==4?68000:i==7?55000:5000+(i%8)*1000,cache_read_input_tokens=i==4?0:20000+i%13*5000,cache_creation_input_tokens=1000,output_tokens=2000 } }
        }));
        File.WriteAllLines(Path.Combine(folder,"usage.jsonl"),lines.Append(JsonSerializer.Serialize(new
        {
            type="assistant",sessionId="parallel",timestamp=time.Value.AddMinutes(-10).ToString("O"),
            message=new { id="parallel",model="claude-test",usage=new { input_tokens=790,cache_read_input_tokens=210,output_tokens=87 } }
        })));
        db.Scan();
        db.Configure("DeepSeek Harness",folder,true,false,true);
        db.Switch("DeepSeek Harness",db.Get("Claude Code").Version);
        var now=time.Value.ToUnixTimeMilliseconds();
        File.WriteAllLines(Path.Combine(folder,"timed.jsonl"),[
            """{"type":"session","id":"timed"}""",
            """{"type":"model/selection","data":{"model":"claude-test"}}""",
            JsonSerializer.Serialize(new{type="assistant/message",time=now,data=new{turn=1,step=1,
                stream=new[]{new{type="text-chunks",time0=now-3000,dt=new[]{2000},texts=new[]{"a","b"}}},
                usage=new{inputTokens=500,outputTokens=100,cacheReadTokens=800}}})]);
        db.Scan();db.Summarize();
        if(Option("--markers"))
        {
            var logs=Directory.CreateDirectory(Path.Combine(folder,"sessions")).FullName;
            time.Value=time.Value.AddMinutes(-5);
            db.Configure("Codex",logs,true,false,true);
            time.Value=time.Value.AddMinutes(5);
            var timestamp=time.Value.AddMinutes(-2).ToString("O");
            File.WriteAllLines(Path.Combine(logs,"rollout-marker.jsonl"),[
                JsonSerializer.Serialize(new {timestamp,type="session_meta",payload=new {source="vscode",originator="codex_desktop",id="marker"}}),
                JsonSerializer.Serialize(new {timestamp,type="turn_context",payload=new {model="marker",turn_id="turn"}}),
                JsonSerializer.Serialize(new {timestamp,type="event_msg",payload=new {type="context_compacted"}}),
                JsonSerializer.Serialize(new {timestamp,type="token_usage_record",payload=new {response_id="compressed",usage=new {input_tokens=100,output_tokens=10}}})
            ]);
            db.Scan();
        }
    }
    static void SeedCalibration(string root)
    {
        var time=new FixtureTime{Value=DateTimeOffset.UtcNow.AddMinutes(-100)};
        using var db=new Ledger(root,time);
        var from=db.Now;
        time.Value=time.Value.AddMinutes(1);
        File.WriteAllText(Path.Combine(root+"-source","calibration.jsonl"),JsonSerializer.Serialize(new {
            type="assistant",sessionId="closed",timestamp=time.Value.ToString("O"),
            message=new {id="calibration",model="claude-test",usage=new {input_tokens=20000,cache_read_input_tokens=80000,cache_creation_input_tokens=0,output_tokens=1000}}
        })+"\n");
        time.Value=time.Value.AddMinutes(10);
        db.Scan();
        // This closed interval predates the currently active branch in the same synthetic wallet.
        var interval=new Evidence("settled","demo","old",from,db.Now,Rules.Day(db.Now,480),49,1,null,"静默汇总");
        db.Dispose();
        using var seed=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(root,"deck.sqlite")};Pooling=False");
        seed.Open();
        using var insert=seed.CreateCommand();
        // Both log sources share this provider. Exclude the last request from the interval.
        insert.CommandText="SELECT max(at) FROM facts WHERE provider='demo'";
        var last=(long)insert.ExecuteScalar()!;
        var end=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var away=interval with {Id="away",From=last,At=end,Day=Rules.Day(end,480),Debit=.75m};
        insert.CommandText="INSERT INTO remote_reports VALUES($id,'demo',$report); INSERT INTO remote_days VALUES($id,'demo',$day)";
        foreach(var item in new[]{interval,away})
        {
            insert.Parameters.Clear();
            insert.Parameters.AddWithValue("$id",item.Id);
            insert.Parameters.AddWithValue("$day",item.Day);
            insert.Parameters.AddWithValue("$report",JsonSerializer.Serialize(item,Ledger.Json));
            insert.ExecuteNonQuery();
        }
    }
    static void SeedLegacyReview(string root)
    {
        // Add an unreviewed small receipt to the synthetic 103 fixture.
        using var db=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(root,"deck.sqlite")};Pooling=False");
        db.Open();
        using var cmd=db.CreateCommand();
        var at=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()-60000;
        string day=Rules.Day(at,480);
        cmd.CommandText="""
            DROP TABLE book_credit; DROP TABLE book_spend; DROP TABLE book_file; DROP TABLE book_entry; DROP TABLE wallet_peer;
            DROP INDEX session_page; DROP INDEX history_window; DROP TABLE sync_identity; DROP TABLE sync_link; DROP TABLE sync_dirty; DROP TABLE sync_outbox;
            DROP TABLE sync_sent_day; DROP TABLE sync_part; DROP TABLE sync_inbox; DROP TABLE sync_cache; DROP TABLE sync_heads; DROP TABLE sync_peer_day; DROP TABLE sync_peer_state;
            DROP TABLE sync_shared; DROP TABLE sync_retired; DROP TABLE sync_exclusion;
            DROP TABLE receipt_signal; DROP TABLE receipt_evidence; DROP TABLE receipt_run;
            DROP TABLE frozen_pending; DROP TABLE wallet_entry; DROP TABLE wallet_coverage; DROP TABLE wallet_supplement; DROP TABLE wallet_baseline;
            DROP TABLE wallet_command; DROP TABLE wallet_day; DROP TABLE wallet_state; DROP TABLE wallet_period;
            DROP TABLE branch_archive; DROP TABLE receipt_sources; DROP TABLE session_numbers; DROP TABLE manual_routes; DROP TABLE remote_days;
            DROP INDEX adjustment_day; DROP TABLE route_proof; DROP TABLE dirty; DROP TABLE staged;
            DROP TABLE published; DROP TABLE progress; DROP TABLE speed_input; DROP TABLE speed_dirty;
            DROP TABLE speed_daily; DROP TABLE speed_stage; DROP TABLE staged_sessions; DROP TABLE published_adjustment;
            DROP TABLE import_files; DROP TABLE reprice_members; DROP TABLE file_stamps; DROP TABLE calibrations; DROP INDEX provider_time; DROP TABLE price_history;
            INSERT INTO evidence SELECT id,provider,'demo',$day,data FROM remote_reports WHERE provider='demo';
            DROP TABLE remote_reports;
            DROP INDEX branch_pending;
            DROP INDEX last_activity;
            PRAGMA user_version=103;
            INSERT INTO evidence VALUES('drift','connected','old',$day,$data);
            INSERT INTO config VALUES('mark:drift',$mark);
            INSERT INTO movements VALUES('remote:drift','connected',$day,$move);
            """;
        cmd.Parameters.AddWithValue("$day",day);
        cmd.Parameters.AddWithValue("$data",JsonSerializer.Serialize(new Evidence("drift","connected","old",at-1000,at,day,10,.030726m,.030726m),Ledger.Json));
        cmd.Parameters.AddWithValue("$mark",JsonSerializer.Serialize(new Marker("充值",.030726m,Unit:"USD"),Ledger.Json));
        cmd.Parameters.AddWithValue("$move",JsonSerializer.Serialize(new Movement("remote:drift","connected",day,"远程充值",.030726m,.030726m,Unit:"USD",At:at),Ledger.Json));
        cmd.ExecuteNonQuery();
        if(Option("--long"))
        {
            var earlier=Rules.Day(at-3*86400000L,480);
            using var transaction=db.BeginTransaction();
            using var rows=db.CreateCommand();
            rows.Transaction=transaction;
            rows.CommandText="INSERT INTO movements VALUES($id,'connected',$day,$data)";
            rows.Parameters.AddWithValue("$day",earlier);
            var key=rows.Parameters.Add("$id",Microsoft.Data.Sqlite.SqliteType.Text);
            var json=rows.Parameters.Add("$data",Microsoft.Data.Sqlite.SqliteType.Text);
            for(int i=0;i<=2000;i++)
            {
                var item=new Movement("scroll-"+i,"connected",earlier,"测试",0,Note:"模拟流水-"+i.ToString("0000"));
                key.Value=item.Id;json.Value=JsonSerializer.Serialize(item,Ledger.Json);
                rows.ExecuteNonQuery();
            }
            transaction.Commit();
        }
        db.Close();
        SeedCalibration(root);
        using var ready=new Ledger(root);
        ready.Run("""
            INSERT INTO wallet_entry SELECT 'report',r.id,s.activePeriod,r.day,0
            FROM remote_days r JOIN wallet_state s ON s.provider=r.provider WHERE r.id IN ('settled','away')
            """);
        ready.Bind("connected","New API","https://example.invalid","22");
        if(Option("--markers"))SeedRemoteMarker(ready);
    }

    static void SeedRemoteMarker(Ledger db)
    {
        const string provider="remote-marker";
        db.Create(new(provider,"远程样例","USD"),30);
        var at=db.Now-90000;
        var c=db.StageWallet(db.PrepareBinding(provider,"New API","https://example.invalid","22"),
            new(at,50,0,500000));
        var draft=db.PreviewUpgrade(new(provider,c.Revision,c.CandidateId,new("skip"),new("skip")));
        db.ConfirmWallet(new(draft.PreviewId,"marker"));
        var binding=db.Remote(provider)!;
        db.Observe(binding,new(at+30000,49.25m,.75m,500000));
        db.Observe(binding,new(at+60000,49.25m,.75m,500000));
        db.Unbind(provider);
    }
}
#endif
