using static Deck.Rules;
using System.Globalization;
namespace Deck;

public sealed partial class Ledger
{
    public SessionPage UsageSessions(string source,bool rolling,int page,CancellationToken cancel=default)
    {
        lock(gate)
        {
            Require(Rules.Sources.Contains(source));
            return SessionPageFor(new(source,Page:page),rolling,cancel);
        }
    }
    public SessionPage SessionCosts(Filter filter,CancellationToken cancel=default)
    {
        Require(filter.Device==null,"会话明细仅在本机可用");
        lock(gate)return SessionPageFor(filter,null,cancel);
    }

    // Page compact identities before reading any fact payload. Keep the original start even across midnight.
    SessionPage SessionPageFor(Filter filter,bool? rolling,CancellationToken cancel)
    {
        var now=Now;
        var page=Math.Clamp(filter.Page,0,100000);
        var offset=Settings.Offset;
        var start=Day(rolling==true?now-86400000:now,offset);
        var end=Day(now,offset);
        if(rolling==null)
        {
            var (from,until)=Range(filter);
            start=from.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            end=until.AddDays(-1).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        }
        // Offsets can change. Use the widest possible UTC bounds as an index hint, then test the original fact day.
        var earliest=rolling==true?now-86400000:Midnight(start)-(840L-offset)*60000;
        var upper=rolling!=null?now:Midnight(end)+86400000+(720L+offset)*60000-1;
        object?[] args=[start,end,filter.Source,filter.Provider,filter.Model,filter.GroupId,page*25,earliest,upper,
            rolling==null?SelectedModels(filter,cancel):null];
        var match=rolling switch
        {
            true=>"f.source=$2 AND f.at BETWEEN $7 AND $8",
            false=>"f.source=$2 AND f.day=$1 AND f.at<=$8",
            null=>"""
                f.day BETWEEN $0 AND $1 AND ($2 IS NULL OR b.source=$2)
                AND ($3 IS NULL OR coalesce(f.provider,'')=$3) AND ($4 IS NULL OR f.model=$4)
                AND ($9 IS NULL OR f.model IN (SELECT value FROM json_each($9)))
                """
        };
        var group=filter.GroupId==null?"":" LEFT JOIN price_history h ON h.version=f.version";
        if(filter.GroupId!=null)match+=" AND coalesce(h.group_id,'')=$5";
        string Entries(bool archive,bool details,string restriction)
        {
            var table=archive?"branch_archive f":"facts f INDEXED BY sessions";
            var columns=details?"b.session,b.number,f.data,f.model,"+(archive?"1":"0"):"1";
            return $"SELECT {columns} FROM branches b CROSS JOIN {table}{group} WHERE b.id=f.branch AND {restriction} AND {match}";
        }
        string Both(bool details,string restriction)=>Entries(false,details,restriction)+
            (rolling==null?" UNION ALL "+Entries(true,details,restriction):"");
        var exists=Both(false,"b.session=s.session AND b.last>=$7 AND b.first<=$8");
        var sessions=PageIdentities(exists,args,filter.Source!=null,cancel);
        var selected=sessions.Take(25).ToDictionary(r=>(string)r[0]!,r=>
            new SessionCost((string)r[1]!, (string)r[2]!, (long)r[3]!, (long)r[4]!,now));
        if(selected.Count>0)
        {
            var keys=string.Join(",",Enumerable.Range(args.Length,selected.Count).Select(i=>"$"+i));
            var restrict="b.session IN ("+keys+")";
            foreach(var r in StreamRows(Both(true,restrict),cancel,[..args,..selected.Keys]))
            {
                var session=selected[(string)r[0]!];
                if((long)r[4]! ==0)
                {
                    var f=Unpack<WindowEntry>(r[2]);
                    var u=f.U;
                    session.IncludeFact((long)r[1]!,u.Model,u.At,u.Tokens,u.Duration,u.Started,u.EstimateMs,u.OutputEnd,f.Amount,f.Currency);
                }
                else session.Include((long)r[1]!, (string)r[3]!,Unpack<BranchSlice>(r[2]));
            }
        }
        cancel.ThrowIfCancellationRequested();
        var unassigned=rolling!=null?(long)One("SELECT count(*) FROM facts f WHERE f.branch IS NULL AND "+match,args)!:
            UnassignedRequests(args,match,group);
        return new(start,end,page,sessions.Count>25,selected.Values.ToArray(),unassigned);
    }

    List<object?[]> PageIdentities(string exists,object?[] args,bool bySource,CancellationToken cancel)
    {
        const string columns="s.session,s.source,s.day,s.serial,s.started";
        const string order="ORDER BY s.started DESC,s.serial DESC,s.session";
        var recent=$"""
            FROM session_numbers s WHERE s.started BETWEEN $7 AND $8
            AND ($2 IS NULL OR s.source=$2) AND EXISTS({exists})
            """;
        var sessions=StreamRows($"SELECT {columns} {recent} {order} LIMIT 26 OFFSET $6",cancel,args).ToList();
        if(sessions.Count==26)return sessions;

        // Older continuations sort last. Use the branch activity index to avoid walking years
        // of unrelated sessions when the requested window is sparse or empty.
        var skip=(int)args[6]!;
        if(sessions.Count>0)skip=0;
        else if(skip>0)skip-=(int)(long)One($"SELECT count(*) {recent}",args)!;
        var source=bySource?"a.source=$2 AND ":"";
        sessions.AddRange(StreamRows($"""
            SELECT DISTINCT {columns} FROM branches a CROSS JOIN session_numbers s USING(session)
            WHERE {source}a.last>=$7 AND a.first<=$8 AND s.started<$7 AND EXISTS({exists})
            {order} LIMIT $10 OFFSET $11
            """,cancel,[..args,26-sessions.Count,skip]));
        return sessions;
    }

    long UnassignedRequests(object?[] args,string match,string group)
    {
        // Current ledgers distinguish imports at ingestion. Older copies can have live buckets
        // without any retained branches, so only those copies need a full count comparison.
        var legacy=One("SELECT 1 FROM config WHERE k='legacy-session-counts'")!=null;
        var total=(long)One("""
            SELECT coalesce(sum(json_extract(data,'$.count')),0) FROM buckets LEFT JOIN price_history USING(version)
            WHERE day BETWEEN $0 AND $1 AND ($2 IS NULL OR source=$2) AND ($3 IS NULL OR provider=$3)
            AND ($4 IS NULL OR model=$4) AND ($5 IS NULL OR coalesce(group_id,'')=$5)
            AND ($9 IS NULL OR model IN (SELECT value FROM json_each($9)))
            """+(legacy?"":" AND history=1"),args)!;
        if(!legacy || total==0)return total;
        var assigned=(long)One($"""
            SELECT (SELECT count(*) FROM facts f JOIN branches b ON b.id=f.branch{group} WHERE {match})
                 + (SELECT coalesce(sum(f.requests),0) FROM branch_archive f JOIN branches b ON b.id=f.branch{group} WHERE {match})
            """,args)!;
        return Math.Max(0,total-assigned);
    }
}
