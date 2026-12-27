using static Deck.Rules;
using System.Globalization;
namespace Deck;

public sealed partial class Ledger
{
    // Calendar keys come from covering indexes. No movement payload is read for other days.
    public string[] StatementDates(string provider,bool remote,bool monthly,CancellationToken cancel=default,string? periodId=null)
    {
        lock(gate)
        {
            var state=Period(provider,periodId);
            if(!LegacyJournal(state))
            {
                var sql="SELECT DISTINCT day FROM wallet_entry WHERE period=$0 AND kind=$1";
                if(monthly)sql+=" UNION SELECT day FROM wallet_day WHERE period=$0";
                return StreamRows(sql,cancel,state.Id,state.Remote?"report":"movement").Select(r=>(string)r[0]!)
                    .Select(d=>monthly?d[..7]:d).Distinct().OrderDescending(StringComparer.Ordinal).ToArray();
            }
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
    public DiaryEntry[] DiaryMonth(string provider,string month,bool remote,CancellationToken cancel=default,string? periodId=null)
    {
        lock(gate)
        {
            var first=DateOnly.ParseExact(month+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture);
            var state=Period(provider,periodId);
            var p=Find<Provider>("providers",provider);
            var days=new List<DiaryEntry>();
            for(var d=first.AddMonths(1).AddDays(-1);d>=first;d=d.AddDays(-1))
            {
                cancel.ThrowIfCancellationRequested();
                var day=d.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
                if(string.CompareOrdinal(day,DayAgo(0))>0)continue;
                var entry=!LegacyJournal(state)?PeriodDay(state,day,cancel):
                    remote?RemoteDay(provider,day,cancel):LocalDay(p,day,cancel);
                if(entry!=null)days.Add(entry);
            }
            return days.ToArray();
        }
    }
    public record StatementBatch(Array Rows,bool More);
    public object Statement(string provider,string day,bool remote,int page,CancellationToken cancel=default)
        =>StatementPage(provider,day,remote,page,cancel).Rows;
    public StatementBatch StatementPage(string provider,string day,bool remote,int page,CancellationToken cancel=default,string? periodId=null)
    {
        lock(gate)
        {
            Require(page is >=0 and <=100000 && DateOnly.TryParseExact(day,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _));
            // Look ahead by one row without materializing its evidence or any prior pages.
            var state=Period(provider,periodId);
            if(!LegacyJournal(state))remote=state.Remote;
            var key=LegacyJournal(state)?null:state.Id;
            var records=StreamRows(remote?"""
                SELECT r.data,c.v FROM remote_days d JOIN remote_reports r USING(id) LEFT JOIN config c ON c.k='mark:'||d.id
                WHERE d.provider=$0 AND d.day=$1 AND ($3 IS NULL OR EXISTS(SELECT 1 FROM wallet_entry x WHERE x.kind='report' AND x.id=r.id AND x.period=$3)) ORDER BY d.rowid DESC LIMIT 101 OFFSET $2
                """:"""
                SELECT m.data FROM movements m WHERE m.provider=$0 AND m.day=$1
                AND ($3 IS NULL OR EXISTS(SELECT 1 FROM wallet_entry x WHERE x.kind='movement' AND x.id=m.id AND x.period=$3))
                ORDER BY m.rowid DESC LIMIT 101 OFFSET $2
                """,cancel,provider,day,page*100L,key);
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
