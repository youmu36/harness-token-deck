using Deck;
using Deck.Sources;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using ZstdSharp;
using static System.IO.Path;

sealed partial class CheckSuite
{
    void ImportRecovery()
    {
        var resume=Make("resume"); Make("range");
        var rangePath=Combine(files,"r.jsonl");
        string Line(int n,long at)=>JsonSerializer.Serialize(new {sessionId="s",id="w"+n,requestModelId="m",timestamp=at,providerData=new {rawUsage=new {prompt_tokens=30,completion_tokens=20}}});
        File.WriteAllLines(rangePath,Enumerable.Range(0,503).Select(n=>Line(n,1788220800000+n)));
        using(var db=new Ledger(resume,time))
        {
            db.Configure("WorkBuddy",files,true,false,true);
            var p=db.Plan("WorkBuddy",from:1788220800001,until:1788220800502);
            db.Run("CREATE TEMP TRIGGER abort_import BEFORE INSERT ON facts WHEN (SELECT COUNT(*) FROM facts)>=499 BEGIN SELECT RAISE(ABORT,'stop'); END");
            Reject(()=>db.Import(p.Id),"interrupt after first import batch");
            Assert(db.PendingImport("WorkBuddy")?.Count==499,"only committed history checkpoints persist");
            File.AppendAllText(rangePath,Line(900,time.GetUtcNow().ToUnixTimeMilliseconds())+"\n");
        }
        using(var db=new Ledger(resume,time))
        {
            var plan=db.PendingImport("WorkBuddy")!;
            Assert(db.Import(plan.Id)==501 && db.PendingImport("WorkBuddy")==null && db.Branches("WorkBuddy").Length==0,"restart frozen half-open backfill without branches");
            db.Scan();db.Scan();
            Assert(db.Usage("WorkBuddy",false,null,false).Total.Count==1,"live tail retained across import");
        }
        using(var db=new Ledger(Make("unordered"),time))
        {
            db.Configure("Codex",files,true,false,true);
            var at=db.Now;
            time.Step(800);
            foreach(var delta in new[]{800,0,400})
                db.Commit(db.Get("Codex"),delta.ToString(),new(new(),[new("r"+delta,"s","m",at+delta*1000,new(10,3,0,1))],false,0),false,null);
            Assert(db.ReadMonitor("Codex",null).Sessions.Single().Serial==1 && db.Branches("Codex").Single().Serial==1,"late branch merge preserves session number");
            Assert(db.Branches("Codex").Single().First==at && db.Usage("Codex",false,null,false).Total.Count==3,"out-of-order bridge joins both branches");
        }
    }
}
