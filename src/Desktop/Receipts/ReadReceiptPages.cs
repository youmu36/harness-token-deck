using Microsoft.Web.WebView2.Core;
using static Deck.Rules;

namespace Deck;

internal partial class Shell
{
    sealed record PageSnapshot(int Page,int? Total,bool More,bool Matches,bool Unrestricted,PageLine[] Rows,int? PageCount,int? Start);
    static string ReadPageSource()
    {
        using var stream=typeof(Shell).Assembly.GetManifestResourceStream("Deck.ReadReceiptPage.js")!;
        using var reader=new StreamReader(stream);
        return reader.ReadToEnd();
    }
    static async Task<ReceiptRange> CollectPages(CoreWebView2 web,string site,ReceiptContext scope,ReceiptPageOwner owner,string kind,
        Action<string> progress,CancellationToken cancel,ReceiptInterval? interval=null)
    {
        var source=ReadPageSource();
        Task<string> Action(string name)
        {
            Require(SubKeys.SameOrigin(site,web.Source),"记录页已离开授权站点");
            var code=$"({source})({JsonSerializer.Serialize(kind)},{JsonSerializer.Serialize(name)},{JsonSerializer.Serialize(interval,Ledger.Json)})";
            return web.ExecuteScriptAsync(code).WaitAsync(cancel);
        }
        var pages=new PageCoverage(kind);
        var location=web.Source;
        await owner.Verify(cancel);
        if(kind=="log" && await Action("filter")=="true")await Task.Delay(160,cancel);
        if(kind=="log" && await Action("type")=="true")
        {
            await Task.Delay(180,cancel);
            Require(await Action("choose")=="true","请在日志筛选中选择充值后再试");
            await Task.Delay(180,cancel);
        }
        var applied=kind!="log" || await Action("apply")=="true";
        if(interval!=null)
        {
            await Task.Delay(180,cancel);
            Require(applied && await Action("search")=="true","无法核实日期控件，请取消分段，手动设置范围后再试");
        }
        if(kind=="log")await Task.Delay(600,cancel);
        bool allTime=true;
        string? last=null;
        int priorPage=int.MaxValue,accepted=0;
        for(int target=1;target<=250;)
        {
            PageSnapshot? snapshot=null;
            for(int wait=0;wait<45;wait++)
            {
                cancel.ThrowIfCancellationRequested();
                var json=await Action("read");
                Require(json.Length<=250000,"页面数据过多，请调低每页条数");
                var sample=JsonSerializer.Deserialize<PageSnapshot>(json,Ledger.Json);
                if(sample?.Start is int start)
                {
                    if(start==accepted && sample.Page==0)sample=sample with {Page=target};
                    if(start!=accepted && target>1)sample=null;
                    if(target==1 && start>0)sample=sample! with {Page=start+1};
                }
                if(sample!=null && sample.Page>1 && sample.Page<priorPage && target==1 && await Action("first")=="true")
                {priorPage=sample.Page;await Task.Delay(400,cancel);wait=-1;continue;}
                if(sample?.Page==target && (sample.Rows.Length>0 || sample.Total==0) && json!=last)
                {
                    await Task.Delay(170,cancel);
                    if(await Action("read")==json){snapshot=sample;last=json;break;}
                }
                await Task.Delay(200,cancel);
            }
            if(snapshot==null)break;
            allTime&=snapshot.Unrestricted && applied;
            var rows=await Task.Run(()=>snapshot.Rows.Select(line=>PageEvidence.Parse(line,kind,scope.Offset,scope.PaidUnit)).ToArray(),cancel);
            Require(interval==null || rows.All(r=>r.At>=interval.Start && r.At<=interval.End),"列表未按指定范围返回，请重新查询");
            if(!pages.Accept(new(kind,target,snapshot.Total,snapshot.More,rows,snapshot.Matches,snapshot.PageCount)))break;
            progress(snapshot.Total!=null?$"已核对第 {target} 页，共 {snapshot.Total} 条":$"已核对第 {target} / {snapshot.PageCount} 页");
            if(!snapshot.More || await Action("next")!="true")break;
            accepted+=rows.Length;
            target++;
        }
        Require(new Uri(web.Source).AbsolutePath==new Uri(location).AbsolutePath,"采集期间记录页已改变，请重新核对");
        await owner.Verify(cancel);
        var range=pages.Finish();
        Require(range.Pages>0,range.Issue??"未识别记录，请手动设置筛选并重试");
        if(kind=="wallet")return range with {Complete=false,Issue=range.Issue??
            "近期订单仅供核对。订单时间未必是到账时间，较早记录请从通用日志补查。"};
        if(interval!=null)return range with {From=interval.Start,Through=interval.End};
        if(!applied)return range with {Complete=false,Issue="未核实日志筛选已提交，请重新搜索后核对"};
        return !allTime && scope.History?range with {Complete=false,Issue="未证实已覆盖开账前全部历史，仅供参考"}:range;
    }
}
