#if DEBUG
namespace Deck;
internal partial class Shell
{
    const string BillingCards="""
        <main><div role=dialog><h2>计费历史</h2><input type=search>
        <div id=cards></div><footer><span id=summary></span>
        <button id=prev onclick="show(-1)"><svg></svg></button>
        <button id=next onclick="show(1)"><svg></svg></button></footer></div>
        <script>
        let page=0
        function show(delta){
          page+=delta
          let first=page*10+1,last=Math.min(first+9,23)
          cards.innerHTML=''
          for(let i=first;i<=last;i++)
            cards.innerHTML+='<article>订单号 W'+i+'<br>2020/1/2 12:00:00<br>'+
              (i===5?'Pending<br>额度 — 支付 —':'Success<br>额度 $10.1234<br>支付 68.00 CNY')+'</article>'
          summary.innerText='显示第 '+first+'–'+last+' 条，共 23 条'
          prev.disabled=page===0;next.disabled=last===23
        }
        show(0)
        </script></main>
        """;

    const string SegmentedList="""
        <main>
          <button type=button onclick="document.querySelector('form').hidden=false">筛选</button>
          <form hidden data-log-filter>日志类型<select><option>其他</option><option>充值</option></select>
          <input placeholder=开始时间><input placeholder=结束时间>
          <button type=button onclick="searchPage()">搜索</button></form>
          <div data-receipt-card>2020-01-01 00:00:00<br>充值<br>使用在线充值成功，充值金额: ＄1 额度，支付金额：1.00</div>
          <p>共 1 条</p>
          <script>
          function searchPage(){
            const row=document.querySelector('[data-receipt-card]')
            const first=document.querySelector('input').value
            row.innerHTML=''
            setTimeout(()=>{ row.innerHTML=first+'<br>充值<br>使用在线充值成功，充值金额: ＄1.000001 额度，支付金额：7.00' },100)
          }
          </script>
        </main>
        """;
    static string SubPage(string path)=>path switch
    {
        "/api/v1/auth/me"=>"""{"code":0,"data":{"id":81,"status":"active"}}""",
        "/index.js"=>"""
            export const client={defaults:{baseURL:'/api/v1'},async get(path){return (await fetch('/api/v1'+path)).json()}}
            """,
        "/orders"=>"""
            <script type=module src="/index.js"></script>
            <main>
            <div class=order-card>2020/1/1 13:00:00<br>订单编号 B2<br>实付 ¥20<br>已完成</div>
            <div id=pages>第 2 / 2 页</div><button id=prev onclick="load(1)">上一页</button>
            <button aria-label="前往下一页" id=next disabled onclick="load(2)">下一页</button>
            <script>
            function load(page){
              const row=document.querySelector('.order-card')
              prev.disabled=next.disabled=true
              row.innerHTML=''
              setTimeout(()=>{
                pages.innerText='第 '+page+' / 2 页'
                row.innerHTML=page==1?'2020-01-01 12:00:00<br>订单编号 A1<br>实付 ¥68<br>已完成':'2020/1/1 13:00:00<br>订单编号 B2<br>实付 ¥20<br>已完成'
                prev.disabled=page===1;next.disabled=page===2
              },120)
            }
            </script></main>
            """,
        _=>"""
            <script type=module src="/index.js"></script>
            <main><div class=activity-item>商品 $999</div><section><h3>最近活动</h3>
            <div><p>余额充值（兑换）</p><p>2020/1/1 12:00:40</p><p>+$10</p></div>
            <div><p>余额充值（兑换）</p><p>2020/1/1 13:00:38</p><p>+$3</p></div>
            <div><p>余额充值（兑换）</p><p>2020/1/1 14:00:00</p><p>+$2</p></div>
            <p>总计 3 条</p></section></main>
            """
    };

    async Task CheckMoreReceiptWindows(string provider,string id)
    {
        try
        {
            var cards=await OpenReceipts(JsonSerializer.SerializeToElement(new {provider,candidateId=id,history=true,
                address="https://new.invalid/wallet",paidUnit="CNY"}));
            if(cards is not {Complete:false,Count:22,Pages:3,Credit:222.7148m} || cards.Paid["CNY"]!=1496)
                throw new Exception("billing history, 10/10/3 cards and one pending order "+cards?.Issue);
            ledger.DiscardReceipts(cards.Id);
            segmentedReceipts=true;
            var first=Rules.Local(ledger.Now,480).AddMonths(-1).ToString("yyyy-MM-01");
            var args=JsonSerializer.SerializeToElement(new {provider,candidateId=id,history=true,paidUnit="CNY",first,whole=true});
            var two=await OpenReceipts(args);
            if(two is not {Complete:true,Credit:2.000002m,Count:2} || two.Paid["CNY"]!=14)
                throw new Exception("month filtering, search and coverage "+two?.Issue);
            ledger.DiscardReceipts(two.Id);
            segmentedReceipts=false;
            subReceipts=true;
            var context=ledger.StageWallet(ledger.PrepareBinding(provider,"sub2api 账户","https://sample.invalid",null),
                new(ledger.Now,20,AccountId:81));
            var selection=JsonSerializer.SerializeToElement(new {provider,candidateId=context.CandidateId,history=true,paidUnit="CNY"});
            var review=await OpenReceipts(selection);
            if(review is not {Complete:true,Count:3,Pending:3} || review.Rows.Count(r=>r.Kind=="suggestion")!=2 ||
                review.Rows.Sum(r=>r.Paid)!=88 || review.Rows.Sum(r=>r.Amount)!=15 || receiptWindows!=0)
                throw new Exception("dual web lists, paging and store exclusion "+review?.Issue);
            ledger.DiscardWalletPreview(context.CandidateId);
        }
        finally{subReceipts=false;segmentedReceipts=false;}
    }
}
#endif
