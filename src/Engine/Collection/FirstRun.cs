using Deck.Sources;
using System.Text.Json;
using ZstdSharp;
using static Deck.Rules;
namespace Deck;

public sealed partial class Ledger
{
    void DiscoverModel(string name)
    {
        if(Run("""
            INSERT OR IGNORE INTO models VALUES($0,coalesce((SELECT name FROM categories WHERE name=$1),'待分组'),NULL)
            """,name,Group(name))>0){CatalogRevision++;PricingChanged();}
    }

    // Only the normal first launch opts in. Never re-enable a paused or restored source.
    public void LocateFirstRun(string profile,Func<string,string?> environment)
    {
        if(!Fresh)return;
        foreach(var name in Rules.Sources)
        {
            if(Get(name).Reviewed || Locations.Locate(name,profile,environment) is not string root)continue;
            try
            {
                Configure(name,root,true,false,true);
                Write(()=>Put("first-models:"+name,Get(name).Since));
            }
            catch(Exception ex) when(ex is InvalidDataException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { }
        }
    }

    // The scheduler already froze the source. Reuse those boundaries, never parse historical token usage.
    void SeedModels(Source s,List<Boundary> files,CancellationToken cancel)
    {
        string key="first-models:"+s.Name;
        lock(gate)if(One("SELECT v FROM config WHERE k=$0",key) is not string data || Unpack<long>(data)!=s.Since)return;
        var now=Now;
        var from=ModelScanStart(now);
        var since=DateTimeOffset.FromUnixTimeMilliseconds(s.Since).UtcTicks;
        HashSet<string> names=[];
        var edge=s.Name=="Zcode" && files.Count!=0?Zcode.InitialCursor(files[^1],s.Since,cancel):null;
        CollectModelNames(s,files,from,now,names,cancel);
        Write(()=>
        {
            if(Get(s.Name).Since!=s.Since || Get(s.Name).Root!=s.Root)return;
            foreach(var name in names)DiscoverModel(name);
            if(edge!=null)Run("INSERT OR REPLACE INTO checkpoints VALUES($0,$1,$2)",s.Name,s.Root,Pack(edge));
            // An append invalidates the stamp. The ordinary parser can then restore session context.
            if(s.Name!="Zcode")foreach(var f in files.Where(f=>f.Modified<since))
            {
                cancel.ThrowIfCancellationRequested();
                StoreStamp(s.Name,f.Path,new(f.Identity,f.Modified,f.Length));
            }
            Run("DELETE FROM config WHERE k=$0",key);
        });
    }
    long ModelScanStart(long now)
    {
        var offset=Settings.Offset;
        return Midnight(Day(now-6*86400000L,offset),offset);
    }

    public sealed record LocalModels(string[] Names,string[] Sources,int Skipped);

    // Independent of the collector's watcher, file stamps and checkpoints.
    public LocalModels ScanLocalModels(CancellationToken cancel=default)
    {
        var sources=All.Where(s=>s.Reviewed && !s.Paused && s.Root.Length>0).ToArray();
        var now=Now;
        var from=ModelScanStart(now);
        HashSet<string> names=[];
        int skipped=0;
        foreach(var s in sources)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                skipped+=CollectModelNames(s,FileDiscovery.Enumerate(s.Name,s.Root,cancel),from,now,names,cancel);
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            { skipped++; }
        }
        return new(names.Order(StringComparer.Ordinal).ToArray(),sources.Select(s=>s.Name).ToArray(),skipped);
    }

    public void AddLocalModels(string[] models,string? category)=>Write(()=>
    {
        Require(models is {Length:>0},"请选择模型");
        if(category!=null)Require(One("SELECT 1 FROM categories WHERE name=$0",category)!=null,"分组已改变，请重新选择");
        foreach(var model in models)
        {
            var name=ModelId(model);
            if(category==null)DiscoverModel(name);
            else if(Run("INSERT OR IGNORE INTO models VALUES($0,$1,NULL)",name,category)>0){CatalogRevision++;PricingChanged();}
        }
    });

    static int CollectModelNames(Source s,IEnumerable<Boundary> files,long from,long now,HashSet<string> names,CancellationToken cancel)
    {
        var cutoff=DateTimeOffset.FromUnixTimeMilliseconds(from).UtcTicks;
        int skipped=0;
        foreach(var file in files)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                if(s.Name=="Zcode")
                {
                    using var db=Zcode.Open(file.Path);
                    using var cmd=db.CreateCommand();
                    cmd.CommandText="SELECT DISTINCT model_id FROM model_usage WHERE rowid<=$end AND completed_at BETWEEN $from AND $until AND status<>'running'";
                    cmd.Parameters.AddWithValue("$end",file.Length);
                    cmd.Parameters.AddWithValue("$from",from);cmd.Parameters.AddWithValue("$until",now);
                    using var rows=cmd.ExecuteReader();
                    while(rows.Read())
                    {
                        cancel.ThrowIfCancellationRequested();
                        if(rows[0] is string model && model.Length is >0 and <=256 && !model.Any(char.IsControl) && !string.IsNullOrWhiteSpace(model))
                            names.Add(ModelId(model));
                    }
                }
                else if(file.Modified>=cutoff)ReadNames(s.Name,file,from,now,names,cancel);
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or ZstdException) { skipped++; }
        }
        return skipped;
    }
    static void ReadNames(string source,Boundary file,long from,long now,HashSet<string> names,CancellationToken cancel)
    {
        if(File.GetAttributes(file.Path).HasFlag(FileAttributes.ReparsePoint))return;
        using var stream=new FileStream(file.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var bounded=new BoundedLineReader.LimitedStream(stream,file.Length);
        void Inspect(ReadOnlyMemory<byte> data)
        {
            try
            {
                var field=source switch{"Codex"=>"turn_context"u8,"WorkBuddy"=>"requestModelId"u8,_=>"\"model\""u8};
                if(data.Span.IndexOf(field)<0 && (source!="WorkBuddy" || data.Span.IndexOf("\"model\""u8)<0))return;
                using var doc=JsonDocument.Parse(data);
                var j=doc.RootElement;
                var d=j.Get("data");
                var model=source switch
                {
                    "Claude Code" when j.Text("type")=="assistant"=>j.Get("message").Text("model"),
                    "Codex" when j.Text("type")=="turn_context"=>j.Get("payload").Text("model"),
                    "WorkBuddy"=>j.Text("requestModelId")??j.Get("providerData").Text("requestModelId")??j.Text("model"),
                    "DeepSeek Harness"=>d.Get("message").Get("source").Text("model")??d.Get("message").Text("model")
                        ??d.Get("header").Get("config").Text("model")??d.Text("model")??d.Get("config").Text("model"),
                    _=>null
                };
                if(model is null or "<synthetic>" or "synthetic" or "local")return;
                var at=j.Time(source=="DeepSeek Harness"?"time":"timestamp");
                if(at>=from && at<=now)names.Add(ModelId(model));
            }
            catch(Exception ex) when(ex is InvalidDataException or JsonException) { }
        }
        BoundedLineReader.ReadLines(bounded,file.Path.EndsWith(".zstd",StringComparison.OrdinalIgnoreCase),0,
            (data,_,_,overflow)=>{if(!overflow && !data.IsEmpty)Inspect(data);return false;},cancel);
    }
}
