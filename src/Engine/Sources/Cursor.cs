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
