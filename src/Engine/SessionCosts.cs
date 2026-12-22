namespace Deck;

public record BranchSlice(long Count,long Tokens,long Unknown,string? Unit,decimal Amount,long First,long Last)
{
    public BranchSlice Add(BranchSlice b)=>new(Count+b.Count,Tokens+b.Tokens,Unknown+b.Unknown,
        Unit??b.Unit,Amount+b.Amount,Math.Min(First,b.First),Math.Max(Last,b.Last));
}
public class SessionAmount
{
    public long Tokens {get;private set;}
    public long Count {get;private set;}
    public long Unknown {get;private set;}
    public Dictionary<string,decimal> Cost {get;}=[];
    public long First {get;private set;}=long.MaxValue;
    public long Last {get;private set;}
    internal void Add(BranchSlice s)
    {
        Count+=s.Count;Tokens+=s.Tokens;Unknown+=s.Unknown;
        First=Math.Min(First,s.First);Last=Math.Max(Last,s.Last);
        if(s.Unit!=null)Cost[s.Unit]=Cost.GetValueOrDefault(s.Unit)+s.Amount;
    }
}
public sealed class SessionCost(string source,string day,long serial):SessionAmount
{
    public string Source=>source;
    public string Day=>day;
    public long Serial=>serial;
    public SortedDictionary<long,SessionAmount> Branches {get;}=[];
}
public record SessionPage(string From,string To,int Page,bool More,SessionCost[] Sessions,long Unassigned);

public sealed partial class Ledger
{
    const string Upgrade109="""
        CREATE TABLE branch_archive(branch INTEGER,day TEXT,model TEXT,provider TEXT,version TEXT,requests INTEGER NOT NULL,data TEXT NOT NULL,
            PRIMARY KEY(branch,day,model,provider,version)) WITHOUT ROWID;
        CREATE INDEX archive_day ON branch_archive(day,branch);
        CREATE TABLE receipt_sources(site TEXT,account TEXT,unit TEXT,reference TEXT,report TEXT NOT NULL,
            PRIMARY KEY(site,account,unit,reference)) WITHOUT ROWID;
        CREATE INDEX receipt_report ON receipt_sources(report);
        PRAGMA user_version=109;
        """;
    void Migrate109()
    {
        Run(Upgrade109);
        foreach(var group in new[]{"智谱","月之暗面","阿里巴巴","MiniMax"})
            Run("INSERT OR IGNORE INTO categories VALUES($0,(SELECT count(*) FROM categories))",group);
        // Normalize only unambiguous pool entries. Historical facts, summaries and editions keep
        // their original names. Preserve the original spelling for indexed lookups and Codex pairing.
        var old=Rows("SELECT name FROM models").Select(r=>(string)r[0]!).GroupBy(Rules.ModelId);
        var aliases=new Dictionary<string,string>();
        foreach(var family in old)
        {
            if(family.Count()!=1 || family.Key==family.First())continue;
            aliases.Add(family.Key,family.First());
            Run("UPDATE models SET name=$0 WHERE name=$1",family.Key,family.First());
        }
        if(aliases.Count>0)Put("model-spellings",aliases);
    }
    static BranchSlice CostSlice(Fact f)=>new(1,f.U.Tokens.Input+f.U.Tokens.Output,f.Amount==null?1:0,
        f.Amount!=null?f.Currency:null,f.Amount??0,f.U.At,f.U.At);
    void Archive(long branch,string day,string model,string provider,string version,BranchSlice slice)
    {
        var old=One("""
            SELECT data FROM branch_archive WHERE branch=$0 AND day=$1 AND model=$2 AND provider=$3 AND version=$4
            """,branch,day,model,provider,version);
        if(old!=null)slice=slice.Add(Unpack<BranchSlice>(old));
        Run("INSERT OR REPLACE INTO branch_archive VALUES($0,$1,$2,$3,$4,$5,$6)",branch,day,model,provider,version,slice.Count,Pack(slice));
    }
    void MergeArchive(long branch,long retired)
    {
        foreach(var r in Rows("SELECT day,model,provider,version,data FROM branch_archive WHERE branch=$0",retired))
            Archive(branch,(string)r[0]!, (string)r[1]!, (string)r[2]!, (string)r[3]!,Unpack<BranchSlice>(r[4]));
        Run("DELETE FROM branch_archive WHERE branch=$0",retired);
    }

    readonly record struct RequestCount(long Count);
    // Select session ids first. Only deserialize facts and retained slices for the requested page.
    public SessionPage SessionCosts(Filter filter,CancellationToken cancel=default)
    {
        lock(gate)
        {
            var (from,until)=Range(filter);
            var start=from.ToString("yyyy-MM-dd");var end=until.AddDays(-1).ToString("yyyy-MM-dd");
            var page=Math.Clamp(filter.Page,0,100000);
            object?[] args=[start,end,filter.Source,filter.Provider,filter.Model,filter.GroupId,page*25];
            const string match="""
                WHERE f.day BETWEEN $0 AND $1 AND ($2 IS NULL OR b.source=$2)
                AND ($3 IS NULL OR f.provider=$3) AND ($4 IS NULL OR f.model=$4) AND ($5 IS NULL OR coalesce(h.group_id,'')=$5)
                """;
            static string Entries(bool archive,bool details,string restriction="")
            {
                var table=archive?"branch_archive":"facts";
                var columns=details?"b.number,f.data,"+(archive?"1":"0"):archive?"f.requests":"1 AS requests";
                return $"SELECT b.session,{columns} FROM {table} f JOIN branches b ON b.id=f.branch "+
                    "LEFT JOIN price_history h ON h.version=f.version "+match+restriction;
            }
            var keysOnly=Entries(false,false)+" UNION ALL "+Entries(true,false);
            var sessions=StreamRows("WITH entries AS ("+keysOnly+") "+"""
                SELECT s.session,s.source,s.day,s.serial,sum(sum(e.requests)) OVER () FROM entries e JOIN session_numbers s USING(session)
                GROUP BY s.session ORDER BY s.started DESC,s.session LIMIT 26 OFFSET $6
                """,cancel,args).ToArray();
            var selected=sessions.Take(25).ToDictionary(r=>(string)r[0]!,r=>new SessionCost((string)r[1]!, (string)r[2]!, (long)r[3]!));
            if(selected.Count>0)
            {
                var keys=string.Join(",",Enumerable.Range(7,selected.Count).Select(i=>"$"+i));
                var restrict=" AND b.session IN ("+keys+")";
                var detail=Entries(false,true,restrict)+" UNION ALL "+Entries(true,true,restrict);
                foreach(var r in StreamRows(detail,cancel,[..args,..selected.Keys]))
                {
                    var session=selected[(string)r[0]!];
                    var number=(long)r[1]!;
                    var item=(long)r[3]! ==0 ? CostSlice(Unpack<Fact>(r[2])):Unpack<BranchSlice>(r[2]);
                    if(!session.Branches.TryGetValue(number,out var branch))session.Branches[number]=branch=new();
                    branch.Add(item);session.Add(item);
                }
            }
            long total=0,assigned=sessions.FirstOrDefault()?[4] as long? ?? 0;
            foreach(var r in StreamRows("""
                SELECT data FROM buckets LEFT JOIN price_history USING(version)
                WHERE day BETWEEN $0 AND $1 AND ($2 IS NULL OR source=$2) AND ($3 IS NULL OR provider=$3)
                AND ($4 IS NULL OR model=$4) AND ($5 IS NULL OR coalesce(group_id,'')=$5)
                """,cancel,args))total+=Unpack<RequestCount>(r[0]).Count;
            return new(start,end,page,sessions.Length>25,selected.Values.ToArray(),Math.Max(0,total-assigned));
        }
    }
}
