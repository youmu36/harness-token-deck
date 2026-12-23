using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    // Session evidence remains additive after the original facts have aged out.
    void SpeedContribution(Fact f,int sign,Contributions? batch=null)
    {
        var u=f.U;
        string session;
        if(f.Branch==null)session="history:"+Pack(new[]{f.Source,u.Session});
        else if(batch?.Branch==f.Branch)session=batch.Session!;
        else
        {
            session=(string)One("SELECT session FROM branches WHERE id=$0",f.Branch)!;
            if(batch!=null){batch.Branch=f.Branch;batch.Session=session;}
        }
        var start=u.Started is long first && first>=0 && first<=u.At?first:u.At;
        var day=start==u.At?f.Day:Day(start,OffsetAt(start,f.Offset));
        var group="";
        if(f.Version!=null)
        {
            if(batch?.Version==f.Version)group=batch.Group!;
            else
            {
                group=(string)One("SELECT group_id FROM price_history WHERE version=$0",f.Version)!;
                if(batch!=null){batch.Version=f.Version;batch.Group=group;}
            }
        }
        var ms=u.Duration??u.EstimateMs??((u.OutputEnd??u.At)-start);
        bool rough=u.Duration==null && (u.EstimateMs==60000 || u.EstimateMs==null && ms<1000);
        if(rough)ms=60000;
        bool valid=ms>=100 && u.Tokens.Output>0;
        AddSpeed(session,f.Source,u.Model,f.Provider??"",group,start,day,u.At,valid?sign*u.Tokens.Output:0,
            valid?sign*ms:0,valid && u.Duration==null?sign:0,valid && rough?sign:0,!valid && u.Tokens.Output>0?sign:0);
    }
    void AddSpeed(params object?[] args)
    {
        Run("""
            INSERT INTO speed_input VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12)
            ON CONFLICT(session,source,model,provider,group_id) DO UPDATE SET day=CASE WHEN excluded.first<first THEN excluded.day ELSE day END,
            first=min(first,excluded.first),last=max(last,excluded.last),output=output+excluded.output,ms=ms+excluded.ms,
            estimated=estimated+excluded.estimated,rough=rough+excluded.rough,missing=missing+excluded.missing
            """,args);
        Run("""
            INSERT INTO speed_dirty VALUES($0,$1+600000,$2)
            ON CONFLICT(session) DO UPDATE SET due=max(due,excluded.due),day=min(day,excluded.day)
            """,args[0],args[7],args[6]);
    }
    void MergeSpeeds(string session,string retired)
    {
        foreach(var row in Rows("SELECT * FROM speed_input WHERE session=$0",retired))
        {
            row[0]=session;
            AddSpeed(row);
        }
        Run("DELETE FROM speed_input WHERE session=$0; INSERT OR REPLACE INTO speed_dirty VALUES($0,0,'')",retired);
    }
    void StageSpeed(string session)
    {
        Run("""
            DELETE FROM speed_stage WHERE session=$0;
            INSERT OR IGNORE INTO staged_sessions VALUES($0);
            INSERT INTO speed_stage SELECT session,source,model,provider,group_id,first,
                (SELECT day FROM speed_input WHERE session=$0 ORDER BY first LIMIT 1),last,output,ms,estimated,rough,missing
                FROM speed_input WHERE session=$0 AND (ms>0 OR missing>0);
            DELETE FROM speed_dirty WHERE session=$0
            """,session);
    }
}
