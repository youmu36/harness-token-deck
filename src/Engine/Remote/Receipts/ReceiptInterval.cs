using static Deck.Rules;
using System.Globalization;
namespace Deck;

public sealed record ReceiptInterval(long Start,long End,string First,string Last)
{
    public static ReceiptInterval[] Months(string date,long through,int offset)
    {
        Require(DateOnly.TryParseExact(date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var first)
            && offset is >=-720 and <=840,"请核对站点日期");
        var cursor=new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue),TimeSpan.FromMinutes(offset));
        var last=Local(through,offset);
        Require(cursor<=last && cursor.Year>=1970 && cursor.AddYears(10)>=last,"日期范围应在截止日前十年以内");
        var result=new List<ReceiptInterval>();
        string Text(DateTimeOffset value)=>value.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture);
        while(cursor<=last)
        {
            var next=cursor.AddDays(1-cursor.Day).AddMonths(1);
            var end=next<=last?next.AddMilliseconds(-1):last;
            result.Add(new(cursor.ToUnixTimeMilliseconds(),end.ToUnixTimeMilliseconds(),Text(cursor),Text(end)));
            cursor=next;
        }
        return result.ToArray();
    }

    public static ReceiptRange Combine(ReceiptInterval[] expected,IReadOnlyList<ReceiptRange> ranges,bool confirmed)
    {
        Require(expected.Length>0 && ranges.Count==expected.Length && ranges.Sum(r=>r.Rows.Length)<=10000 &&
            ranges.Sum(r=>r.Pages)<=250,"分段数量或总页数超限，请缩小范围");
        for(int i=0;i<expected.Length;i++)
        {
            var part=ranges[i];
            Require(expected[i].Start==part.From && expected[i].End==part.Through &&
                (i==0 || expected[i-1].End+1==expected[i].Start) &&
                part.Rows.All(r=>r.At>=part.From && r.At<=part.Through),"日期分段不连续或列表越界");
        }
        var complete=confirmed && ranges.All(r=>r.Complete);
        return new(ranges.SelectMany(r=>r.Rows).ToArray(),complete,complete?null:"日期覆盖不足，仅供参考",
            ranges.Sum(r=>r.Pages),expected[0].Start,expected[^1].End);
    }
}
