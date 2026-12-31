using Deck;
using System.Text.Json;

static class ReceiptChecks
{
    sealed class Http(Func<HttpRequestMessage,object> respond):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var result=respond(request);
            return Task.FromResult(new HttpResponseMessage { Content=new StringContent(JsonSerializer.Serialize(result)) });
        }
    }
    public static async Task Run(string path,ManualClock time,Action<bool,string> check,Action<Action,string> reject)
    {
        time.Set("2026-12-18T14:00:00+08:00");
        using var db=new Ledger(path,time);
        db.Create(new("n","New","USD"));
        var candidate=db.StageWallet(db.PrepareBinding("n","New API","https://example.invalid","5"),new(db.Now,10,0,1000));
        var preview=db.PreviewUpgrade(new("n",candidate.Revision,candidate.CandidateId,new("skip"),new("skip")));
        db.ConfirmWallet(new(preview.PreviewId,"start"));
        var b=db.Remote("n")!;
        var from=db.Now;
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
        db.Observe(b,next);
        check(db.Snapshot("n") is {Balance:14.7m,Actual:.30m,Wallet.Credit:5,Receipts.State:"queued"} &&
            db.Receipts("n",0) is [{Paid:5,DefaultPaid:true}] && db.PendingFunds("n",0).Length==0,
            "remote balance and default payment commit before orders arrive");
        time.Step(31);
        db.FinishReceipt(db.ClaimReceipt()!,batch);
        check(db.Receipts("n",0).Length==2 && db.Snapshot("n").PaidByUnit["USD"]==5 &&
            db.WalletOf("n").Credit==0 && db.LocalAmounts("n").Credit==5,"two verified orders replace one default without affecting frozen local funds");
        var e=db.Observations("n").Single(x=>x.Observation.Net==2).Observation;
        db.Annotate(e.Id,new("混合",1.1m,3,"CNY"),1.25m,e.Revision);
        db.ReviewRecent("n");
        db.FinishReceipt(db.ClaimReceipt()!,batch);
        var updated=db.Snapshot("n");
        check(updated is {Balance:14.70m,Wallet.Credit:4.1m,Wallet.Gift:.15m} &&
            updated.PaidByUnit["CNY"]==3 && updated.PaidByUnit["USD"]==3 &&
            db.Diary("n",0,default,true).Single().Income==4.1m && db.LocalAmounts("n").Credit==4.1m,"manual mixed amount and payment survive order replay");
        reject(()=>db.Annotate(e.Id,new("充值"),3,e.Revision),"concurrent receipt correction rejected");
        await SubAccount(db,time,check,reject);
        await Recent(db,time,check,reject);
    }

    static async Task Recent(Ledger db,ManualClock time,Action<bool,string> check,Action<Action,string> reject)
    {
        foreach(var bad in new[]{"1,200"," 1.5","5e-3","0.00000000000000000000000000001","1.2.3","NaN"})
            reject(()=>RemoteClient.ReceiptAmount(JsonSerializer.SerializeToElement(new {amount=bad}),"amount"),
                "malformed receipt amount rejected "+bad);
        void Open(string provider,bool sub)
        {
            db.Create(new(provider,provider,"USD"));
            var connection=db.PrepareBinding(provider,sub?"sub2api 账户":"New API",
                sub?"https://sub.vankit.top":"https://moyuu.cc",sub?null:"42");
            var candidate=db.StageWallet(connection,sub?new(db.Now,80,AccountId:42):new(db.Now,80,0,500000));
            var preview=db.PreviewUpgrade(new(provider,candidate.Revision,candidate.CandidateId,new("skip"),new("skip")));
            db.ConfirmWallet(new(preview.PreviewId,Ledger.Id()));
        }
        Open("orders",false);
        long start=db.Now;
        time.Step(60);
        var at=db.Now-5000;
        int pages=0;
        bool pending=true,duplicate=false;
        using var site=new HttpClient(new Http(req=>
        {
            var page=int.Parse(req.RequestUri!.Query.Split('=')[1].Split('&')[0]);
            pages++;
            var items=Enumerable.Range(1+(page-1)*100,page==3?1:100).Select(i=>new
            {
                id=duplicate?1:i,status=i==201 && pending?"pending":"success",user_id=42,
                trade_no="demo-"+i,payment_provider="epay",amount="5.125",money="34.01",currency="CNY",
                complete_time=(i>=200?at:start-10000)/1000
            }).ToArray();
            return new {success=true,data=new {page,total=201,items}};
        }));
        var api=new RemoteClient(site,_=>"fixture");
        var b=db.Remote("orders")!;
        var next=new Reading(db.Now,89.25m,1,500000);
        var recent=await api.Deposits(b with {Address="https://example.invalid"},next,start-20000,default,1);
        check(pages==1 && recent.Items.Length==100,"a partial first page is a valid recent scan, not full coverage");
        pages=0;
        var batch=await api.Deposits(b,next,start,default);
        check(pages==3 && batch.Items is [{Amount:5.125m,Paid:34.01m,Unit:"CNY"}],"three order pages, exact decimal strings and pending payment excluded");
        pending=false;
        db.Observe(b,next);
        time.Step(30);
        var run=db.ClaimReceipt()!;
        async Task Finish(ReceiptRun active)=>db.FinishReceipt(active,await api.Deposits(active.Binding,active.Through,active.From,default));
        await Finish(run);
        check(db.Snapshot("orders") is {Wallet.Credit:10.25m,Balance:89.25m,Receipts.State:"applied"} &&
            db.Snapshot("orders").PaidByUnit["CNY"]==68.02m,"two distinct equal orders, payment transition and simultaneous charge");
        var receipt=db.Observations("orders").First(f=>f.Mark!=null).Observation;
        db.Annotate(receipt.Id,new("赠送"));
        db.ReviewRecent("orders");await Finish(db.ClaimReceipt()!);
        check(db.Snapshot("orders").Wallet is {Credit:5.125m,Gift:5.125m} && db.LocalAmounts("orders").Credit==5.125m && db.Snapshot("orders").PaidByUnit["CNY"]==34.01m,
            "recheck does not replace manual classification or count duplicate money");
        duplicate=true;
        try {await api.Deposits(b,next,start,default);throw new Exception("duplicate page accepted");}
        catch(InvalidDataException ex){check(ex.Message=="订单凭据重复","page mutation cannot re-credit a receipt");}

        Open("log",false);
        time.Step(60);
        var logTime=db.Now/1000-5;
        using var logs=new HttpClient(new Http(req=>req.RequestUri!.AbsolutePath.Contains("topup")?
            new {success=true,data=new {items=Array.Empty<object>(),total=0}}:
            new {success=true,data=new {items=new[]{new {type=1,user_id=42,created_at=logTime,
                content="使用在线充值成功，充值金额: ＄6.125 额度，支付金额：42.00"}},total=1}}));
        db.Observe(db.Remote("log")!,new(db.Now,85.125m,1,500000));
        time.Step(30);
        var request=db.ClaimReceipt()!;
        db.FinishReceipt(request,await new RemoteClient(logs,_=>"fixture").Deposits(request.Binding,request.Through,request.From,default));
        check(db.Snapshot("log") is {Wallet.Credit:6.125m,Receipts.State:"applied"} && db.Snapshot("log").PaidByUnit["USD"]==6.125m,
            "Moyuu logs without currency use the wallet default, not the unlabelled printed amount");

        Open("late-currency",false);
        time.Step(60);
        var payment=new Deposit("new:delayed",db.Now-5000,4,"New API 订单 · epay");
        db.Observe(db.Remote("late-currency")!,new(db.Now,84,0,500000));
        time.Step(30);
        db.FinishReceipt(db.ClaimReceipt()!,new("42",[payment],"ok"));
        check(db.Snapshot("late-currency").PaidByUnit["USD"]==4,"verified order without payment keeps the default");
        for(int i=0;i<2;i++)
        {
            db.ReviewRecent("late-currency");
            db.FinishReceipt(db.ClaimReceipt()!,new("42",[payment with {Paid=28,Unit="CNY"}],"ok"));
        }
        check(db.Snapshot("late-currency").PaidByUnit.Count==1 && db.Snapshot("late-currency").PaidByUnit["CNY"]==28 && db.Snapshot("late-currency").Wallet.Credit==4,
            "late payment enriches the same untouched order once");

        Open("codes",true);
        time.Step(60);
        var now=time.GetUtcNow().AddSeconds(-5);
        using var codes=new HttpClient(new Http(req=>req.RequestUri!.AbsolutePath.Contains("orders")?
            new {code=0,data=new {items=Array.Empty<object>(),total=0}}:
            new {code=0,data=new {items=new[]{new {id=12,type="balance",status="used",used_by=42,value="6.125",used_at=now}},total=1}}));
        db.Observe(db.Remote("codes")!,new(db.Now,86.125m,AccountId:42));
        time.Step(30);
        var job=db.ClaimReceipt()!;
        db.FinishReceipt(job,await new RemoteClient(codes,_=>"fixture").Deposits(job.Binding,job.Through,job.From,default));
        check(db.Snapshot("codes") is {Wallet.Credit:6.125m,Receipts.State:"applied"} && db.Snapshot("codes").PaidByUnit["USD"]==6.125m &&
            db.Observations("codes").Any(f=>f.Observation.Proof?.Contains("默认充值")==true),
            "a verified Vankit redemption is editable provisional credit, with default payment");
    }

    static async Task SubAccount(Ledger db,ManualClock time,Action<bool,string> check,Action<Action,string> reject)
    {
        db.Create(new("s","Sub","USD"));
        var proposal=db.PrepareBinding("s","sub2api 账户","https://other.invalid",null);
        var candidate=db.StageWallet(proposal,new(db.Now,10,AccountId:8,Recharged:20));
        db.ConfirmWallet(new(db.PreviewUpgrade(new("s",candidate.Revision,candidate.CandidateId,new("skip"),new("skip"))).PreviewId,"sub"));
        var sub=db.Remote("s")!;
        time.Step(60);
        int renewed=0;
        int owner=8;
        var timestamp=time.GetUtcNow();
        using var web=new HttpClient(new Http(req=>
        {
            var route=req.RequestUri!.AbsolutePath;
            if(route.Contains("/auth/login"))throw new Exception("unexpected password login");
            if(route.Contains("/auth/refresh"))renewed++;
            if(route.Contains("/orders/") || route.EndsWith("history"))
                if(req.Headers.Authorization?.Parameter!="renewed")throw new Exception("incorrect grant");
            object data=route switch{
                "/api/v1/auth/refresh"=>new{access_token="renewed",refresh_token="rotated",expires_in=3600},
                "/api/v1/auth/me" when req.Headers.Authorization?.Parameter is "initial" or "renewed"=>new{id=owner,balance=10,total_recharged=50},
                "/api/v1/payment/orders/my"=>new{total=2,items=new[]{
                    new{id=1,user_id=8,order_type="balance",status="COMPLETED",amount="5.0",bonus_amount="1",pay_amount="20",currency="CNY",completed_at=timestamp},
                    new{id=2,user_id=8,order_type="subscription",status="COMPLETED",amount="4.0",bonus_amount="0",pay_amount="20",currency="CNY",completed_at=timestamp}}},
                "/api/v1/redeem/history"=>new{total=2,items=new[]{
                    new{id=3,used_by=8,type="balance",status="used",value=5m,used_at=timestamp},
                    new{id=4,used_by=8,type="balance",status="used",value=.25m,used_at=timestamp}}},
                _=>throw new Exception(route)};
            return new{code=0,data};
        }));
        string stored="";
        var client=new RemoteClient(web,_=>stored,saveGrant:(_,value)=>stored=value);
        var login=JsonSerializer.SerializeToElement(new{access_token="initial",refresh_token="temporary",expires_in=1,
            user=new{id=8,email="sample@example.invalid"},temp_token="one-shot"});
        stored=await client.CompleteSubWebLogin(sub.Address,login,default);
        check(!stored.Contains("one-shot") && !stored.Contains("example.invalid"),"web login stores neither verification code nor email");
        var readings=await Task.WhenAll(client.Query(sub,default),client.Query(sub,default));
        check(renewed==1 && readings.All(r=>r.AccountId==8 && r.Recharged==null),"single refresh and rotated grant reused");
        var deposits=await client.Deposits(sub,readings[0] with {At=db.Now},db.Now-60000,default);
        check(deposits.Items.Length==2 && deposits.Items.Sum(d=>d.Amount)==5.25m,"sub2api order/redeem collision and subscription excluded");
        db.Observe(sub,new(db.Now,15.25m,AccountId:8,Recharged:25.25m));
        time.Step(31);
        db.FinishReceipt(db.ClaimReceipt()!,deposits);
        check(db.Snapshot("s").Wallet is {Credit:5.25m,Gift:0} && db.Receipts("s",0) is [{DefaultPaid:true}],
            "ambiguous redemption preserves the default, never adds a second payment");
        var pending=JsonSerializer.SerializeToElement(new {requires_2fa=true,user=new{id=8},access_token="initial"});
        try{await client.CompleteSubWebLogin(sub.Address,pending,default);throw new Exception("incomplete second factor");}
        catch(InvalidDataException){check(true,"challenge alone cannot authorize a wallet");}
        owner=9;
        try{await client.CompleteSubWebLogin(sub.Address,login,default);throw new Exception("wrong owner");}
        catch(InvalidDataException){check(true,"sign-in refuses a different account from the profile endpoint");}
        owner=8;
        stored=await client.CompleteSubWebLogin(sub.Address,login,default);
        var saved=stored;
        owner=9;
        try{await client.Query(sub,default);throw new Exception("rotated owner");}
        catch(InvalidDataException){check(renewed==2 && stored==saved,"renewal verifies account before persisting an updated grant");}
        time.Step(10);
        db.Observe(sub,new(db.Now,15.5m,AccountId:8,Recharged:25.50m));
        check(db.Snapshot("s").Wallet.Credit==5.50m,"comparable cumulative increase is not rounded");
        time.Step(5);
        reject(()=>db.Observe(sub,new(db.Now,999,AccountId:10)),"sub2api identity mismatch");
        time.Step(31);
        db.FinishReceipt(db.ClaimReceipt()!,null);
    }
}
