using Deck.Sources;
using static Deck.Rules;

namespace Deck;

public sealed partial class Ledger
{
    // Older builds saved the duration of a text/reasoning item even if the same
    // response also generated a tool call. The fact alone cannot prove that.
    // Recheck only retained sessions, once, under the reviewed source roots.
    const string CodexTimingKey="codex-tool-timing-v1";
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
                    WHERE f.source='Codex' AND f.day>=$0 AND json_extract(f.data,'$.u.duration')>0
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
                    if(batch.Items.Any(u=>u.HasToolCall))RepairCodexBatch(source,batch.Items,cancel);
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
                if(!u.HasToolCall || u.Response==null || u.Duration!=null || u.Started==null ||
                    (u.OutputEnd??u.At)-u.Started<1000 || u.Tokens.Output==0)continue;
                var row=Rows("""
                    SELECT f.id,f.data FROM codex_pairs p JOIN facts f ON f.id=p.fact
                    WHERE p.response=$0 AND f.source='Codex' AND f.at=$1 AND f.branch IS NOT NULL
                    """,u.Response,u.At).SingleOrDefault();
                if(row==null)continue;
                var f=Unpack<Fact>(row[1]);
                var old=f.U;
                if(old.Duration is not >0 || old.Response!=u.Response || old.Session!=u.Session || old.Turn!=u.Turn ||
                    old.Started!=u.Started || old.OutputEnd!=u.OutputEnd || old.Tokens!=u.Tokens ||
                    ModelId(old.Model)!=ModelId(u.Model) || string.CompareOrdinal(f.Day,cutoff)<0)continue;
                var corrected=f with {U=old with {Duration=null}};
                var bucket=HourBucket(f,batch);
                if(bucket.Speed==null)continue;
                bucket.Speed.Add(old.Tokens.Output,old.Duration,old.Started,old.At,-1,old.EstimateMs,old.OutputEnd);
                bucket.Speed.Add(old.Tokens.Output,null,old.Started,old.At,1,null,old.OutputEnd);
                if(old.Duration>=100)
                {
                    bucket.Timed-=old.Tokens.Output;bucket.Duration-=old.Duration.Value;bucket.Samples--;
                }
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
