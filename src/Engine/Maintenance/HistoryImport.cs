using static Deck.Rules;
using Deck.Sources;
using Microsoft.Data.Sqlite;

namespace Deck;

public sealed partial class Ledger
{
    const string ImportKey="draft:import";
    readonly object importGate = new();

    public record ImportPlan(string Id, int Files, long Since, long? From, long Until, int Index=0, int Count=0, string? Version=null);
    sealed record LegacyJob(ImportPlan Plan,Source Source,List<Boundary> Files,Cursor Cursor);
    sealed record ImportJob(ImportPlan Plan,Source Source,Cursor Cursor);
    void SaveBoundaries(string job,List<Boundary> files,CancellationToken cancel=default,int start=0)
    {
        using var insert=Cmd("INSERT INTO import_files VALUES($0,$1,$2)",job,0,"");
        insert.Prepare();
        for(int i=start;i<files.Count;i++)
        {
            cancel.ThrowIfCancellationRequested();
            insert.Parameters[1].Value=i;
            insert.Parameters[2].Value=Pack(files[i]);
            insert.ExecuteNonQuery();
        }
    }
    ImportJob? ImportDraft()=>One("SELECT v FROM config WHERE k=$0",ImportKey) is string json?Unpack<ImportJob>(json):null;
    void ClearImportDraft(ImportJob draft)
    {
        Run("DELETE FROM import_files WHERE job=$0",draft.Plan.Id);
        Run("DELETE FROM config WHERE k=$0",ImportKey);
    }
    void RemoveImport(string name)
    {
        if(PendingImport(name) is {} pending)
        {
            Run("DELETE FROM import_files WHERE job=$0",pending.Id);
            Run("DELETE FROM imports WHERE source=$0",name);
        }
    }
    public ImportPlan? PendingImport(string source)
    {
        lock (gate) return One("SELECT data FROM imports WHERE source=$0",source) is string data ? Unpack<ImportJob>(data).Plan : null;
    }
    public ImportPlan Plan(string source, CancellationToken cancel = default, long? from=null, long? until=null)
    {
        var s = Get(source); Require(s.Reviewed, "请先复核来源");
        until ??= s.Since;
        Require(until<=s.Since && (from==null || from>=0 && from<until),"请选择早于来源启用时刻的有效区间");
        var files = Reader.Discover(source, s.Root, cancel);
        var plan=new ImportPlan(Id(),files.Count,s.Since,from,until.Value);
        Write(()=>
        {
            Require(Get(source) is {Reviewed:true} current && current.Root==s.Root && current.Since==s.Since,"来源状态已变化");
            if(ImportDraft() is {} old)ClearImportDraft(old);
            SaveBoundaries(plan.Id,files,cancel);
            Put(ImportKey,new ImportJob(plan,s,new()));
        });
        return plan;
    }
    public void DiscardImport(string id)=>Write(()=>
    {
        if(ImportDraft() is {} draft && draft.Plan.Id==id)ClearImportDraft(draft);
    });
    public int Import(string id, string? version = null, CancellationToken cancel = default)
    {
        Require(System.Threading.Monitor.TryEnter(importGate),"正在补采");
        try
        {
            ImportJob job;
            lock (gate)
            {
                var preview=ImportDraft();
                if(preview!=null && preview.Plan.Id==id)
                {
                    if(version!=null) CurrentEdition(version);
                    job=preview with { Plan=preview.Plan with {Version=version} };
                }
                else
                    job=Rows("SELECT data FROM imports").Select(r=>Unpack<ImportJob>(r[0])).FirstOrDefault(x=>x.Plan.Id==id)
                        ?? throw new InvalidDataException("补采预览已过期");
                if(job.Plan.Version!=null) ActiveEdition(job.Plan.Version);
                Require(Get(job.Source.Name) is {Reviewed:true} current && current.Root==job.Source.Root && current.Since==job.Source.Since,"来源状态已变化");
                Write(()=>
                {
                    if(preview?.Plan.Id==id)
                    {
                        RemoveImport(job.Source.Name);
                        Run("DELETE FROM config WHERE k=$0",ImportKey);
                    }
                    Run("INSERT OR REPLACE INTO imports VALUES($0,$1)",job.Source.Name,Pack(job));
                });
            }
            var plan=job.Plan;
            while(plan.Index<plan.Files)
            {
                cancel.ThrowIfCancellationRequested();
                Boundary file;
                lock(gate)file=One("SELECT data FROM import_files WHERE job=$0 AND position=$1",id,plan.Index) is string data?
                    Unpack<Boundary>(data):throw new InvalidDataException("补采边界已失效");
                var pos=job.Cursor.Position;
                var batch=Reader.Read(job.Source.Name,file,job.Cursor,cancel,Now);
                batch.Items.RemoveAll(u=>u.At<plan.From || u.At>=plan.Until);
                var next=!batch.More || batch.Cursor.Position==pos || job.Source.Name=="Zcode" && batch.Cursor.Position>=file.Length;
                Commit(job.Source,file.Path,batch,true,plan.Version,added=>
                {
                    if(next)Run("DELETE FROM import_files WHERE job=$0 AND position=$1",id,plan.Index);
                    plan=plan with { Index=plan.Index+(next?1:0),Count=plan.Count+added };
                    job=job with { Plan=plan,Cursor=next?new():batch.Cursor };
                    Run("UPDATE imports SET data=$0 WHERE source=$1",Pack(job),job.Source.Name);
                });
            }
            Write(()=>Run("DELETE FROM imports WHERE source=$0",job.Source.Name));
            return plan.Count;
        }
        finally { System.Threading.Monitor.Exit(importGate); }
    }
}
