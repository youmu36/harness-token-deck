using static Deck.Rules;
using System.Globalization;
namespace Deck;

public sealed partial class Ledger
{
    // Calendar keys come from covering indexes. No movement payload is read for other days.
    public string[] StatementDates(string provider,bool remote,bool monthly,CancellationToken cancel=default)
    {
        lock(gate)
        {
            var query=remote?"SELECT DISTINCT day FROM remote_days WHERE provider=$0":
                "SELECT DISTINCT day FROM movements WHERE provider=$0";
            if(monthly)query+=remote?
                " UNION SELECT DISTINCT day FROM evidence WHERE provider=$0":
                " UNION SELECT DISTINCT day FROM buckets WHERE provider=$0 AND history=0";
            var keys=StreamRows(query,cancel,provider).Select(r=>(string)r[0]!).Select(d=>monthly?d[..7]:d).ToHashSet();
            if(monthly && remote)
            {
                int offset=Settings.Offset;
                foreach(var r in StreamRows("SELECT start,finish FROM actuals WHERE provider=$0",cancel,provider))
                {
                    var month=DateOnly.Parse(Day((long)r[0]!,offset)[..8]+"01");
                    var last=DateOnly.Parse(Day((long)r[1]!-1,offset));
                    for(;month<=last;month=month.AddMonths(1))keys.Add(month.ToString("yyyy-MM"));
                }
            }
            return keys.OrderDescending(StringComparer.Ordinal).ToArray();
        }
    }
    public DiaryEntry[] DiaryMonth(string provider,string month,bool remote,CancellationToken cancel=default)
    {
        lock(gate)
        {
            var first=DateOnly.ParseExact(month+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture);
            var p=Find<Provider>("providers",provider);
            var days=new List<DiaryEntry>();
            for(var d=first.AddMonths(1).AddDays(-1);d>=first;d=d.AddDays(-1))
            {
                cancel.ThrowIfCancellationRequested();
                var day=d.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
                if(string.CompareOrdinal(day,DayAgo(0))>0)continue;
                var entry=remote?RemoteDay(provider,day,cancel):LocalDay(p,day,cancel);
                if(entry!=null)days.Add(entry);
            }
            return days.ToArray();
        }
    }
    public record StatementBatch(Array Rows,bool More);
    public object Statement(string provider,string day,bool remote,int page,CancellationToken cancel=default)
        =>StatementPage(provider,day,remote,page,cancel).Rows;
    public StatementBatch StatementPage(string provider,string day,bool remote,int page,CancellationToken cancel=default)
    {
        lock(gate)
        {
            Require(page is >=0 and <=100000 && DateOnly.TryParseExact(day,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _));
            // Look ahead by one row without materializing its evidence or any prior pages.
            var records=StreamRows(remote?"""
                SELECT r.data,c.v FROM remote_days d JOIN remote_reports r USING(id) LEFT JOIN config c ON c.k='mark:'||d.id
                WHERE d.provider=$0 AND d.day=$1 ORDER BY d.rowid DESC LIMIT 101 OFFSET $2
                """:"SELECT data FROM movements WHERE provider=$0 AND day=$1 ORDER BY rowid DESC LIMIT 101 OFFSET $2",
                cancel,provider,day,page*100L);
            bool more=false;
            IEnumerable<object?[]> Page()
            {
                int count=0;
                foreach(var row in records)
                {
                    if(count++==100){more=true;yield break;}
                    yield return row;
                }
            }
            Array rows=remote?Page().Select(r=>RemoteRow(Unpack<Evidence>(r[0]),r[1]==null?null:Unpack<Marker>(r[1]),cancel)).ToArray():
                Page().Select(r=>BranchLabel(Unpack<Movement>(r[0]))).ToArray();
            return new(rows,more);
        }
    }
}
