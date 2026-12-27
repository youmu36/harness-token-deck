using Deck;
using System.Collections.Concurrent;

sealed class MemorySyncStore : ISyncStore
{
    internal readonly ConcurrentDictionary<string,byte[]> Files=new();
    internal Action<string>? Before,After,BeforeRead;
    internal int Pages;
    internal int Reads;
    internal int Writes;
    internal bool Reverse;
    public Task<SyncPage> ListAsync(string folder,string? cursor,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        Pages++;
        var rows=Files.Where(p=>p.Key.StartsWith(folder+"/",StringComparison.Ordinal))
            .OrderBy(p=>p.Key,StringComparer.Ordinal)
            .Select(p=>new SyncObject(p.Key[(folder.Length+1)..],p.Key,p.Value.Length)).ToArray();
        if(Reverse)Array.Reverse(rows);
        var offset=cursor==null?0:int.Parse(cursor);
        return Task.FromResult(new SyncPage(rows.Skip(offset).Take(2).ToArray(),offset+2<rows.Length?(offset+2).ToString():null));
    }
    public Task<byte[]> ReadAsync(string path,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        Reads++;
        BeforeRead?.Invoke(path);
        return Task.FromResult(Files.TryGetValue(path,out var bytes)?bytes.ToArray():throw new FileNotFoundException());
    }
    public Task CreateAsync(string path,byte[] content,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        Before?.Invoke(path);
        if(!Files.TryAdd(path,content.ToArray()))throw new SyncCollisionException();
        Writes++;
        After?.Invoke(path);
        return Task.CompletedTask;
    }
}
