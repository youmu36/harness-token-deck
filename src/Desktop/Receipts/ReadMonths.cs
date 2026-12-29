using Microsoft.Web.WebView2.Core;
using System.Collections.Generic;
using static Deck.Rules;
namespace Deck;

internal partial class Shell
{
    static async Task<ReceiptRange> ReadMonths(CoreWebView2 web,string site,ReceiptContext scope,ReceiptPageOwner owner,ReceiptInterval[] intervals,
        bool confirmed,Action<string> progress,CancellationToken cancel)
    {
        var parts=new List<ReceiptRange>();
        int rows=0,pages=0;
        foreach(var interval in intervals)
        {
            cancel.ThrowIfCancellationRequested();
            var month=interval.First[..7];
            progress($"正在核对 {month}，第 {parts.Count+1} / {intervals.Length} 段");
            var range=await CollectPages(web,site,scope,owner,"log",text=>progress(month+" · "+text),cancel,interval);
            Require(range.Complete && (rows+=range.Rows.Length)<=10000 && (pages+=range.Pages)<=250,
                "有日期未读完或总量超限，请缩小范围后重试");
            parts.Add(range);
            if(parts.Count<intervals.Length)await Task.Delay(350,cancel);
        }
        return ReceiptInterval.Combine(intervals,parts,confirmed);
    }
}
