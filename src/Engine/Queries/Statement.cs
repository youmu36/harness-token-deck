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
            var shared=SharedRemote(state,cancel);
            if(shared!=null && monthly)return shared.Summaries.Keys.Select(x=>x[..7]).Distinct().OrderDescending().ToArray();
            var imported=Rows("""
                    SELECT DISTINCT day FROM wallet_peer WHERE period=$0 AND
                    ($1 OR json_array_length(data,'$.money.entries')>0)
                    """,state.Id,monthly);
            var dates=imported.Select(r=>(string)r[0]!).Concat(shared?.Summaries.Keys.AsEnumerable()??[]);
            if(!LegacyJournal(state))
            {
                var sql="SELECT DISTINCT day FROM wallet_entry WHERE period=$0 AND kind=$1";
                if(monthly)sql+=" UNION SELECT day FROM wallet_day WHERE period=$0";
                return StreamRows(sql,cancel,state.Id,state.Remote?"report":"movement").Select(r=>(string)r[0]!)
                    .Concat(dates).Select(d=>monthly?d[..7]:d).Distinct().OrderDescending(StringComparer.Ordinal).ToArray();
            }
            var query=remote?"SELECT DISTINCT day FROM remote_days WHERE provider=$0":
                "SELECT DISTINCT day FROM movements WHERE provider=$0";
            if(monthly)query+=remote?
                " UNION SELECT DISTINCT day FROM evidence WHERE provider=$0":
                " UNION SELECT DISTINCT day FROM buckets WHERE provider=$0 AND history=0";
            var keys=StreamRows(query,cancel,provider).Select(r=>(string)r[0]!).Concat(dates).Select(d=>monthly?d[..7]:d).ToHashSet();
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
            var shared=SharedRemote(state,cancel);
            for(var d=first.AddMonths(1).AddDays(-1);d>=first;d=d.AddDays(-1))
            {
                cancel.ThrowIfCancellationRequested();
                var day=d.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
                if(string.CompareOrdinal(day,DayAgo(0))>0)continue;
                var entry=shared!=null?null:!LegacyJournal(state)?PeriodDay(state,day,cancel):
                    remote?RemoteDay(provider,day,cancel):LocalDay(p,day,cancel);
                entry=WithImportedDay(state,day,entry,cancel);
                if(entry!=null)days.Add(entry);
            }
            return days.ToArray();
        }
    }
    Movement[] CombinedMovements(string provider,string? day,string? localPeriod,string? importedPeriod,int page,CancellationToken cancel)
    {
        // Imported IDs are scoped to a publisher and a day. These rows are read-only and cannot be
        // mistaken for local branch identifiers, editable receipts or site evidence.
        return StreamRows("""
            SELECT data,alias,device,idx,day,period,lineage FROM (
                SELECT m.data AS data,NULL AS alias,NULL AS device,m.rowid AS idx,m.day AS day,
                    e.period AS period,NULL AS lineage,e.at AS stamp
                FROM movements m JOIN wallet_entry e ON e.kind='movement' AND e.id=m.id
                WHERE m.provider=$0 AND ($1 IS NULL OR m.day=$1) AND ($3 IS NULL OR e.period=$3)
                UNION ALL
                SELECT j.value,p.alias,p.device,j.key,p.day,p.period,p.lineage,json_extract(j.value,'$.at')
                FROM wallet_peer p JOIN wallet_period w ON p.period=w.id,json_each(p.data,'$.money.entries') j
                WHERE w.provider=$0 AND ($4 IS NULL OR p.period=$4) AND ($1 IS NULL OR p.day=$1))
            ORDER BY day DESC,stamp DESC,device,lineage,idx DESC LIMIT 101 OFFSET $2
            """,cancel,provider,day,page*100L,localPeriod,importedPeriod).Select(row=>
        {
            if(row[1]==null)return BranchLabel(Unpack<Movement>(row[0]));
            var m=Unpack<CloudPosting>(row[0]);
            return new Movement($"cloud:{row[2]}:{row[6]}:{row[4]}:{row[3]}",provider,(string)row[4]!,m.Kind=="本地消费" && m.At==0?"本地消费（日合计）":m.Kind,m.Amount,m.Credit,m.Paid,
                m.Unit,At:m.At,Before:m.Before,After:m.After,BalanceDelta:m.BalanceDelta,Period:(string)row[5]!,
                Origin:(string)row[1]!);
        }).ToArray();
    }

    public record StatementBatch(Array Rows,bool More,DiaryEntry? SharedDay=null);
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
            if(!remote && One("SELECT 1 FROM wallet_peer WHERE period=$0 AND day=$1 LIMIT 1",state.Id,day)!=null)
            {
                var movements=CombinedMovements(provider,day,key,state.Id,page,cancel);
                return new(movements.Take(100).ToArray(),movements.Length>100);
            }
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
            return new(rows,more,remote && page==0?WithImportedDay(state,day,null,cancel):null);
        }
    }
}
