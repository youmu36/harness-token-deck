using Microsoft.Data.Sqlite;
using System.Text.Json;
namespace Deck.Sources;

internal static class Zcode
{
    static readonly string[] TimingFields=["started_at","first_token_at","duration_ms","time_to_first_token_ms"];
    internal static SqliteConnection Open(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2 }.ToString());
        db.Open(); return db;
    }
    public static Boundary Freeze(string path)
    {
        using var db = Open(path);
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT rowid,id FROM model_usage ORDER BY rowid DESC LIMIT 1";
        using var r = cmd.ExecuteReader();
        return r.Read() ? new(path, path, r.GetInt64(0), 0, r.GetString(1)) : new(path, path, 0, 0);
    }
    // The first model scan skips completed history. Keep the ids of in-flight rows and any
    // requests completed between activation and this first scan. The regular reader checks start times.
    internal static Cursor InitialCursor(Boundary file,long since,CancellationToken cancel)
    {
        var c=new Cursor{Position=file.Length,Tail=file.Tail};
        using var db=Open(file.Path);
        using var cmd=db.CreateCommand();
        cmd.CommandText="""
            SELECT rowid FROM model_usage WHERE rowid<=$end
            AND (completed_at IS NULL OR completed_at>=$since OR status='running') ORDER BY rowid LIMIT 2001
            """;
        cmd.Parameters.AddWithValue("$end",file.Length);
        cmd.Parameters.AddWithValue("$since",since);
        using var rows=cmd.ExecuteReader();
        while(rows.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if(c.Pending.Count<2000)c.Pending.Add(rows.GetInt64(0));
            else c.Overflow=rows.GetInt64(0);
        }
        return c;
    }
    public static Batch Read(Boundary file, Cursor c, CancellationToken cancel, long? now = null)
    {
        using var db = Open(file.Path); using var tx = db.BeginTransaction(deferred: true);
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        string? Key(long id) { cmd.CommandText = $"SELECT id FROM model_usage WHERE rowid={id}"; return cmd.ExecuteScalar() as string; }
        if (Key(file.Length) != file.Tail) throw new IOException();
        if (c.Position > file.Length || c.Position > 0 && Key(c.Position) != c.Tail) c = new();
        List<Usage> items = []; int invalid = 0;
        var retry = c.Pending.Take(250).ToArray(); c.Pending.RemoveRange(0, retry.Length);
        var stamp=now??DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if(stamp>=c.RetryAfter && c.Quarantine.Count>0)
        {
            int take=Math.Min(c.Quarantine.Count,100);
            retry=[..retry,..c.Quarantine.Take(take)];
            c.Quarantine.RemoveRange(0,take);
            c.RetryAfter=stamp+60000;
        }
        if(c.Overflow>0)
        {
            // Rotate through the overflow region without growing the in-memory pending list.
            if(c.OverflowEnd==0) c.OverflowEnd=c.Position;
            cmd.CommandText=$"SELECT rowid FROM model_usage WHERE rowid>={c.Overflow} AND rowid<={c.OverflowEnd} ORDER BY rowid LIMIT 250";
            using var extra=cmd.ExecuteReader(); var ids=new List<long>();
            while(extra.Read()) ids.Add(extra.GetInt64(0));
            if(ids.Count<250 || ids[^1]==c.OverflowEnd)
            {
                c.Overflow=c.OverflowNext;c.OverflowNext=0;c.OverflowEnd=0;
            }
            else c.Overflow=ids[^1]+1;
            retry=retry.Concat(ids).Distinct().ToArray();
        }
        var pending = retry.Length == 0 ? "0" : string.Join(',', retry);
        cmd.CommandText = $"SELECT rowid AS rid,* FROM model_usage WHERE rowid IN ({pending}) OR (rowid>{c.Position} AND rowid<={file.Length}) ORDER BY rowid LIMIT {500 + retry.Length}";
        using var r = cmd.ExecuteReader();
        var names = Enumerable.Range(0, r.FieldCount).Select(r.GetName).ToHashSet();
        long? N(string name) => !names.Contains(name) || r[name] is DBNull ? null : r[name] is long n && n >= 0 ? n : throw new InvalidDataException();
        long? Timing(string name) => names.Contains(name) && r[name] is long n && n is >=0 and <253402214400000 ? n : null;
        while (r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            var row = (long)r["rid"];
            if (row > c.Position) { c.Position = row; c.Tail = r.GetString(r.GetOrdinal("id")); }
            if (r["completed_at"] is DBNull || r["status"] as string == "running")
            {
                if (c.Pending.Count<2000) { if(!c.Pending.Contains(row)) c.Pending.Add(row); }
                else if(c.Overflow==0) c.Overflow=row;
                else if(row<c.Overflow || c.OverflowEnd>0 && row>c.OverflowEnd)
                    c.OverflowNext=c.OverflowNext==0?row:Math.Min(c.OverflowNext,row);
                continue;
            }
            try
            {
                if (r["status"] as string is not ("completed" or "cancelled" or "error")) throw new InvalidDataException();
                using var doc = JsonDocument.Parse(r["raw_usage_json"] as string ?? "{}"); var j = doc.RootElement;
                Rules.Require(j.IsObject());
                var input = j.Number("inputTokens") ?? N("input_tokens") ?? 0;
                var output = j.Number("outputTokens") ?? N("output_tokens") ?? 0;
                var read = j.Number("cacheReadTokens") ?? N("cache_read_input_tokens");
                var write = j.Number("cacheWriteTokens") ?? N("cache_creation_input_tokens");
                var model = Rules.Name(r["model_id"] as string); var session = Rules.Name(r["session_id"] as string);
                var total = j.Number("totalTokens");
                var messages = j.Text("format") == "messages" || model.Contains("claude", StringComparison.OrdinalIgnoreCase) || j.Get("cacheCreation").IsObject();
                long expanded = checked(input + (read ?? 0) + (write ?? 0));
                if (total != null)
                {
                    if (total == checked(expanded+output)) input=expanded;
                    else Rules.Require(total==checked(input+output));
                }
                else if (messages || checked((read ?? 0)+(write ?? 0))>input) input=expanded;
                var at = N("completed_at") ?? throw new InvalidDataException();
                var first=Timing("first_token_at");var started=Timing("started_at");
                var elapsed=Timing("duration_ms");var wait=Timing("time_to_first_token_ms");
                bool timed=TimingFields.Any(k=>names.Contains(k)&&r[k] is not DBNull);
                long? ms=names.Contains("first_token_at") && r["first_token_at"] is not DBNull
                    ? first>0 && first<at && !(first<started)?at-first:null
                    : elapsed>wait && !(elapsed>at-started)?elapsed-wait:null;
                if(timed && (!(ms>0) || ms>at-started || started==0 || started>at ||
                    names.Contains("started_at") && r["started_at"] is not DBNull && started==null))ms=0;
                string? tag=j.Provider();
                if(names.Contains("provider_id") && r["provider_id"] is not DBNull)
                {
                    var native=ProviderId.Clean(r["provider_id"].ToString());
                    tag=tag==null || native==tag?native:ProviderId.Invalid;
                }
                var tokens = new Tokens(input, read, write, output);
                Rules.Require(tokens.Valid && at is > 0 and < 253402214400000);
                items.Add(new(Fields.Id(session, Rules.Name(r["logical_request_id"] as string), N("attempt_index")), session, model, at, tokens,
                    ms, Started: started>0 && started<=at?started:null) { ProviderTag=tag,Credential=j.Reference(tag) });
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or OverflowException)
            {
                invalid++;
                if (c.Quarantine.Count==2000) c.Quarantine.RemoveAt(0);
                if (!c.Quarantine.Contains(row)) c.Quarantine.Add(row);
                if (c.RetryAfter<=stamp) c.RetryAfter=stamp+60000;
            }
        }
        return new(c, items, c.Position < file.Length || c.Pending.Count != 0 || c.Overflow!=0, invalid);
    }
}
