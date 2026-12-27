using static Deck.Rules;
namespace Deck;

public record Publication(long Revision,string[] Days,bool Pending,bool Official,long Through);
public sealed partial class Ledger
{
    readonly object publishing=new();
    long? lastSummary;
    volatile bool summaryBacklog;
    public event Action<Publication>? Published;
    public long CatalogRevision {get;private set;}
    void Dirty(string day,string source,string model,string provider,string version,int history)
        =>Run("INSERT OR REPLACE INTO dirty(day,source,model,provider,version,history) VALUES($0,$1,$2,$3,$4,$5)",day,source,model,provider,version,history);
    const string Dims="day=$0 AND source=$1 AND model=$2 AND provider=$3 AND version=$4 AND history=$5";
    void Stage(object?[] key,string retained)
    {
        Run("DELETE FROM staged WHERE "+Dims,key);
        var total=new Totals();
        foreach(var r in StreamRows("SELECT hour,data FROM buckets WHERE "+Dims,default,key))
        {
            var part=Unpack<Totals>(r[1]);
            total.Merge(part);
            if((long)r[0]!>=0 && string.CompareOrdinal((string)key[0]!,retained)>=0)
                Run("INSERT INTO staged VALUES($0,$1,$2,$3,$4,$5,$6,$7)",[..key,r[0],r[1]]);
        }
        // A tombstone removes an empty dimension after repricing.
        Run("INSERT INTO staged VALUES($0,$1,$2,$3,$4,$5,-1,$6)",[..key,total.Count==0?null:Pack(total)]);
        Run("DELETE FROM dirty WHERE "+Dims,key);
    }
    void StageAdjustments(string day)
    {
        Run("DELETE FROM published_adjustment WHERE day=$0",day);
        foreach(var row in StreamRows("SELECT provider,data FROM movements WHERE day=$0",default,day))
        {
            var m=Unpack<Movement>(row[1]);
            if(m.Kind!="本地消费校准")continue;
            var value=One("SELECT amount FROM published_adjustment WHERE day=$0 AND provider=$1",day,m.Provider);
            Run("INSERT OR REPLACE INTO published_adjustment VALUES($0,$1,$2)",day,m.Provider,
                Pack((value==null?0:Unpack<decimal>(value))-m.Amount));
        }
    }
    public bool HasPending {get{lock(gate)return One("SELECT 1 FROM dirty UNION ALL SELECT 1 FROM staged UNION ALL SELECT 1 FROM speed_dirty UNION ALL SELECT 1 FROM staged_sessions LIMIT 1")!=null;}}
    public Publication Summarize(CancellationToken cancel=default,bool complete=true,bool background=false)
    {
        if(background && !System.Threading.Monitor.TryEnter(publishing))return new(0,[],true,false,0);
        if(!background)System.Threading.Monitor.Enter(publishing);
        try
        {
            var budget=System.Diagnostics.Stopwatch.StartNew();
            string today,retained;
            lock(gate){today=DayAgo(0);retained=DayAgo(30);}
            Publication result=new(0,[],false,false,0);
            long upper;
            lock(gate)upper=(long?)One("SELECT max(id) FROM dirty")??0;
            bool more;
            do
            {
                more=false;
                cancel.ThrowIfCancellationRequested();
                Write(()=>
                {
                    // Each dimension contains at most 24 hours plus a compressed predecessor.
                    var keys=Rows("SELECT day,source,model,provider,version,history FROM dirty WHERE id<=$0 ORDER BY id LIMIT 8",upper);
                    foreach(var key in keys){cancel.ThrowIfCancellationRequested();Stage(key,retained);}
                    if(keys.Count==8){more=true;return;}
                    var speeds=Rows("SELECT session FROM speed_dirty WHERE due<=$0 OR day<$1 LIMIT 100",Now,today);
                    foreach(var item in speeds){cancel.ThrowIfCancellationRequested();StageSpeed((string)item[0]!);}
                    if(speeds.Count==100){more=true;return;}
                    // New revisions stay queued. Never publish half of a transfer.
                    if(One("SELECT 1 FROM dirty LIMIT 1")!=null){result=result with {Pending=true};return;}
                    var days=Rows("""
                        SELECT day FROM staged UNION SELECT day FROM speed_stage
                        UNION SELECT day FROM speed_daily WHERE session IN (SELECT session FROM staged_sessions)
                        UNION SELECT day FROM progress WHERE day<$0 AND official=0 AND $1
                        """,today,complete).Select(r=>(string)r[0]!).ToArray();
                    if(days.Length==0){result=result with {Pending=HasPending};return;}
                    var revision=(long?)One("SELECT max(revision) FROM progress")??0;
                    var through=Now;
                    SyncPublication(today,complete);
                    Run("""
                        DELETE FROM published WHERE (day,source,model,provider,version,history) IN
                            (SELECT day,source,model,provider,version,history FROM staged WHERE hour=-1);
                        INSERT INTO published SELECT * FROM staged WHERE data IS NOT NULL;
                        DELETE FROM speed_daily WHERE session IN (SELECT session FROM staged_sessions);
                        INSERT INTO speed_daily SELECT * FROM speed_stage;
                        DELETE FROM staged;DELETE FROM staged_sessions;DELETE FROM speed_stage;
                        """);
                    foreach(var day in days)
                    {
                        cancel.ThrowIfCancellationRequested();
                        StageAdjustments(day);
                        Run("INSERT OR REPLACE INTO progress VALUES($0,$1,$2,$3)",day,revision+1,through,complete && string.CompareOrdinal(day,today)<0);
                    }
                    result=new(revision+1,days,HasPending,complete,through);
                });
                if(more && background && budget.ElapsedMilliseconds>=125)
                {
                    summaryBacklog=true;
                    return result with {Pending=true};
                }
                if(more)Thread.Yield();
            }while(more);
            lock(gate)summaryBacklog=One("SELECT 1 FROM dirty LIMIT 1")!=null;
            if(result.Days.Length>0)Published?.Invoke(result);
            return result;
        }
        finally{System.Threading.Monitor.Exit(publishing);}
    }
}
