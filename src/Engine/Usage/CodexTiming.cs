using Deck.Sources;
using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    // Older builds could time just the final item, assume a minute or reject a long
    // resumed request. Only the source can distinguish these cases from interruptions.
    // Recheck only retained sessions, once, under the reviewed source roots.
    const string CodexTimingKey="codex-request-timing-v2";
    IEnumerable<Boundary> CheckCodexTiming(Source source,IEnumerable<Boundary> observed,CancellationToken cancel)
    {
        Dictionary<string,string> candidates;
        lock(gate)
        {
            if(One("SELECT 1 FROM config WHERE k=$0",CodexTimingKey)!=null)return observed;
            candidates=StreamRows("""
                SELECT path,json_extract(data,'$.identity') FROM checkpoints
                WHERE source='Codex' AND json_extract(data,'$.parser.session') IN (
                    SELECT DISTINCT b.raw FROM facts f JOIN branches b ON b.id=f.branch
                    WHERE f.source='Codex' AND f.day>=$0 AND
                        (json_extract(f.data,'$.u.duration') IS NOT NULL OR json_extract(f.data,'$.u.estimateMs') IS NOT NULL)
                )
                """,cancel,DayAgo(7)).Where(r=>r[1]!=null).ToDictionary(r=>(string)r[0]!,r=>(string)r[1]!);
        }
        return Inspect();

        IEnumerable<Boundary> Inspect()
        {
            foreach(var file in observed)
            {
                yield return file;
                if(!candidates.TryGetValue(file.Path,out var identity) || identity!=file.Identity)continue;
                // Independent cursor. Never re-ingest, change the live checkpoint or charge a wallet.
                var cursor=new Cursor();
                while(true)
                {
                    cancel.ThrowIfCancellationRequested();
                    if(Get("Codex") is not {Reviewed:true,Paused:false} current || current.Root!=source.Root)throw new InvalidDataException("来源状态已变化");
                    var position=cursor.Position;
                    var batch=Reader.Read("Codex",file,cursor,cancel);
                    var items=batch.Items.Where(u=>u.Turn!=null && u.Tokens.Output>0 &&
                        (u.HasToolCall || u.Started==null || u.EstimateMs!=null ||
                         (u.OutputEnd??u.At)-u.Started is <1000 or >=60000)).ToList();
                    if(items.Count>0)RepairCodexBatch(source,items,cancel);
                    cursor=batch.Cursor;
                    if(!batch.More || cursor.Position<=position)break;
                }
            }
            Write(()=>Put(CodexTimingKey,true));
        }
    }

    void RepairCodexBatch(Source source,List<Usage> items,CancellationToken cancel)
    {
        Write(()=>
        {
            var current=Get("Codex");
            Require(current.Reviewed && !current.Paused && current.Root==source.Root && current.Since==source.Since);
            var batch=new Contributions();
            var cutoff=DayAgo(7);
            bool changed=false;
            foreach(var u in items)
            {
                cancel.ThrowIfCancellationRequested();
                var side=u.Response==null?"snapshot":"response";
                var row=Rows($"""
                    SELECT f.id,f.data FROM codex_pairs p JOIN facts f ON f.id=p.fact
                    WHERE p.{side}=$0 AND f.source='Codex' AND f.at=$1 AND f.branch IS NOT NULL
                    """,u.Response??u.Key,u.At).SingleOrDefault();
                if(row==null)continue;
                var f=Unpack<Fact>(row[1]);
                var old=f.U;
                if(old.Response!=u.Response || old.Key!=u.Key || old.Session!=u.Session || old.Turn!=u.Turn ||
                    old.Started!=u.Started || old.OutputEnd!=null && old.OutputEnd!=u.OutputEnd || old.Tokens!=u.Tokens ||
                    ModelId(old.Model)!=ModelId(u.Model) || string.CompareOrdinal(f.Day,cutoff)<0)continue;
                var measured=EstimateTiming("Codex",u,f.Branch);
                var updated=old with {Duration=measured.Duration,EstimateMs=measured.EstimateMs,OutputEnd=measured.OutputEnd};
                if(updated==old)continue;
                var corrected=f with {U=updated};
                var bucket=HourBucket(f,batch);
                if(bucket.Speed==null)continue;
                void Adjust(Usage value,int sign)
                {
                    var output=value.Tokens.Output;
                    bucket.Speed.Add(output,value.Duration,value.Started,value.At,sign,value.EstimateMs,value.OutputEnd);
                    bucket.AddTiming(output,value.Duration,sign);
                    if(f.Amount!=null)bucket.Priced?.AddTiming(output,value.Duration,sign);
                }
                Adjust(old,-1);
                Adjust(updated,1);
                SpeedContribution(f,-1,batch);
                SpeedContribution(corrected,1,batch);
                var data=Pack(corrected);
                Run("UPDATE facts SET data=$0 WHERE id=$1",data,row[0]);
                Run("UPDATE reprice_members SET original=$0 WHERE id=$1 AND original=$2",data,row[0],row[1]);
                changed=true;
            }
            FlushBatch(batch);
            if(!changed)return;
            Put("Codex",current with {Revision=current.Revision+1});
            ReleaseMonitor("Codex");
            summaryBacklog=true;
        });
    }
}
