#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;
internal partial class Shell
{
    static void RunLoginFixture(Window dialog,System.Windows.Controls.Button read,System.Windows.Controls.Button abort,System.Windows.Controls.Button reload)
    {
        dialog.WindowStartupLocation=WindowStartupLocation.Manual;
        dialog.Left=-15000;dialog.ShowActivated=false;dialog.ShowInTaskbar=false;
        dialog.Loaded+=async (_,_)=>{
            await Task.Delay(130);
            if(read.IsEnabled)earlyEnabled=true;
            read.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            for(int n=0;n<140 && dialog.IsVisible && !read.IsEnabled;n++)await Task.Delay(50);
            if(!dialog.IsVisible)return;
            read.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            read.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            if(cancelCheck)abort.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            if(reloadCheck)reload.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            for(int n=0;n<200 && dialog.IsVisible;n++)
            {
                await Task.Delay(50);
                if(dialog.IsVisible && read.IsEnabled){retryEnabled=true;dialog.Close();}
            }
            if(dialog.IsVisible)dialog.Close();
        };
    }
    static bool denyGroup,retryEnabled,switchUser,switchAsked,offline,rateLimited,cancelCheck,reloadCheck;
    static int availableLoads;
    static void SubmitFixture(CredentialWindow dialog)
    {
        dialog.WindowStartupLocation=WindowStartupLocation.Manual;
        dialog.Left=-15000;dialog.ShowActivated=false;dialog.ShowInTaskbar=false;
        dialog.Loaded+=(_,_)=>{
            dialog.Email.Text="test@example.invalid";dialog.Secret.Password="sample";
            dialog.Submit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        };
    }
    static int peakViews;
    static double maxWait;
    async Task CheckControllers(Binding profile)
    {
        var profiles=Enumerable.Range(0,4).Select(i=>{
            string provider="web"+i;
            ledger.Create(new(provider,"模拟并发 "+i,"USD"),0);
            var binding=profile with {Provider=provider,Id=Guid.NewGuid().ToString("N")};
            ledger.SetWebAccount(provider,null,binding);
            return binding;
        }).ToArray();
        using var stop=new CancellationTokenSource();
        var jobs=profiles.Select(p=>WebPricesFor(p,ending.Token,22)).ToArray();
        var dropped=WebPricesFor(profiles[0],stop.Token,22);
        stop.Cancel();
        try{await dropped;throw new Exception("caller not cancelled");}catch(OperationCanceledException){}
        await Task.WhenAll(jobs);
        await Task.Delay(150);
        if(webReads.Count!=0 || peakViews!=2 || webSlots.CurrentCount!=2)throw new Exception("web controller capacity or cleanup");
        File.AppendAllText(Path.Combine(home,"resources.txt"),$"profiles={profiles.Length}, controller peak={peakViews}, max queue={maxWait:F1} ms, remaining={webReads.Count}\n");
        foreach(var binding in profiles){
            ledger.SetWebAccount(binding.Provider,binding,null);
            await ForgetProfile(binding.Id);
            ledger.ChangeState(binding.Provider,null,"deleted");
        }
    }
    static bool earlyEnabled;
    static int owners;
    static int loginLoads,lookupLoads,lists,details,noise,unexpected,rateLoads;
    static void MockKeysPage(CoreWebView2 web,string site)
    {
        Rules.Require(site=="https://keys.invalid");
        web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
        web.WebResourceRequested+=(_,e)=>{
            var uri=new Uri(e.Request.Uri);
            var path=uri.AbsolutePath;
            var query=System.Web.HttpUtility.ParseQueryString(uri.Query);
            if(path=="/login")loginLoads++;
            if(path=="/api/v1/auth/me")owners++;
            if(path=="/key-usage")lookupLoads++;
            if(path=="/api/v1/keys" && query["status"]=="active")noise++;
            else if(path=="/api/v1/keys")lists++;
            if(path=="/api/v1/keys/22")details++;
            if(path=="/api/v1/groups/rates")rateLoads++;
            if(path=="/api/v1/groups/available")availableLoads++;
            if(path=="/keys" || e.Request.Method!="GET")unexpected++;
            var body=path switch
            {
                "/login" or "/key-usage"=>"""
                    <html><body><script type="module" src="/index.js"></script></body></html>
                    """,
                "/index.js"=>"""
                    if(location.pathname==='/login')await new Promise(resolve=>setTimeout(resolve,650));
                    if(location.pathname==='/login')history.replaceState({},'',new URLSearchParams(location.search).get('redirect'));
                    export const f={defaults:{baseURL:'/api/v1'},async get(path){
                      if(path.startsWith('/keys?page=1&'))await fetch('/api/v1/keys?page=1&status=active');
                      let r=await fetch('/api/v1'+path);
                      if(r.status===401)r=await fetch('/api/v1'+path);
                      if(!r.ok)throw {status:r.status};
                      return r.json();
                    }};
                    """,
                "/api/v1/auth/me" when switchUser=>"""{"code":0,"data":{"id":82,"status":"active"}}""",
                "/api/v1/auth/me"=>"""{"code":0,"data":{"id":81,"status":"active"}}""",
                "/api/v1/keys" when query["status"]=="active"=>"""
                    {"code":0,"data":{"total":1,"page":1,"items":[{"user_id":81,"id":22,"name":"sidebar","status":"active","group_id":7}]}}
                    """,
                "/api/v1/keys" when query["page"]=="1"=>"""
                    {"code":0,"data":{"total":2,"page":1,"items":[{"user_id":81,"id":21,"name":"unused","status":"inactive"}]}}
                    """,
                "/api/v1/keys"=>"""
                    {"code":0,"data":{"total":2,"page":2,"items":[{"user_id":81,"id":22,"name":"网页别名","key":"sk-abcd0000001234","status":"active","group_id":7,"group":{"id":7}}]}}
                    """,
                "/api/v1/keys/22"=>"""{"code":0,"data":{"user_id":81,"id":22,"name":"网页别名","key":"sk-abcd0000001234","status":"active","group_id":7}}""",
                "/api/v1/keys/23"=>"""{"code":0,"data":{"user_id":81,"id":23,"name":"另一把","status":"active","group_id":7}}""",
                "/api/v1/groups/available"=>"""{"code":0,"data":[{"id":7,"name":"演示组","rate_multiplier":1.5}]}""",
                "/api/v1/groups/rates"=>"""{"code":0,"data":{"7":0.35}}""",
                _=>""
            };
            var mime=path switch{"/login" or "/key-usage"=>"text/html","/index.js"=>"text/javascript",_=>"application/json"};
            var status=body==""?404:path=="/api/v1/groups/rates" && denyGroup?403:path=="/api/v1/groups/rates" && rateLoads==1?401:200;
            if(path=="/api/v1/groups/rates" && rateLimited){status=429;rateLimited=false;}
            e.Response=web.Environment.CreateWebResourceResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body)),
                status,"OK","Content-Type: "+mime+"; charset=utf-8\r\nCache-Control: no-store");
        };
    }
    sealed class FixtureTime : TimeProvider
    {
        public DateTimeOffset Value = DateTimeOffset.UtcNow.AddHours(-2);
        public override DateTimeOffset GetUtcNow() => Value;
    }
    sealed class FixtureHandler : System.Net.Http.HttpMessageHandler
    {
        static async Task<System.Net.Http.HttpResponseMessage> SlowSettings(CancellationToken token)
        {
            await Task.Delay(TimeSpan.FromSeconds(20),token);
            return new System.Net.Http.HttpResponseMessage();
        }
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request,CancellationToken token)
        {
            if(request.RequestUri!.Host=="keys.invalid" && request.RequestUri.AbsolutePath=="/api/v1/settings/public")
            {
                if(offline)throw new System.Net.Http.HttpRequestException("offline");
                return SlowSettings(token);
            }
            if(request.RequestUri.Host=="catalog.invalid" && (request.Headers.Authorization!=null || request.Headers.Contains("New-Api-User")))
                throw new Exception("unexpected account headers");
            if(request.RequestUri.Host=="html.invalid")
                return Task.FromResult(new System.Net.Http.HttpResponseMessage {Content=new System.Net.Http.StringContent("<html>Home</html>")});
            if(request.RequestUri.Host=="private.invalid")
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
            var names=Enumerable.Range(1,36).Select(i=>"测试分组 "+i).ToArray();
            object data=request.RequestUri!.AbsolutePath switch
            {
                "/api/status"=>new {quota_per_unit=500000},
                "/api/pricing"=>new object[]{
                    new {model_name="gpt-sample",quota_type=0,model_ratio=1,completion_ratio=5,cache_ratio=.1m},
                    new {model_name="claude-test",quota_type=0,model_ratio=1.5m,completion_ratio=5,cache_ratio=.1m,create_cache_ratio=1.25m},
                    new {model_name="example-image",quota_type=1,model_price=.01m}
                },
                "/api/user/self"=>new {id=22,quota=5000000,used_quota=0},
                "/api/user/self/groups"=>names.ToDictionary(n=>n,n=>new {ratio=.8m}),
                "/api/token/"=>names.Select((name,i)=>new {id=i+1,name="示例别名 "+(i+1),group=name}).ToArray(),
                "/api/token/36"=>new {id=36,name="示例别名 36",group=names.Last()},
                _=>throw new Exception("unexpected request")
            };
            return Task.FromResult(new System.Net.Http.HttpResponseMessage {Content=new System.Net.Http.StringContent(JsonSerializer.Serialize(new {success=true,data}))});
        }
    }
    static RemoteClient FixtureClient()=>new(new System.Net.Http.HttpClient(new FixtureHandler()),_=>"sample");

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
            message=new { id="response-"+i,model="claude-test",usage=new { input_tokens=i==4?65000:i==7?55000:5000+(i%8)*1000,cache_read_input_tokens=i==4?3000:20000+i%13*5000,cache_creation_input_tokens=1000,output_tokens=2000 } }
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
        insert.CommandText="INSERT INTO remote_reports VALUES('settled','demo',$report); INSERT INTO remote_days VALUES('settled','demo',$day)";
        insert.Parameters.AddWithValue("$day",interval.Day);
        insert.Parameters.AddWithValue("$report",JsonSerializer.Serialize(interval,Ledger.Json));
        insert.ExecuteNonQuery();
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
    }
    async void Smoke(bool extended)
    {
        WindowStartupLocation = WindowStartupLocation.Manual; Left = -15000; Top = 0; ShowInTaskbar = false;
        OpenWindow();
        try
        {
            for (int i = 0; i < 200; i++)
            {
                await Task.Delay(100);
                if (view?.CoreWebView2 is not { } web || await web.ExecuteScriptAsync("!!document.querySelector('.monitor')") != "true") continue;
                RecordResources("fixture-ready",web);
                Menu();
                var actions=tray.ContextMenuStrip!.Items.OfType<System.Windows.Forms.ToolStripMenuItem>()
                    .Where(x=>x.Enabled).Select(x=>x.Text);
                if(!actions.SequenceEqual(["打开窗口","立即更新本地","退出"]) || Icon==null || tray.Icon==null)
                    throw new Exception("tray actions or application icon");
                async Task Check(string script)
                {
                    var ret = await web.ExecuteScriptAsync(script);
                    if (ret != "true") throw new Exception(script + " = " + ret + await web.ExecuteScriptAsync("document.body.innerText"));
                }
                async Task Capture(string name)
                {
                    using var png = File.Create(Path.Combine(home,name+".png"));
                    await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,png);
                }
                async Task Confirm(string text="")
                {
                    await Task.Delay(100);
                    await Check($"document.querySelector('dialog.confirm[open]')?.innerText.includes('{text}')");
                    await web.ExecuteScriptAsync("document.querySelector('dialog.confirm .primary').click()");
                    await Task.Delay(200);
                }
                async Task PriceSwitch(bool dark)
                {
                    await web.ExecuteScriptAsync("var group=document.querySelector('[aria-label=当前价格组]'), priorLabel=group.innerText;group.click()");
                    await Task.Delay(120);
                    await web.ExecuteScriptAsync("document.querySelectorAll('.group-menu .choice')[1].querySelector('button').click()");
                    await Task.Delay(150);
                    await Check("document.querySelector('.confirm').innerText.includes('切换价格组') && document.activeElement.innerText==='取消' && getComputedStyle(document.querySelector('.confirm')).backgroundColor==='"+(dark?"rgb(23, 20, 16)":"rgb(255, 255, 255)")+"'");
                    await Capture(dark?"confirm-dark":"confirm");
                    await web.ExecuteScriptAsync("document.activeElement.click()");
                    await Task.Delay(90);
                    await Check("!document.querySelector('.confirm') && group.innerText===priorLabel");
                }
                foreach (var dark in new[]{false,true})
                {
                    var dialog=new CredentialWindow(this,dark,"New API  ·  https://example.invalid","New API",false,false)
                        {WindowStartupLocation=WindowStartupLocation.Manual,Left=-14000,Top=0,ShowActivated=false};
                    dialog.Show();dialog.UpdateLayout();
                    if(dialog.Submit.IsEnabled || dialog.Secret.ActualWidth<220)throw new Exception("credential layout");
                    var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)dialog.ActualWidth,(int)dialog.ActualHeight,96,96,System.Windows.Media.PixelFormats.Pbgra32);
                    bitmap.Render(dialog);
                    var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                    using var png=File.Create(Path.Combine(home,dark?"credential-dark.png":"credential.png"));
                    encoder.Save(png);
                    dialog.Close();
                }
                var loginForm=new CredentialWindow(this,false,"https://keys.invalid","登录",false,false);
                loginForm.Secret.Password="sample";loginForm.Email.Text="broken";
                if(loginForm.Submit.IsEnabled)throw new Exception("invalid email enabled");
                loginForm.Email.Text="test@example.invalid";
                if(!loginForm.Submit.IsEnabled)throw new Exception("valid email disabled");
                loginForm.Secret.Clear();loginForm.Close();
                var codeForm=new CredentialWindow(this,false,"https://keys.invalid","动态码",false,false);
                codeForm.Secret.Password="12345x";
                if(codeForm.Submit.IsEnabled)throw new Exception("invalid code");
                codeForm.Secret.Password="123456";
                if(!codeForm.Submit.IsEnabled)throw new Exception("valid code");
                codeForm.Secret.Clear();codeForm.Close();
                foreach (int size in new[]{1280,1200,1024})
                {
                    Width += size - int.Parse(await web.ExecuteScriptAsync("innerWidth")); await Task.Delay(220);
                    await Check($"Math.abs(innerWidth-{size})<=1 && document.querySelector('main').scrollWidth<=document.querySelector('main').clientWidth && new Set([...document.querySelectorAll('.metric')].map(el=>el.offsetTop)).size===1 && document.querySelectorAll('.metric').length===6 && document.querySelector('.chart').offsetHeight===164 && document.querySelectorAll('.bar i').length>45");
                    await Check("document.querySelector('.brand img').naturalWidth>0 && getComputedStyle(document.querySelector('tbody th')).fontSize==='15px' && getComputedStyle(document.querySelector('thead th')).fontSize==='14px'");
                    await Capture(size.ToString());
                }
                async Task Click(string label)
                {
                    await web.ExecuteScriptAsync($"[...document.querySelectorAll('button')].find(x=>x.textContent.trim()==='{label}').click()");
                    await Task.Delay(190);
                }
                await Check("document.querySelectorAll('.unit-line span').length===4 && !!document.querySelector('.balance-card') && document.querySelector('.trigger').textContent.includes('开始')");
                await Check("document.querySelector('[aria-label=当前价格组]').innerText.includes('0.8×')");
                await PriceSwitch(false);
                await Check("!!document.querySelector('.bar[aria-label*=缓存击穿] i') && !!document.querySelector('.bar[aria-label*=大量未命中] i') && !document.querySelector('.trigger').innerText.includes('会话命中率') && document.querySelector('.trigger').innerText.includes('估算成本')");
                await Check("document.querySelector('.trigger').innerText.includes('TPS')&&!/上分钟|分钟均速/.test(document.body.innerText)");
                await web.ExecuteScriptAsync("document.querySelector('.trigger').click()");
                await Task.Delay(130);
                await Check("document.querySelectorAll('[role=option]').length===2 && [...document.querySelectorAll('[role=option]')].every(x=>x.innerText.includes('估算成本')&&x.innerText.includes('平均 TPS')&&x.innerText.includes('会话命中率'))");
                await Check("""
                    [...document.querySelectorAll('.picker [role=option]')].every(x=>{
                      const [head,stats]=x.children, t=stats.querySelector('[title$=" Token"]');
                      const count=Number(t.title.replace(/,| Token/g,''));
                      return x.children.length===2&&head.offsetHeight<=22&&stats.offsetHeight<=19&&
                        x.scrollWidth<=x.clientWidth&&stats.scrollWidth<=stats.clientWidth&&
                        t.innerText===Math.floor(count/1000000)+'.'+String(Math.floor(count/10000)%100).padStart(2,'0')+'M Token'
                    })
                    """);
                await Check("!document.querySelector('.group-menu')");
                await Capture("sessions");
                foreach(int size in new[]{760,1200,1280,1024})
                {
                    Width+=size-int.Parse(await web.ExecuteScriptAsync("innerWidth"));
                    await Task.Delay(170);
                    await Check("""
                        [...document.querySelectorAll('.session-stats')].length===2 &&
                        [...document.querySelectorAll('.session-stats')].every(s=>s.clientHeight<=19&&s.scrollWidth<=s.clientWidth&&
                          s.getBoundingClientRect().left>document.querySelector('aside').getBoundingClientRect().right&&s.getBoundingClientRect().right<innerWidth)
                        """);
                }
                await Check("[...document.querySelectorAll('.bar')].every(b=>!(/新增|总计|输出|上下文/.test(b.ariaLabel))) && !!document.querySelector('.bar[aria-label*=估算成本]')");
                await web.ExecuteScriptAsync("document.querySelector('[aria-selected=false]').click()");
                await Task.Delay(220);
                await Check("document.querySelectorAll('.bar i').length===1");
                await web.ExecuteScriptAsync("document.querySelector('.trigger').click()");
                await Task.Delay(120);
                await web.ExecuteScriptAsync("document.querySelector('[aria-selected=false]').click()");
                await Task.Delay(240);
                await Click("重算");
                await Check("document.querySelectorAll('.minute-picker>button').length===2 && !document.querySelector('input[type=datetime-local]')");
                await web.ExecuteScriptAsync("document.querySelector('.minute-picker>button').click()");
                await Task.Delay(140);
                await Check("document.querySelectorAll('.wheels [role=listbox]').length===2 && document.querySelector('.wheels [role=listbox]').clientHeight===160");
                await web.ExecuteScriptAsync("document.querySelectorAll('.wheels [role=option]')[2].click()");
                await Task.Delay(130);
                await Check("document.querySelectorAll('.wheels .spacer').length===2");
                await web.ExecuteScriptAsync("const minutes=document.querySelector('.wheels [role=listbox]:last-child');minutes.scrollTop=32*120");
                await Task.Delay(120);
                await Check("document.querySelector('.wheels').getBoundingClientRect().left>=document.querySelector('main').getBoundingClientRect().left");
                await Capture("range");
                await web.ExecuteScriptAsync("minutes.querySelectorAll('button')[119].click()");
                await Task.Delay(120);
                await Check("document.querySelector('.minute-picker>button').textContent.includes(':59')");
                await web.ExecuteScriptAsync("document.querySelector('.minute-picker>button').click()");
                await Task.Delay(100);
                await web.ExecuteScriptAsync("document.querySelector('.wheels [role=listbox]:last-child').dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowDown',bubbles:true}))");
                await Task.Delay(120);
                await Check("document.querySelector('.minute-picker>button').textContent.includes(':00')");
                await web.ExecuteScriptAsync("""
                    const wheels=document.querySelector('.wheels'), list=wheels.querySelector('[role=listbox]');
                    list.focus({preventScroll:true});list.scrollTop=172;
                    const savedRange=document.querySelector('.minute-picker>button').textContent;
                    const savedTotal=document.querySelector('.metric:nth-child(5) strong').title;
                    """);
                await Task.Delay(100);
                await web.ExecuteScriptAsync("const savedScroll=list.scrollTop");
                int monitors=0,fullReads=0,usageReads=0,balanceReads=0,analysisReads=0,sessionReads=0;
                void CountRequests(object? sender,CoreWebView2WebMessageReceivedEventArgs e)
                {
                    using var message=JsonDocument.Parse(e.WebMessageAsJson);
                    switch(message.RootElement.GetProperty("method").GetString())
                    {
                        case "monitor":monitors++;break;
                        case "sessionCosts":sessionReads++;break;
                        case "stats" or "details" or "modelsReport" or "actualCharges":analysisReads++;break;
                        case "navigation" or "catalog" or "wallets" or "modelChanges":fullReads++;break;
                        case "usage":usageReads++;break;
                        case "balanceCards":balanceReads++;break;
                    }
                }
                web.WebMessageReceived+=CountRequests;
                var minute=ledger.Now/60000;
                var beforeRound=clock.State.Round;
                await Click("立即更新");
                await Task.Delay(300);
                if(clock.State.Round==beforeRound || minute==ledger.Now/60000 && (monitors!=0 || usageReads!=0))
                    throw new Exception("empty scan must not reload usage or monitor within minute");
                const string pickerStable="wheels===document.querySelector('.wheels') && list.scrollTop===savedScroll && list===document.activeElement && document.querySelector('.minute-picker>button').textContent===savedRange";
                await Check(pickerStable);
                await balances.Refresh("connected");
                await Task.Delay(250);
                await Check(pickerStable);
                if(balanceReads==0)throw new Exception("missing live balance read");
                if(extended)
                {
                    File.AppendAllText(Path.Combine(home+"-source","usage.jsonl"),JsonSerializer.Serialize(new
                    {
                        type="assistant",sessionId="local",timestamp=DateTimeOffset.UtcNow.ToString("O"),
                        message=new {id="picker-update",model="claude-test",usage=new {input_tokens=12345,output_tokens=50}}
                    })+"\n");
                    var roundBefore=clock.State.Round;
                    await Task.Delay(TimeSpan.FromSeconds(62));
                    if(clock.State.Round!=roundBefore+2 || usageReads==0 || monitors==0)throw new Exception("scheduled picker update");
                    await Check(pickerStable+" && document.querySelector('.metric:nth-child(5) strong').title!==savedTotal");
                    await Capture("picker-after-tick");
                }
                web.WebMessageReceived-=CountRequests;
                if(fullReads!=0)throw new Exception("scan or balance fetched entire page");
                File.AppendAllText(Path.Combine(home,"resources.txt"),$"picker: usage {usageReads}, monitor {monitors}, balance {balanceReads}, full {fullReads}, scroll {await web.ExecuteScriptAsync("list.scrollTop")}\n");
                await web.ExecuteScriptAsync("list.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true}))");
                await Click("重算");
                await Click("重算");
                await web.ExecuteScriptAsync("const priceTarget=document.querySelector('[aria-label=目标报价]');priceTarget.selectedIndex=2;priceTarget.dispatchEvent(new Event('change'))");
                await Click("预览变更");
                await Check("document.body.innerText.includes('放弃预览')");
                if(ledger.PendingPreview()==null)throw new Exception("missing disk draft");
                await Click("重算");
                if(ledger.PendingPreview()!=null)throw new Exception("closed panel retained draft");
                foreach (var item in new[]{("价格与模型","模型池"),("供应商与钱包","示例账户"),("钱包","钱包总览"),("数据统计与分析","过去 7 天"),("数据分析","性价比"),("设置","复核并启用"),("用量账本",extended?"估算小计":"估算成本"),("深色模式","浅色模式")})
                {
                    await web.ExecuteScriptAsync($"[...document.querySelectorAll('button')].find(b=>b.textContent.trim()==='{item.Item1}').click()");
                    await Task.Delay(220);
                    if(item.Item1=="设置")
                    {
                        await Check("[...document.querySelectorAll('main button')].some(b=>b.innerText==='卸载 Harness Token Deck'&&b.disabled)");
                        await Capture("settings");
                        var version=typeof(Shell).Assembly.GetName().Version!.ToString(3);
                        await Check($"document.querySelector('main').innerText.includes('Harness Token Deck · v{version}')");
                        await Click("使用指南");
                        await Check("document.querySelector('dialog.guide[open] article')?.innerText.includes('记下第一笔用量') && document.querySelectorAll('.topics button').length===10 && document.querySelectorAll('.topics [aria-pressed=true]').length===1");
                        await Capture("guide");
                        await web.ExecuteScriptAsync("const guideSearch=document.querySelector('[aria-label=搜索指南]');const lookupGuide=text=>{guideSearch.value=text;guideSearch.dispatchEvent(new Event('input'))};lookupGuide('SuB2Api')");
                        await Task.Delay(100);
                        await Check("document.querySelector('.guide article').innerText.includes('登录后连接')");
                        await web.ExecuteScriptAsync("lookupGuide('no-such-topic')");
                        await Task.Delay(100);
                        await Check("document.querySelector('.guide [role=status]').innerText.includes('没有找到')");
                        await Click("显示全部章节");
                        var normalWidth=Width;var normalHeight=Height;
                        Width=760;Height=600;
                        await Click("钱包与流水");
                        await Check("document.querySelector('.guide article').innerText.includes('本地资金流水') && [...document.querySelectorAll('.guide,.book,.topics,.guide article')].every(el=>el.scrollWidth<=el.clientWidth+1)");
                        await web.ExecuteScriptAsync("const guideText=document.querySelector('.guide article');guideText.scrollTop=guideText.scrollHeight");
                        await Task.Delay(120);
                        await Check("guideText.scrollTop>0 && guideText.querySelector('.note').getBoundingClientRect().bottom<=innerHeight");
                        await Capture("guide-narrow");
                        await Click("备份与恢复");
                        await Check("document.querySelector('.guide article').scrollTop===0 && document.querySelector('.guide article').innerText.includes('--data')");
                        await web.ExecuteScriptAsync("document.querySelector('.guide [aria-label=关闭]').click()");
                        Width=normalWidth;Height=normalHeight;
                        await Task.Delay(160);
                        await Check("!document.querySelector('dialog') && !!document.querySelector('[aria-haspopup=dialog]')");
                    }
                    if(item.Item1=="价格与模型")
                    {
                        await Check("document.querySelectorAll('.category').length>=6 && !document.body.innerText.includes('数据校准')");
                        await Check("getComputedStyle(document.querySelector('.examples small')).fontSize==='15px'");
                        await Capture("model-pool");
                        await Click("远程导入");
                        await Check("!!document.querySelector('[aria-label=中转站网址]') && !document.querySelector('.prices')");
                        await web.ExecuteScriptAsync("const url=document.querySelector('[aria-label=中转站网址]');url.value='https://html.invalid/pricing';url.dispatchEvent(new Event('input'))");
                        await Click("预览原价");
                        await Check("document.querySelector('dialog .alert').innerText.includes('兼容的模型价格数据')");
                        await web.ExecuteScriptAsync("url.value='https://private.invalid';url.dispatchEvent(new Event('input'))");
                        await Click("预览原价");
                        await Check("document.querySelector('dialog .alert').innerText.includes('要求登录')");
                        await web.ExecuteScriptAsync("url.value='https://catalog.invalid/pricing';url.dispatchEvent(new Event('input'))");
                        await Task.Delay(140);
                        await Check("document.querySelector('[aria-label=报价来源]').disabled && document.querySelector('dialog').innerText.includes('不发送账户凭据')");
                        await Click("预览原价");
                        await Check("document.querySelectorAll('.prices .company').length===3 && document.querySelectorAll('.prices tbody input:checked').length===0 && document.querySelector('.prices').innerText.includes('非按 Token')");
                        await Capture("price-preview");
                        await web.ExecuteScriptAsync("document.querySelector('[aria-label=\"选择 gpt-sample\"]').click()");
                        await Task.Delay(100);
                        await Click("导入所选原价");
                        await Check("!document.querySelector('dialog') && document.querySelector('.categories').innerText.includes('gpt-sample')");
                        await Click("远程导入");
                        await Click("预览原价");
                        await Check("!document.querySelector('.prices tbody input:checked') && document.querySelector('.prices').innerText.includes('更新') && document.querySelector('.prices').innerText.includes('相同')");
                        await Capture("price-update");
                        await web.ExecuteScriptAsync("document.querySelector('.prices tbody input').click()");
                        await Task.Delay(120);
                        await Click("导入所选原价");
                        await Confirm();
                        await Check("!document.querySelector('dialog') && !document.querySelector('.alert')");
                        var models=JsonSerializer.SerializeToElement(ledger.ModelChanges(), Ledger.Json).GetProperty("models").EnumerateArray();
                        if(models.Single(m=>m.GetProperty("name").GetString()=="claude-test").GetProperty("quote").GetProperty("prices").GetProperty("input").GetDecimal()!=3 ||
                            ledger.Version(ledger.Get("Claude Code").Version!).Quotes["claude-test"].Prices.Input!=2)
                            throw new Exception("pool import must not change group quotes");
                        await Click("添加模型");
                        await Check("[...document.querySelectorAll('.rates input')].map(x=>x.value).join(',')===',,,0'");
                        await Click("批量导入");
                        await web.ExecuteScriptAsync("""
                            const batch=document.querySelector('dialog textarea');
                            batch.value='unit-demo,USD,1000000,2,10,0.2,1';batch.dispatchEvent(new Event('input'));
                            """);
                        await Click("预览报价");
                        await Check("document.querySelector('dialog').innerText.includes('第 1 行')");
                        await Click("确认导入");
                        for(int wait=0;wait<40 && await web.ExecuteScriptAsync("!!document.querySelector('dialog')")=="true";wait++)await Task.Delay(50);
                        await Check("!document.querySelector('dialog') && document.querySelector('.categories').innerText.includes('unit-demo')");
                        await web.ExecuteScriptAsync("[...document.querySelectorAll('.category')].find(c=>c.innerText.includes('unit-demo')).querySelector('.link').click()");
                        await Task.Delay(170);
                        await Check("document.querySelector('dialog.grouped .members b').textContent==='unit-demo' && [...document.querySelectorAll('.rates input')].map(x=>x.value).join(',')==='2,10,0.2,1'");
                        await Capture("model-editor");
                        await web.ExecuteScriptAsync("document.querySelector('dialog details').open=true");
                        await Click("添加整笔阶梯");
                        await Click("272k");
                        await Click("添加峰谷价格");
                        await Click("周末");
                        await Check("document.querySelector('dialog input[type=number]').value==='272' && document.querySelectorAll('.weekdays [aria-pressed=true]').length===2 && document.querySelectorAll('.hours button').length===24");
                        await web.ExecuteScriptAsync("document.querySelector('.hours button:last-child').click();document.querySelector('.quote-pane').scrollTop=10000");
                        await Task.Delay(160);
                        await Capture("schedule");
                        await Click("保存到模型池");
                        await Check("!document.querySelector('.alert') && document.querySelectorAll('.hours [aria-pressed=true]').length===9");
                        await web.ExecuteScriptAsync("document.querySelector('dialog button[aria-label=关闭]').click()");
                        await Task.Delay(140);
                        await Check("!document.querySelector('dialog')");
                        await web.ExecuteScriptAsync("[...document.querySelectorAll('.category')].find(c=>c.innerText.includes('unit-demo')).querySelector('.link').click()");
                        await Task.Delay(170);
                        await Check("document.querySelector('dialog input[type=number]').value==='272' && document.querySelectorAll('.hours [aria-pressed=true]').length===9");
                        await Click("移除整笔阶梯");
                        await Click("移除峰谷价格");
                        await Click("保存到模型池");
                        await web.ExecuteScriptAsync("document.querySelector('dialog button[aria-label=关闭]').click()");
                        await Task.Delay(140);
                    }
                    if(item.Item1=="数据统计与分析")
                    {
                        SeedReportPages();
                        Post(new {committed=true});
                        await Task.Delay(260);
                        web.WebMessageReceived+=CountRequests;
                        await Click("刷新报表");
                        if(sessionReads!=0)throw new Exception("unexpected session query");
                        await Click("会话明细");
                        await web.ExecuteScriptAsync("document.querySelector('[aria-label=筛选]').click()");
                        await Task.Delay(120);
                        await web.ExecuteScriptAsync("document.querySelector('[aria-label=包含今天]').click()");
                        await Click("应用");
                        await Task.Delay(420);
                        await Check("!!document.querySelector('main details summary') && !document.querySelector('.alert')");
                        await web.ExecuteScriptAsync("document.querySelector('main details summary').click()");
                        await Task.Delay(110);
                        await Check("document.querySelector('main details[open]').innerText.includes('分支 1')");
                        await Capture("session-details");
                        await Click("用量概览");
                        await web.ExecuteScriptAsync("""
                            const historyDay=document.querySelector('[aria-label=展开账务日]');
                            historyDay.selectedIndex=3;historyDay.dispatchEvent(new Event('change'));
                            document.querySelector('[aria-label=模型表排序]').value='total';
                            document.querySelector('[aria-label=模型表排序]').dispatchEvent(new Event('change'));
                            """);
                        await Task.Delay(350);
                        await Check("document.querySelectorAll('main tbody').length===2 && !document.querySelector('.alert')");
                        web.WebMessageReceived-=CountRequests;
                        if(sessionReads<1)throw new Exception("no session query");
                        analysisReads=0;
                    }
                    if(item.Item1=="数据分析")
                    {
                        await web.ExecuteScriptAsync("document.querySelector('[aria-label=筛选]').click()");
                        await Task.Delay(120);
                        await Check("!document.querySelector('[aria-label=包含今天]').checked");
                        web.WebMessageReceived+=CountRequests;
                        for(int n=0;n<10;n++)
                        {
                            Post(new {committed=true,balances=true});
                            Post(new {publication=new Publication(n+100,[Rules.Day(ledger.Now,ledger.Settings.Offset)],false,true,ledger.Now)});
                            await Task.Delay(65);
                        }
                        await Task.Delay(250);
                        web.WebMessageReceived-=CountRequests;
                        if(analysisReads!=0)throw new Exception("today-only notifications refreshed history");
                        File.AppendAllText(Path.Combine(home,"resources.txt"),$"history reads for ten current-day notifications: {analysisReads}\n");
                        await web.ExecuteScriptAsync("document.querySelector('[aria-label=包含今天]').click()");
                        web.WebMessageReceived+=CountRequests;
                        await web.ExecuteScriptAsync("""
                            const origin=document.querySelector('[aria-label=来源]');
                            origin.selectedIndex=1;origin.dispatchEvent(new Event('change'));
                            origin.selectedIndex=0;origin.dispatchEvent(new Event('change'));
                            """);
                        await Task.Delay(120);
                        if(analysisReads!=0)throw new Exception("draft read before apply");
                        await Click("应用");await Task.Delay(260);
                        web.WebMessageReceived-=CountRequests;
                        if(analysisReads!=1)throw new Exception($"expected one overview on apply, got {analysisReads}");
                        await Check("!!document.querySelector('.donut') && !!document.querySelector('.trend path')");
                        await web.ExecuteScriptAsync("document.querySelector('[aria-label=筛选]').click()");
                        await Task.Delay(160);
                        await Check("document.querySelector('[aria-label=价格组]').options.length===7 && !/\\bv[0-9]/.test(document.querySelector('[aria-label=价格组]').textContent)");
                        await Click("取消");
                        await Check("document.querySelectorAll('.legends button').length>0 && !document.querySelector('details:not([open]) tbody tr')");
                        analysisReads=0;web.WebMessageReceived+=CountRequests;
                        await web.ExecuteScriptAsync("document.querySelector('.legends button').click()");
                        await Task.Delay(100);
                        await Check("!document.querySelector('.trend path')");
                        await Check("document.querySelector('.readout').innerText.includes('已隐藏所有曲线')");
                        await web.ExecuteScriptAsync("document.querySelector('.legends button').click()");
                        await Task.Delay(100);
                        web.WebMessageReceived-=CountRequests;
                        if(analysisReads!=0)throw new Exception("legend changed the query");
                        await Check("!!document.querySelector('.trend path')");
                        await web.ExecuteScriptAsync("document.querySelector('.trend').focus();document.querySelector('.trend').dispatchEvent(new KeyboardEvent('keydown',{key:'End',bubbles:true}))");
                        await Task.Delay(120);
                        await Check("document.querySelector('.trend').getAttribute('aria-valuenow')==='6'");
                        await Check("document.querySelector('.readout time') && getComputedStyle(document.querySelector('.readout b')).color===getComputedStyle(document.querySelector('.trend path')).stroke");
                        await Capture("analysis");
                        await Click("按价格组");
                        await web.ExecuteScriptAsync("""
                            const curve=document.querySelector('.trend'),bounds=curve.getBoundingClientRect();
                            curve.dispatchEvent(new MouseEvent('mousemove',{clientX:bounds.right-5,clientY:bounds.top+10}));
                            """);
                        await Task.Delay(120);
                        await Check("""
                            (()=>{
                              const readout=document.querySelector('.readout'), style=getComputedStyle(readout);
                              const values=[...readout.querySelectorAll('span')], paths=curve.querySelectorAll('path');
                              return values.length>0 && values.length===paths.length && parseFloat(style.fontSize)>=16 &&
                               style.borderTopStyle==='solid' && style.backgroundColor==='rgba(0, 0, 0, 0)' &&
                               values.every((el,i)=>getComputedStyle(el).color===getComputedStyle(paths[i]).stroke) &&
                               readout.scrollWidth<=readout.clientWidth+1;
                            })()
                            """);
                        await Capture("trend-values");
                        await Click("总体");
                        analysisReads=0;web.WebMessageReceived+=CountRequests;
                        await Click("缓存");await Click("成本");await Click("缓存");await Click("成本");
                        if(analysisReads!=1)throw new Exception("repeated overview reads "+analysisReads);
                        Post(new {publication=new Publication(long.MaxValue,[Rules.Day(ledger.Now,ledger.Settings.Offset)],false,false,ledger.Now)});
                        await Task.Delay(350);
                        if(analysisReads!=2)throw new Exception("provisional day did not invalidate visible result");
                        web.WebMessageReceived-=CountRequests;
                        await web.ExecuteScriptAsync("""
                            const reportFilter=document.querySelector('[aria-label=筛选]');
                            const reportMain=document.querySelector('main');
                            const reportTotal=document.querySelector('.graph b').innerText;
                            const reportTables=document.querySelectorAll('main details');
                            reportTables[1].open=true;
                            """);
                        await Task.Delay(250);
                        await Click("下一页");
                        await Check("reportTables[1].innerText.includes('第 2 页') && reportTables[1].innerText.includes('table-36')");
                        await web.ExecuteScriptAsync("""
                            const rankingButton=document.querySelector('.ranking button');
                            reportTables[1].querySelector('.table').scrollTop=80;
                            rankingButton.focus();reportMain.scrollTop=800;
                            """);
                        await Task.Delay(110);
                        await Check("document.querySelector('.scope').getBoundingClientRect().top>=0 && reportTables[1].querySelector('.table').scrollTop>0");
                        await web.ExecuteScriptAsync("const priorTop=reportMain.scrollTop,priorTableTop=reportTables[1].querySelector('.table').scrollTop;rankingButton.click()");
                        await Task.Delay(220);
                        await Check("reportTables[1].innerText.includes('返回概览') && reportTables[1].querySelectorAll('tbody tr').length===1");
                        await web.ExecuteScriptAsync("const localSearch=document.querySelector('[aria-label=模型表搜索]');localSearch.value='table-35';localSearch.dispatchEvent(new Event('input'))");
                        await Task.Delay(350);
                        await Check("reportTables[1].innerText.includes('无匹配记录') && reportTables[1].innerText.includes('table-35')");
                        await Click("返回概览");
                        await Check("""
                            reportTables[1].innerText.includes('第 2 页') && document.querySelector('.graph b').innerText===reportTotal &&
                            document.querySelector('[aria-label=模型表搜索]').value==='' && document.activeElement===rankingButton &&
                            Math.abs(reportMain.scrollTop-priorTop)<2 && Math.abs(reportTables[1].querySelector('.table').scrollTop-priorTableTop)<2
                            """);
                        await web.ExecuteScriptAsync("reportTables[1].open=false;reportFilter.click()");
                        await Task.Delay(150);
                        await web.ExecuteScriptAsync("""
                            const filterSource=document.querySelector('[aria-label=来源]');
                            filterSource.value='Codex';filterSource.dispatchEvent(new Event('change'));reportFilter.click();
                            """);
                        await Task.Delay(130);
                        await Check("reportFilter.innerText.includes('未应用') && document.querySelector('.graph b').innerText===reportTotal");
                        await web.ExecuteScriptAsync("reportFilter.click()");
                        await Task.Delay(130);
                        await web.ExecuteScriptAsync("document.querySelector('#filters').dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true}))");
                        await Task.Delay(100);
                        await Check("!reportFilter.innerText.includes('未应用') && document.activeElement===reportFilter");
                        foreach(var topic in new[]{"TPS","性价比"})
                        {
                            await Click(topic);
                            await Check("!!document.querySelector('button.compare-line') && !document.querySelector('.alert')");
                            await web.ExecuteScriptAsync("document.querySelector('button.compare-line').click()");
                            await Task.Delay(300);
                            await Check("!!document.querySelector('div.compare-line') && !document.querySelector('.alert')");
                            if(topic=="性价比"){
                                await Check("!document.querySelector('.comparison').innerText.includes('TPS') && document.querySelector('.comparison').innerText.includes('万 Token / USD')");
                                await Click("标准化比较");
                                await Task.Delay(200);
                                await Check("!!document.querySelector('.comparison strong')");
                                await web.ExecuteScriptAsync("document.querySelector('button.compare-line').click()");
                                await Task.Delay(350);
                                analysisReads=0;web.WebMessageReceived+=CountRequests;
                                await web.ExecuteScriptAsync("""
                                    const loadInput=document.querySelector('[aria-label=普通输入]');
                                    for(const n of [1,100,10000]){loadInput.value=n;loadInput.dispatchEvent(new Event('input'))}
                                    """);
                                await Task.Delay(400);
                                web.WebMessageReceived-=CountRequests;
                                if(analysisReads!=1)throw new Exception("load change did not coalesce in model detail");
                                await Check("!!document.querySelector('div.compare-line') && document.querySelector('.comparison').innerText.includes('返回概览')");
                                await web.ExecuteScriptAsync("reportFilter.click()");
                                await Task.Delay(140);
                                await Check("['时间窗','包含今天','来源'].every(n=>document.querySelector('[aria-label='+n+']').disabled)");
                                await Click("恢复默认");await Click("应用");
                                await Click("实际使用");
                                await Check("document.querySelector('.summary').innerText.includes('暂计')");
                            }
                            await Capture(topic=="TPS"?"speed":"value");
                        }
                        await Click("缓存");
                        await Check("!!document.querySelector('.trend path') && !document.querySelector('.alert')");
                        await Click("按价格组");
                        await web.ExecuteScriptAsync("document.querySelector('.trend').focus();document.querySelector('.trend').dispatchEvent(new KeyboardEvent('keydown',{key:'End',bubbles:true}))");
                        await Task.Delay(120);
                        await Check("""
                            (()=>{
                              const labels=[...document.querySelectorAll('.readout span')], paths=document.querySelectorAll('.trend path');
                              return labels.length>=2 && labels.length===paths.length &&
                                new Set(labels.map(el=>getComputedStyle(el).color)).size>=2 &&
                                labels.every((el,i)=>getComputedStyle(el).color===getComputedStyle(paths[i]).stroke);
                            })()
                            """);
                        await Capture("cache-values");
                        await Click("查看曲线数据表");
                        await Check("[...document.querySelectorAll('.graph .table td')].some(c=>c.innerText==='0%') && document.querySelector('.graph .table').innerText.includes('—')");
                        await Click("查看组内模型");
                        await Check("!!document.querySelector('details[open] tbody') && document.querySelector('details[open]').innerText.includes('返回概览')");
                        await Click("返回概览");
                        await Check("!document.querySelector('details[open]') && !document.querySelector('details tbody')");
                        File.AppendAllText(Path.Combine(home,"resources.txt"),"two table reads, page 2 drill and return, draft Esc, simulation debounce, missing and zero series OK\n");
                    }
                    if (item.Item1=="供应商与钱包")
                    {
                        await web.ExecuteScriptAsync("document.querySelector('.account').click()");
                        await Task.Delay(200);
                        await Check("!!document.querySelector('.group-list') && !document.querySelector('form')");
                        await Capture("groups");
                        await Click("管理供应商");
                        await Check("document.querySelectorAll('dialog form input').length===1 && !document.querySelector('dialog input[type=url]')");
                        await Click("保存资料");
                        await web.ExecuteScriptAsync("[...document.querySelectorAll('button')].find(b=>b.textContent.trim()==='创建分组').click()");
                        await Task.Delay(130);
                        await Check("!!document.querySelector('dialog form')");
                        await Click("从模型池导入");
                        await Check("document.querySelectorAll('.choices label').length>=2");
                        await Click("全选当前结果");
                        await web.ExecuteScriptAsync("document.querySelector('body>dialog .primary').click()");
                        await Task.Delay(180);
                        await Check("document.querySelectorAll('dialog tbody tr').length>=2");
                        await Click("改价");
                        await web.ExecuteScriptAsync("document.querySelector('body>dialog details').open=true");
                        await Click("添加整笔阶梯");
                        await Check("document.querySelectorAll('body>dialog input[required]').length>=5");
                        await web.ExecuteScriptAsync("document.querySelector('body>dialog button[aria-label=关闭]').click()");
                        await Task.Delay(150);
                        await web.ExecuteScriptAsync("""
                            const groupName=document.querySelector('dialog form input');
                            groupName.value='并行测试'; groupName.dispatchEvent(new Event('input'));
                            """);
                        await Capture("group-editor");
                        ledger.SetGroupKey(ledger.Version(ledger.Get("Claude Code").Version!).GroupId,new("synthetic","••••"));
                        await Click("保存价格组");
                        await Check("!document.querySelector('dialog') && document.querySelector('.group-list').innerText.includes('并行测试')");
                        await Click("同步倍率");
                        await Check("document.querySelector('dialog').innerText.includes('前往远程账户') && !document.body.innerText.includes('公开分组')");
                        await Capture("sync");
                        await Click("前往远程账户");
                        await Check("!!document.querySelector('[aria-label=站点类型]') && !document.querySelector('.group-list') && !document.querySelector('[aria-label=余额查询授权]')");
                        await web.ExecuteScriptAsync("const siteKind=document.querySelector('[aria-label=站点类型]');siteKind.value='sub2api';siteKind.dispatchEvent(new Event('change'))");
                        await Task.Delay(100);
                        await Check("document.querySelector('[aria-label=余额查询授权]')?.selectedIndex===0");
                        await Capture("reuse");
                        await web.ExecuteScriptAsync("siteKind.value='sub2api 账户';siteKind.dispatchEvent(new Event('change'))");
                        await Task.Delay(100);
                        await Check("document.body.innerText.includes('邮箱登录') && document.body.innerText.includes('网页登录同步倍率') && !document.querySelector('[aria-label=余额查询授权]')");
                        await web.ExecuteScriptAsync("""
                            const address=document.querySelector('main input[type=url]');
                            address.value='https://keys.invalid/keys';address.dispatchEvent(new Event('input'));
                            """);
                        await Task.Delay(100);
                        if(extended)
                        {
                            await Click("邮箱登录");
                            await Check("document.body.innerText.includes('取消邮箱登录')");
                            await Click("取消邮箱登录");
                            await Check("document.body.innerText.includes('已取消登录') && !document.querySelector('.web-rates button').disabled");
                            if(ledger.Remote("demo")!=null || emailRequest!=null)throw new Exception("cancelled email login");
                            offline=true;
                            await Click("邮箱登录");
                            for(int n=0;n<20 && loggingIn;n++)await Task.Delay(50);
                            await Task.Delay(150);
                            await Check("document.body.innerText.includes('站点连接失败，请检查网络后重试') && !document.querySelector('.web-rates button').disabled");
                            if(ledger.Remote("demo")!=null)throw new Exception("offline login wrote a binding");
                            offline=false;
                            var elapsed=System.Diagnostics.Stopwatch.StartNew();
                            await Click("邮箱登录");
                            await Check("document.body.innerText.includes('正在读取站点设置') && document.querySelector('.web-rates button').innerText==='网页登录同步倍率'");
                            for(int n=0;n<145 && loggingIn;n++)await Task.Delay(100);
                            await Task.Delay(150);
                            await Check("document.body.innerText.includes('读取站点设置超时，请检查网络后重试') && !document.querySelector('.web-rates button').disabled");
                            if(ledger.Remote("demo")!=null || elapsed.Elapsed.TotalSeconds<11)throw new Exception("settings timeout");
                            File.AppendAllText(Path.Combine(home,"resources.txt"),$"settings timeout feedback {elapsed.ElapsedMilliseconds} ms, no new binding\n");
                        }
                        web.WebMessageReceived+=CountRequests;fullReads=0;
                        await web.ExecuteScriptAsync("""
                            const clickedWeb=performance.now();
                            document.querySelector('.web-rates button').click();
                            requestAnimationFrame(()=>{const button=document.querySelector('.web-rates button');
                                if(button?.disabled&&button.innerText.includes('正在'))window.loginFeedback=performance.now()-clickedWeb});
                            """);
                        await Task.Delay(190);
                        await Check("typeof window.loginFeedback==='number'");
                        File.AppendAllText(Path.Combine(home,"resources.txt"),"login feedback at frame "+await web.ExecuteScriptAsync("loginFeedback.toFixed(1)")+" ms\n");
                        await Check("document.querySelector('.web-rates button').disabled && document.querySelector('.web-rates button').innerText.includes('正在') && [...document.querySelectorAll('form button')].some(b=>b.innerText==='邮箱登录')");
                        if((await StartLogin("demo","https://keys.invalid",true,0)).Status!="busy")throw new Exception("duplicate sign-in accepted");
                        for(int wait=0;wait<100 && ledger.WebAccount("demo")==null;wait++)await Task.Delay(100);
                        await Task.Delay(260);
                        await Check("document.body.innerText.includes('重新登录网页') && !document.querySelector('.alert')");
                        web.WebMessageReceived-=CountRequests;
                        if(fullReads!=0)throw new Exception("login reloaded unrelated wallets or catalog");
                        var profile=ledger.WebAccount("demo")!;
                        if(earlyEnabled || owners!=1 || loginLoads!=1 || lists!=0 || details!=0 || unexpected!=0 || rateLoads!=2)throw new Exception("login requested key list or failed to renew");
                        await Click("价格组");
                        await Click("同步倍率");
                        await Click("加载密钥别名");
                        for(int wait=0;wait<60 && await web.ExecuteScriptAsync("!!document.querySelector('.pick-list .choice')")!="true";wait++)await Task.Delay(100);
                        await Check("['网页别名','abcd…1234','0.35×'].every(s=>document.querySelector('.pick-list')?.innerText.includes(s)) && !document.body.innerText.includes('abcd0000001234')");
                        await web.ExecuteScriptAsync("document.querySelector('.pick-list .choice').click()");
                        await Task.Delay(150);
                        await Capture("web-rates");
                        await Click("仅保存设置");
                        for(int wait=0;wait<60 && !ledger.Links().Any(l=>l.Binding==profile.Id);wait++)await Task.Delay(100);
                        if(ledger.Links().Single(l=>l.Binding==profile.Id) is not {TokenId:22,VerifiedFactor:.35m,Enabled:false})
                            throw new Exception("web link");
                        var rate=await Task.Run(()=>ReadRatio(profile,new("demo","常用价格组",profile.Id,"演示组",true,TokenId:22,TokenMask:"abcd…1234"),ending.Token));
                        if(rate.Factor!=.35m || lists!=2 || noise!=1 || details!=2 || unexpected!=0 || lookupLoads!=3)
                            throw new Exception($"website sync: list {lists}, sidebar {noise}, detail {details}, lookup {lookupLoads}");
                        var shared=await Task.WhenAll(new long[]{22,22,23}.Select(id=>WebPricesFor(profile,ending.Token,id)));
                        if(!ReferenceEquals(shared[0],shared[1]) || shared[2].Tokens.Single().Id!=23 ||
                            lookupLoads!=4 || rateLoads!=6 || lists!=2 || details!=3 || unexpected!=0)
                            throw new Exception("web batch didn't share rates and isolate each key");
                        await Task.Delay(100);
                        if(webReads.Count!=0)throw new Exception("web batch retained after completion");
                        await Click("同步倍率");
                        await Click("立即同步已关联倍率");
                        for(int wait=0;wait<60 && ledger.Links().Single(l=>l.Binding==profile.Id).Status!="已同步";wait++)await Task.Delay(100);
                        await Task.Delay(200);
                        await Check("document.querySelector('.binding').innerText.includes('已同步') && !document.querySelector('.pick-list')");
                        if(lists!=2 || details!=4 || unexpected!=0 || lookupLoads!=5 ||
                            ledger.Version(ledger.Get("Claude Code").Version!).Factor!=.35m)
                            throw new Exception("manual sync must apply the override without a list read");
                        await web.ExecuteScriptAsync("document.querySelector('dialog [aria-label=关闭]').click()");
                        await Task.Delay(140);
                        denyGroup=true;retryEnabled=false;
                        var denied=await StartLogin("demo",profile.Address,true,0);
                        denyGroup=false;
                        if(denied.Status!="denied" || !denied.Message.Contains("权限") || !retryEnabled || ledger.WebAccount("demo")!=profile)
                            throw new Exception("group denial should preserve original binding and allow retry");
                        if(extended)
                        {
                            foreach(bool reload in new[]{false,true})
                            {
                                cancelCheck=!reload;reloadCheck=reload;retryEnabled=false;
                                var interrupted=await StartLogin("demo",profile.Address,true,0);
                                cancelCheck=reloadCheck=false;
                                if(interrupted.Status!="cancelled" || !retryEnabled || ledger.WebAccount("demo")!=profile)
                                    throw new Exception("aborting or reloading an in-flight login must restore retry and discard the result");
                            }
                            var priorRates=rateLoads;var priorAvailable=availableLoads;var priorOwners=owners;
                            rateLimited=!Option("--serial-groups");
                            var expected=rateLimited?2:1;
                            switchUser=true;retryEnabled=false;
                            var declined=await StartLogin("demo",profile.Address,true,0);
                            switchUser=false;
                            if(declined.Status!="cancelled" || !retryEnabled || !switchAsked || ledger.WebAccount("demo")!=profile)
                                throw new Exception("declining account switch must restore retry and preserve authorization");
                            if(rateLimited || rateLoads-priorRates!=expected || availableLoads-priorAvailable!=expected || owners!=priorOwners+1)
                                throw new Exception("expected one fallback on a 429, no duplicate account check");
                            File.AppendAllText(Path.Combine(home,"resources.txt"),"offline login, rate-limit fallback and declined replacement OK\n");
                            await CheckControllers(profile);
                        }
                        ledger.SetWebAccount("demo",profile,null);
                        await ForgetProfile(profile.Id);
                        ledger.SetGroupKey(ledger.Version(ledger.Get("Claude Code").Version!).GroupId,null);
                        await Click("← 返回总览");
                        await web.ExecuteScriptAsync("[...document.querySelectorAll('.account')].find(b=>b.textContent.includes('倍率演示')).click()");
                        await Task.Delay(190);
                        await Click("同步倍率");
                        await Click("加载密钥别名");
                        await Check("document.querySelectorAll('.pick-list .choice').length===36 && !document.querySelector('dialog select')");
                        await web.ExecuteScriptAsync("const pick=document.querySelector('.pick-list');pick.scrollTop=pick.scrollHeight;pick.lastElementChild.dispatchEvent(new MouseEvent('mouseover',{bubbles:true}));pick.lastElementChild.click()");
                        await Task.Delay(200);
                        await Check("document.querySelector('.choice:last-child input').checked && document.querySelector('.pick-list').scrollTop>0");
                        await Capture("aliases");
                        await Check("!document.querySelector('dialog').innerText.includes('账户分组')");
                        await Click("保存并同步");
                        await Task.Delay(260);
                        await Check("document.querySelector('.group-list').innerText.includes('已同步') && !document.querySelector('dialog')");
                        await Click("查看钱包");
                        await Check("document.querySelector('.ledger-scroll').scrollHeight>document.querySelector('.ledger-scroll').clientHeight");
                        await Click("复核小额充值");
                        await Check("document.querySelector('dialog').innerText.includes('0.030726') && document.querySelector('dialog button.primary').disabled");
                        await web.ExecuteScriptAsync("document.querySelector('dialog input').click()");
                        await Task.Delay(160);
                        await Capture("review");
                        await web.ExecuteScriptAsync("document.querySelector('dialog button.primary').click()");
                        await Task.Delay(350);
                        await Confirm();
                        await Check("!document.querySelector('dialog') && !document.querySelector('.review') && document.querySelectorAll('.movement').length===24");
                        await Capture("scroll");
                        if(extended)
                        {
                            await web.ExecuteScriptAsync("document.querySelector('[aria-label=上一个有记录的日期]').click()");
                            await Task.Delay(220);
                            for(int batch=1;batch<=20;batch++)
                            {
                                if(batch>1)await Click("加载当天更多流水");
                                var expected=(2100-100*batch).ToString("0000");
                                await Check($"document.body.innerText.includes('当天第 {batch} 批') && document.querySelectorAll('.ledger-scroll .movement').length===24 && document.querySelector('.movement').innerText.includes('模拟流水-{expected}')");
                            }
                            await web.ExecuteScriptAsync("const flow=document.querySelector('.ledger-scroll');flow.scrollTop=flow.scrollHeight");
                            await Task.Delay(200);
                            await Check("flow.scrollTop>0 && flow.querySelectorAll('.movement').length===24 && flow.innerText.includes('模拟流水-0001')");
                            await Click("加载当天更多流水");
                            await Check("flow.querySelectorAll('.movement').length===1 && flow.innerText.includes('模拟流水-0000')");
                            await web.ExecuteScriptAsync("document.querySelector('[aria-label=下一个有记录的日期]').click()");
                            await Task.Delay(200);
                            await Check("flow.scrollTop===0 && !flow.innerText.includes('模拟流水') && !document.body.innerText.includes('上一批')");
                            File.AppendAllText(Path.Combine(home,"resources.txt"),"2001 movements, 20 full batches + tail, max 24 DOM rows, date reset\n");
                        }
                        await Click("配置供应商");
                        await Click("← 返回总览");
                    }
                    if (item.Item1=="钱包")
                    {
                        await Check("document.body.innerText.includes('9,007,199,254,740,993.3123') && document.body.innerText.includes('¥68.001')");
                        await web.ExecuteScriptAsync("[...document.querySelectorAll('.account')].find(x=>x.textContent.includes('精度校验')).click()");
                        await Task.Delay(200);
                        await Check("!document.querySelector('form') && document.body.innerText.includes('资金流水')");
                        await Check("document.querySelectorAll('.pending-money').length===2 && document.querySelector('.wallet-summary').innerText.includes('待处理')");
                        await Capture("wallet");
                        await web.ExecuteScriptAsync("document.querySelector('[aria-label=选择流水日期]').click()");
                        await Task.Delay(120);
                        await Check("document.querySelectorAll('.dates button:disabled').length>=27 && document.querySelectorAll('.dates button:not(:disabled)').length===1");
                        await Check("document.querySelector('.calendar .popup').getBoundingClientRect().bottom<=innerHeight && document.querySelector('.calendar .popup').getBoundingClientRect().top>=0");
                        await Capture("statement-calendar");
                        await web.ExecuteScriptAsync("document.querySelector('.dates button:not(:disabled)').click()");
                        await Task.Delay(100);
                        await Check("new Set([...document.querySelectorAll('.wallet-summary .metrics>div')].map(n=>n.offsetTop)).size===2 && !!document.querySelector('[aria-label=调整历史消费]')");
                        await web.ExecuteScriptAsync("document.querySelector('[aria-label=调整历史充值]').click()");
                        await Task.Delay(140);
                        await Check("document.querySelector('dialog select').value==='历史充值'");
                        await web.ExecuteScriptAsync("document.querySelector('dialog [aria-label=关闭]').click();document.querySelector('.flow-settings input').click()");
                        await Task.Delay(160);
                        await Check("!document.querySelector('.subnav').innerText.includes('本地资金流水')");
                        await web.ExecuteScriptAsync("document.querySelector('.flow-settings input').click()");
                        await Task.Delay(140);
                        await Click("本地资金流水");
                        await web.ExecuteScriptAsync("[...document.querySelectorAll('button')].find(x=>x.textContent==='更正与校准').click()");
                        await Task.Delay(100);
                        await Check("['0.1','0.2','68.001'].every((n,i)=>document.querySelectorAll('form input')[i].value===n)");
                        await web.ExecuteScriptAsync("document.querySelector('dialog button[aria-label=关闭]').click()");
                        await Task.Delay(100);
                        await web.ExecuteScriptAsync("[...document.querySelectorAll('button')].find(x=>x.textContent==='校准余额').click()");
                        await Task.Delay(120);
                        await web.ExecuteScriptAsync("""

                            const field=document.querySelector('[placeholder="目标余额"]');
                            field.value='9007199254740993.3123456790';field.dispatchEvent(new Event('input'));
                            [...document.querySelectorAll('button')].find(x=>x.textContent==='校准本地余额').click()
                            """);
                        await Task.Delay(400);
                        await Confirm("调整 0.0000000001");
                        if (ledger.Wallets().Accounts.Single(x=>x.Provider.Id=="exact").Wallet.Balance!=9007199254740993.3123456790m)
                            throw new Exception("decimal round-trip");
                        await web.ExecuteScriptAsync("[...document.querySelectorAll('button')].find(x=>x.textContent==='更正账目').click()");
                        await Task.Delay(160);
                        await Check("document.querySelector('dialog input[type=checkbox]').checked");
                        await web.ExecuteScriptAsync("""
                            const costField=document.querySelector('dialog input[inputmode=decimal]');
                            costField.value='10';costField.dispatchEvent(new Event('input'));
                            document.querySelector('dialog button.primary').click()
                            """);
                        await Task.Delay(420);await Confirm("确认更正");
                        await Check("document.body.innerText.includes('消费总额更正') && !document.querySelector('dialog')");
                        await web.ExecuteScriptAsync("document.querySelector('main button.link').click()");
                        await Task.Delay(180);
                        await web.ExecuteScriptAsync("[...document.querySelectorAll('.account')].find(b=>b.textContent.includes('示例账户')).click()");
                        await Task.Delay(220);
                        await web.ExecuteScriptAsync("[...document.querySelectorAll('button')].find(b=>b.textContent==='更正与校准').click()");
                        await Task.Delay(220);
                        await Check("document.querySelector('dialog select').value==='充值' && document.querySelector('dialog [aria-label=到账金额]').value==='55'");
                        await Capture("correct-deposit");
                        await web.ExecuteScriptAsync("""
                            const type=document.querySelector('dialog select');
                            type.value='赠送';type.dispatchEvent(new Event('change'));
                            const amt=document.querySelector('dialog [aria-label=到账金额]');amt.value='55.25';amt.dispatchEvent(new Event('input'));
                            document.querySelector('dialog button.primary').click()
                            """);
                        await Task.Delay(300);
                        await Confirm("55.25");
                        await Check("document.body.innerText.includes('远程赠送') && document.body.innerText.includes('$55.25') && !document.querySelector('dialog')");
                        await web.ExecuteScriptAsync("[...document.querySelectorAll('button')].find(b=>b.textContent==='日记账本').click()");
                        await Task.Delay(220);
                        await Check("!!document.querySelector('table') && document.body.innerText.includes('$55')");
                        await Check("document.querySelector('thead').innerText.includes('原始估算') && !!document.querySelector('[aria-label=账本月份]')");
                        await Click("远程账本");
                        await Check("document.querySelector('thead').innerText.includes('待核对') && !document.querySelector('thead').innerText.includes('原始估算') && localStorage.getItem('diaryView')==='remote'");
                        await Capture("diary-remote");
                        await Click("本地资金流水");
                        await Check("!document.querySelector('[aria-label=每页天数]')");
                        await Click("日记账本");
                        await Check("document.querySelector('thead').innerText.includes('待核对')");
                        await Click("本地账本");
                        await Capture("diary-local");
                        foreach(var pane in new[]{"日记账本","本地消费校准","远程观测流水","本地资金流水"})
                        {
                            await Click(pane);
                            await Check("getComputedStyle(document.querySelector('.ledger-scroll')).overflowY==='auto' && document.querySelector('.ledger-scroll').clientHeight<=innerHeight*0.6");
                            if(pane=="远程观测流水")await Capture("remote-wallet");
                            if(pane=="本地消费校准")
                            {
                                await Click("调整充值与赠送");
                                await Check("document.querySelector('dialog').innerText.includes('赠送')");
                                await web.ExecuteScriptAsync("document.querySelector('dialog [aria-label=关闭]').click()");
                                await Task.Delay(150);
                                await Click("处理差额");
                                await Check("document.querySelector('dialog input').value==='1'");
                                await web.ExecuteScriptAsync("document.querySelector('dialog input[type=checkbox]').click()");
                                await Task.Delay(150);
                                await Capture("calibration");
                                await Click("预览校准");await Confirm("应用校准");
                                await Task.Delay(200);
                                await Check("!document.querySelector('dialog') && document.body.innerText.includes('已校准')");
                                await Click("处理差额");
                                await Click("撤销校准");
                                await Task.Delay(200);
                                await Confirm("撤销校准");
                                await Check("!document.querySelector('dialog') && !document.body.innerText.includes('已校准')");
                            }
                        }
                        await web.ExecuteScriptAsync("document.querySelector('main button.link').click()");
                        await Task.Delay(160);
                    }
                    await Check($"document.body.textContent.includes('{item.Item2}')&&!document.querySelector('.alert')");
                }
                await Task.Delay(3600);
                await Capture("dark");
                await PriceSwitch(true);
                var standard=ledger.Links().Single(l=>l.Provider=="connected").GroupId!;
                var ordinary=ledger.Version(ledger.Get("Claude Code").Version!).GroupId;
                ledger.Bind("demo","New API","https://second.invalid","22");
                ledger.SetGroupKey(ordinary,new("ordinary","••••"));
                ledger.LinkToken(ledger.Target("demo",ordinary),1,null,new("first",.8m),false,false);
                ledger.IdentifyProvider=(_,tag)=>new(tag=="main"?ordinary:standard,0);
                Post(new {refresh=true});
                await Task.Delay(250);
                async Task CheckAutomatic(string source,string? reason)
                {
                    await web.ExecuteScriptAsync($"[...document.querySelectorAll('.sources button')].find(b=>b.title.startsWith('{source} ·')).click()");
                    await Task.Delay(180);
                    await Check($"document.querySelector('h1').innerText==='{source}' && document.querySelector('.group-bar .check input')?.disabled==={(reason!=null?"true":"false")} && (document.querySelector('#auto-reason')?.textContent??'')==='{reason}'");
                }
                await CheckAutomatic("Codex","请先启用来源");
                await CheckAutomatic("Zcode","请先启用来源");
                await CheckAutomatic("WorkBuddy","仅支持手动选组");
                await CheckAutomatic("DeepSeek Harness",null);
                var dsh=ledger.Get("DeepSeek Harness");
                ledger.Configure(dsh.Name,dsh.Root,true,true,false);
                Post(new {refresh=true});
                await Task.Delay(230);
                await CheckAutomatic(dsh.Name,"请先恢复采集");
                ledger.Configure(dsh.Name,dsh.Root,true,false,false);
                Post(new {refresh=true});
                await Task.Delay(230);
                await CheckAutomatic("Claude Code",null);
                await web.ExecuteScriptAsync("document.querySelector('main label.check input').click()");
                await Task.Delay(300);
                await Check("!document.querySelector('[aria-label=当前价格组]') && !!document.querySelector('[aria-label=识别详情]')");
                await web.ExecuteScriptAsync("document.querySelector('[aria-label=识别详情]').click()");
                await Task.Delay(180);
                await Check("document.querySelector('dialog').innerText.includes('完整密钥') && !document.querySelector('dialog input') && !document.body.textContent.includes('绑定标识')");
                await Capture("route");
                await web.ExecuteScriptAsync("document.querySelector('dialog [aria-label=关闭]').click()");
                await Task.Delay(160);
                await Check("!document.querySelector('.trigger').innerText.includes('最近请求')");
                var addedAt=DateTimeOffset.UtcNow.AddMilliseconds(-20);
                File.AppendAllLines(Path.Combine(home+"-source","usage.jsonl"),new[]{"main","second","main"}.Select((tag,i)=>
                    JsonSerializer.Serialize(new {type="assistant",sessionId=tag=="main"?"local":"parallel",provider=tag,
                        timestamp=addedAt.AddMilliseconds(i).ToString("O"),
                        message=new {id="verify-order-"+i,model="claude-test",usage=new {input_tokens=20,output_tokens=2}}})));
                await Task.Run(()=>ledger.Scan(true,default));
                Post(new {refresh=true});
                await Task.Delay(400);
                await Check("document.querySelector('[aria-label=识别详情]').innerText.includes('示例账户') && document.querySelector('.additional').innerText.includes('倍率演示') && document.querySelectorAll('.balance-card').length===1 && !document.body.innerText.includes('余额供应商')");
                await web.ExecuteScriptAsync("document.querySelector('.balance-card').click()");
                await Task.Delay(150);
                const string balanceOrder="[...document.querySelectorAll('.balance-menu [role=option] span')].map(x=>x.innerText).join('/')==='示例账户/倍率演示'";
                await Check(balanceOrder+" && document.querySelector('.balance-card').innerText.includes('示例账户')");
                await Capture("auto-parallel");
                await web.ExecuteScriptAsync("document.querySelectorAll('.balance-menu [role=option]')[1].click()");
                Post(new {balances=true});
                await Task.Delay(250);
                Post(new {refresh=true});
                await Task.Delay(250);
                await Check("document.querySelector('.balance-card').innerText.includes('倍率演示') && document.querySelector('[aria-label=识别详情]').innerText.includes('示例账户') && !document.querySelector('.balance-menu')");
                await web.ExecuteScriptAsync("document.querySelector('main label.check input').click()");
                await Task.Delay(300);
                await Check("!document.querySelector('[aria-label=识别详情]') && !!document.querySelector('[aria-label=当前价格组]') && document.querySelector('.balance-card').innerText.includes('示例账户') && !document.querySelector('.balance-card[aria-haspopup]')");
                await web.ExecuteScriptAsync("group=document.querySelector('[aria-label=当前价格组]');group.click()");
                await Task.Delay(150);
                await Check("document.querySelector('.group-menu').innerText.includes('切换') && document.querySelector('.group-menu').innerText.includes('勾选')");
                await web.ExecuteScriptAsync("[...document.querySelectorAll('.group-menu .choice')].find(x=>x.innerText.includes('倍率演示')).querySelector('[aria-pressed]').click()");
                await Task.Delay(320);
                await Check("document.querySelectorAll('.balance-card[aria-haspopup]').length===1 && group.textContent.includes('示例账户') && document.querySelector('.additional').innerText.includes('倍率演示')");
                await Capture("group-display");
                await web.ExecuteScriptAsync("var pickGroup=document.querySelector('.group-menu select');pickGroup.selectedIndex=2;pickGroup.dispatchEvent(new Event('change'))");
                await Confirm("确认指定");
                await Task.Delay(180);
                await web.ExecuteScriptAsync("if(!document.querySelector('.group-menu'))group.click()");
                await Task.Delay(130);
                await Check("document.querySelector('.group-menu select').selectedIndex===2");
                await web.ExecuteScriptAsync("document.querySelectorAll('.group-menu .choice')[1].querySelector('button').click()");
                await Confirm("确认切换");
                await Check("group.textContent.includes('倍率演示') && !document.querySelector('main label.check input').checked && document.querySelector('.balance-card').innerText.includes('示例账户')");
                await web.ExecuteScriptAsync("document.querySelector('.balance-card').click()");
                await Task.Delay(140);
                await Check(balanceOrder);
                await web.ExecuteScriptAsync("document.querySelectorAll('.balance-menu [role=option]')[1].click()");
                await Task.Delay(120);
                await Check("document.querySelector('.balance-card').innerText.includes('倍率演示')");
                await web.ExecuteScriptAsync("group.click()");
                await Task.Delay(140);
                await web.ExecuteScriptAsync("document.querySelectorAll('.group-menu .choice')[0].querySelector('[aria-pressed]').click()");
                await Confirm("确认切换");
                await Check("group.textContent.includes('示例账户') && document.querySelectorAll('.balance-card').length===1 && document.querySelector('.balance-card').innerText.includes('示例账户') && !document.querySelector('.balance-card[aria-haspopup]')");
                RecordResources("foreground",web);
                // Keep all three restore assertions away from a scheduled 30 s tick.
                // Two 62 s intervals and the restore checks shift the phase by about 6 s.
                var untilTick=clock.State.Deadline-ledger.Now;
                if(untilTick is >=0 and <10000) await Task.Delay((int)untilTick+300);
                var picked=await web.ExecuteScriptAsync("document.querySelector('.trigger b')?.innerText");
                var browser=web.BrowserProcessId;
                for(int toggle=0;toggle<6;toggle++){Hide();await Task.Delay(toggle%2==0?60:490);OpenWindow();await Task.Delay(50);}
                if(browser!=web.BrowserProcessId || picked!=await web.ExecuteScriptAsync("document.querySelector('.trigger b')?.innerText"))
                    throw new Exception("rapid restore changed browser or session");
                var round = clock.State.Round; Hide(); await Task.Delay(350); OpenWindow(); await Task.Delay(350);
                if (view.CoreWebView2 != web || clock.State.Round != round) throw new Exception("hot restore failed");
                await Check("document.querySelectorAll('.bar i').length>45");
                string status="OK: layouts, navigation, theme, decimal edits, restore";
                if(extended)
                {
                    await web.ExecuteScriptAsync("[...document.querySelectorAll('button')].find(x=>x.textContent==='价格与模型').click()");
                    await Task.Delay(300);
                    await web.ExecuteScriptAsync("const draft=document.querySelector('[aria-label=新分组]');draft.value='保留草稿';draft.dispatchEvent(new Event('input'))");
                    await Check("document.querySelector('[aria-label=新分组]')?.value==='保留草稿'");
                    ledger.Save(ledger.Settings with { Interval=1 });
                    var activeGroup=ledger.Publish("connected","后台同步",1,["claude-test"]);
                    ledger.Switch("Claude Code",activeGroup.Id);
                    foreach(bool minimize in new[]{true,false})
                    {
                        if(minimize) WindowState=WindowState.Minimized; else Hide();
                        var initial=clock.State.Round;
                        var prior=ledger.Get("Claude Code").Revision;
                        var observed=ledger.Remote("connected")?.Last?.At??0;
                        File.AppendAllText(Path.Combine(home+"-source","usage.jsonl"),JsonSerializer.Serialize(new
                        {
                            type="assistant",sessionId="background",timestamp=DateTimeOffset.UtcNow.ToString("O"),
                            message=new {id="extra-"+initial,model="claude-test",usage=new {input_tokens=2,output_tokens=1}}
                        })+"\n");
                        await Task.Delay(TimeSpan.FromSeconds(62));
                        if(!(ledger.Remote("connected")?.Last?.At>observed))throw new Exception("missing remote refresh");
                        Menu();
                        if(!tray.ContextMenuStrip.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().Any(x=>!x.Enabled&&x.Text=="倍率演示 · 远程 10.00 USD"))
                            throw new Exception("tray did not reflect background usage");
                        if(!web.IsSuspended || web.BrowserProcessId!=browser)throw new Exception($"missing suspension or changed process, minimized={minimize}, visibility={view.Visibility}, state={WindowState}, hidden={hidden}, suspended={web.IsSuspended}, pid={browser}->{web.BrowserProcessId}");
                        RecordResources(minimize?"minimized":"tray",web);
                        var current=clock.State.Round;
                        if(!hidden || current<initial+2 || ledger.Get("Claude Code").Revision<=prior) throw new Exception("background collection");
                        OpenWindow(); await Task.Delay(500);
                        if(web.IsSuspended || view.CoreWebView2!=web || hidden || clock.State.Round!=current)
                            throw new Exception($"restore failed: minimized={minimize}, hidden={hidden}, same view={view.CoreWebView2==web}, rounds {current}->{clock.State.Round}, next={clock.State.Deadline-ledger.Now}ms");
                        await Check("document.querySelector('[aria-label=新分组]')?.value==='保留草稿' && document.querySelector('main').offsetWidth>0");
                        status+=$" | {(minimize?"minimized":"tray")} 62s rounds {initial}->{current}, draft retained";
                    }
                }
                File.WriteAllText(Path.Combine(home,"smoke.txt"),status);
                Exit(0); return;
            }
            throw new TimeoutException();
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(home,"failure.txt"),ex.ToString()); Exit(2); }
    }
}
#endif
