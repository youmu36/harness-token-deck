using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;
using ZstdSharp;

namespace Deck.Sources;

internal record Boundary(string Path, string Identity, long Length, long Modified, string? Tail = null);
internal sealed class Cursor
{
    public string? Identity { get; set; }
    public long Modified { get; set; }
    public long Position { get; set; }
    public long ObservedLength { get; set; } = -1;
    public bool DiscardLine { get; set; }
    public bool Unchanged(Boundary file) => Identity == file.Identity && Modified == file.Modified && ObservedLength == file.Length;
    public string? Tail { get; set; }
    public Parser Parser { get; set; } = new();
    public List<long> Quarantine { get; set; } = [];
    public long RetryAfter { get; set; }
    public long Overflow { get; set; }
    public long OverflowEnd { get; set; }
    public long OverflowNext { get; set; }
    public List<long> Pending { get; set; } = [];
}
internal record Batch(Cursor Cursor, List<Usage> Items, bool More, int Invalid,long Bytes=0);

internal static class Reader
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Info info);
    [StructLayout(LayoutKind.Sequential)]
    struct Info { public uint Attributes, CreatedLo, CreatedHi, AccessLo, AccessHi, WriteLo, WriteHi, Volume, SizeHi, SizeLo, Links, IndexHi, IndexLo; }
    static string Identity(FileStream stream)
    {
        if (!GetFileInformationByHandle(stream.SafeFileHandle, out var i)) throw new IOException();
        return $"{i.Volume}:{i.IndexHi}:{i.IndexLo}:{i.CreatedHi}:{i.CreatedLo}";
    }
    static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    internal static List<string> Roots(string source,string root)
    {
        if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
        List<string> dirs=[root];
        if(source=="Codex" && new DirectoryInfo(root).Name.Equals("sessions",StringComparison.OrdinalIgnoreCase) && Directory.GetParent(root) is {} parent)
        {
            var archive=Path.Combine(parent.FullName,"archived_sessions");
            if(Directory.Exists(archive) && !File.GetAttributes(archive).HasFlag(FileAttributes.ReparsePoint))dirs.Add(archive);
        }
        return dirs;
    }
    internal static bool Accepts(string source,string path)=>path.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase)
        || source=="DeepSeek Harness" && path.EndsWith(".jsonl.zstd",StringComparison.OrdinalIgnoreCase);

    internal static Boundary Freeze(string path)
    {
        using var f=Open(path);
        return new(path,Identity(f),f.Length,File.GetLastWriteTimeUtc(path).Ticks);
    }
    public static List<Boundary> Discover(string source, string root, CancellationToken cancel)
    {
        var files=Enumerate(source,root,cancel).ToList();
        files.Sort((a,b)=>b.Modified.CompareTo(a.Modified));
        return files;
    }
    internal static IEnumerable<Boundary> Enumerate(string source,string root,CancellationToken cancel)
    {
        var dirs=Roots(source,root);
        if(source=="Zcode")
        {
            yield return Zcode.Freeze(Directory.Exists(root)?Path.Combine(root,"db.sqlite"):root);
            yield break;
        }
        var opt=new EnumerationOptions { AttributesToSkip=FileAttributes.ReparsePoint, RecurseSubdirectories=true, IgnoreInaccessible=false, MaxRecursionDepth=32 };
        foreach(var dir in dirs)
        foreach(var path in Directory.EnumerateFiles(dir,"*.jsonl*",opt))
        {
            cancel.ThrowIfCancellationRequested();
            if(Accepts(source,path))yield return Freeze(path);
        }
    }
    public static Batch Read(string source, Boundary file, Cursor c, CancellationToken cancel, long? now = null)
    {
        if (source == "Zcode") return Zcode.Read(file, c, cancel, now);
        if (File.GetAttributes(file.Path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
        using var f = Open(file.Path);
        if (Identity(f) != file.Identity || f.Length < file.Length) throw new IOException();
        bool compressed = file.Path.EndsWith(".zstd", StringComparison.OrdinalIgnoreCase);
        if (file.Identity != c.Identity || !compressed && (c.Position > file.Length || c.ObservedLength>file.Length) ||
            c.Modified != file.Modified && (compressed || c.Position==file.Length || c.ObservedLength==file.Length))
            c = new() { Identity = file.Identity };
        if (c.Unchanged(file)) return new(c, [], false, 0);
        c.ObservedLength = -1;
        c.Modified = file.Modified;
        using var bounded = new LimitedStream(f, file.Length);
        var initial=c.Position;
        if(!compressed){f.Position=initial;bounded.Remaining-=initial;}
        List<Usage> events = [];
        int bad=0;
        var limit=initial+16777216;
        bool Consume(ReadOnlyMemory<byte> data,long end,bool complete,bool overflow)
        {
            if(!complete && source!="DeepSeek Harness")return false;
            var was=bad;
            if(c.DiscardLine)c.DiscardLine=false;
            else if(overflow)bad++;
            else if(!data.IsEmpty)
            {
                try
                {
                    using var doc=JsonDocument.Parse(data);
                    if(c.Parser.Parse(source,doc.RootElement) is Usage item)
                    {
                        if(item.Tokens.Valid && item.At is >0 and <253402214400000)events.Add(item);
                        else bad++;
                    }
                }
                catch(Exception e) when(e is JsonException or InvalidDataException or OverflowException)
                {bad++;if(e is JsonException)c.Parser.Model=null;}
            }
            if(complete || was==bad)c.Position=end;
            return complete && (events.Count>=500 || end>=limit);
        }
        var more=ReadLines(bounded,compressed,initial,Consume,cancel,limit+8388608,end=>{
            c.Position=end;
            if(!c.DiscardLine)bad++;
            c.DiscardLine=true;
        });
        if(!more)c.ObservedLength=file.Length;
        if (f.Length < file.Length || f.Length == file.Length && File.GetLastWriteTimeUtc(file.Path).Ticks != file.Modified) throw new IOException();
        return new(c, events, more, bad, file.Length-bounded.Remaining-(compressed?0:initial));
    }
    // The callback consumes a borrowed slice before the next read. Only split records need a copy.
    internal static bool ReadLines(LimitedStream bounded,bool compressed,long start,
        Func<ReadOnlyMemory<byte>,long,bool,bool,bool> consume,CancellationToken cancel,
        long until=long.MaxValue,Action<long>? truncated=null)
    {
        const int max=8*1024*1024;
        using var decoder=compressed?new DecompressionStream(bounded,leaveOpen:true):null;
        Stream input=decoder??(Stream)bounded;
        using var rented=System.Buffers.MemoryPool<byte>.Shared.Rent(65536);
        var buffer=rented.Memory[..65536];
        for(long skip=compressed?start:0;skip>0;)
        {
            cancel.ThrowIfCancellationRequested();
            int count=input.Read(buffer.Span[..(int)Math.Min(skip,buffer.Length)]);
            if(count==0)throw new IOException();
            skip-=count;
        }
        using var line=new MemoryStream();
        bool overflow=false;
        bool Finish(ReadOnlyMemory<byte> part,long end,bool complete)
        {
            if(line.Length+part.Length>max)overflow=true;
            if(overflow)part=default;
            else if(line.Length!=0)
            {
                line.Write(part.Span);
                part=line.GetBuffer().AsMemory(0,(int)line.Length);
            }
            if(part.Span.StartsWith("\uFEFF"u8))part=part[3..];
            bool stop=consume(part,end,complete,overflow);
            line.SetLength(0);overflow=false;
            return stop;
        }
        long pos=start;
        while(true)
        {
            cancel.ThrowIfCancellationRequested();
            var count=input.Read(buffer.Span);
            if(count==0)break;
            var remaining=buffer[..count];
            while(!remaining.IsEmpty)
            {
                int index=remaining.Span.IndexOf((byte)10);
                if(index<0)
                {
                    if(line.Length+remaining.Length>max)overflow=true;
                    if(!overflow)line.Write(remaining.Span);
                    pos+=remaining.Length;
                    break;
                }
                pos+=index+1;
                if(Finish(remaining[..index],pos,true))return true;
                remaining=remaining[(index+1)..];
            }
            if(pos>until){truncated?.Invoke(pos);return true;}
        }
        if(line.Length!=0 || overflow)Finish(default,pos,false);
        return false;
    }
    internal sealed class LimitedStream(Stream source, long size) : Stream
    {
        public long Remaining = size;
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = source.Read(buffer, offset, (int)Math.Min(count, Remaining)); Remaining -= n; return n;
        }
        public override int Read(Span<byte> buffer)
        {
            int n=source.Read(buffer[..(int)Math.Min(buffer.Length,Remaining)]);
            Remaining-=n;
            return n;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length { get; } = size;
        public override long Position { get => Length - Remaining; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long n, SeekOrigin o) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int offset, int count) => throw new NotSupportedException();
    }
}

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
