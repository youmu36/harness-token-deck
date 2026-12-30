using Microsoft.Web.WebView2.Core;
using System.Collections.Generic;
using static Deck.Rules;
namespace Deck;

internal partial class Shell
{
    readonly Dictionary<(string Binding,string Period,string Site,string? Unit,ReceiptInterval Range),(long Until,ReceiptRange Result)> readMonths=[];
    async Task<ReceiptRange> ReadMonths(CoreWebView2 web,string site,ReceiptContext scope,ReceiptPageOwner owner,ReceiptInterval[] intervals,
        bool confirmed,Action<string> progress,CancellationToken cancel)
    {
        foreach(var item in readMonths.Where(p=>p.Value.Until<=ledger.Now).ToArray())readMonths.Remove(item.Key);
        var parts=new List<ReceiptRange>();
        int rows=0,pages=0;
        foreach(var interval in intervals)
        {
            cancel.ThrowIfCancellationRequested();
            var month=interval.First[..7];
            progress($"正在核对 {month}，第 {parts.Count+1} / {intervals.Length} 段");
            var key=(scope.Binding.Id,scope.PeriodId,site,scope.PaidUnit,interval);
            ReceiptRange range;
            if(readMonths.TryGetValue(key,out var prior))
            {
                await owner.Verify(cancel);
                range=prior.Result;
            }
            else range=await CollectPages(web,site,scope,owner,"log",text=>progress(month+" · "+text),cancel,interval);
            Require(range.Complete && (rows+=range.Rows.Length)<=10000 && (pages+=range.Pages)<=250,
                "有日期未读完或总量超限，请缩小范围后重试");
            if(readMonths.Count<120 && readMonths.Values.Sum(p=>p.Result.Rows.Length)+range.Rows.Length<=10000)
                readMonths[key]=(ledger.Now+900000,range);
            parts.Add(range);
            if(parts.Count<intervals.Length)await Task.Delay(350,cancel);
        }
        var result=ReceiptInterval.Combine(intervals,parts,confirmed);
        foreach(var interval in intervals)readMonths.Remove((scope.Binding.Id,scope.PeriodId,site,scope.PaidUnit,interval));
        return result;
    }
}
