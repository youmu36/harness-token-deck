using System.Text.Json;
using static Deck.Sources.BoundedLineReader;
using static Deck.Sources.FileDiscovery;
namespace Deck.Sources;

internal static class Reader
{
    public static Boundary Freeze(string path) => FileDiscovery.Freeze(path);
    public static List<Boundary> Discover(string source,string root,CancellationToken cancel) =>
        FileDiscovery.Discover(source,root,cancel);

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
}
