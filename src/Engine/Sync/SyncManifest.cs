namespace Deck;

public sealed record SyncObject(string Name,string ItemId,long Size);
public sealed record SyncPage(SyncObject[] Items,string? Continuation);
public sealed record PartRef(string Path,int Bytes,long Revision,string WalletId,string Month,string? Segment=null)
{
    internal string Slot=>Segment==null?Month:Month+"-"+Segment;
}
public sealed record SyncManifest(int Schema,string Space,string Device,string Lineage,long Sequence,string CommitId,
    string? Parent,long GeneratedAt,string Alias,PartRef[] Files,CloudWallet[] Wallets,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    PricingIndex? Pricing=null);
public interface ISyncStore
{
    Task<SyncPage> ListAsync(string folder,string? cursor,CancellationToken cancel);
    Task<byte[]> ReadAsync(string path,CancellationToken cancel);
    Task CreateAsync(string path,byte[] content,CancellationToken cancel);
}
public sealed record SyncResult(int Uploaded,int Downloaded,int Skipped,int Conflicts,int Pending,long LastSuccess,string? Issue);
public sealed class SyncCollisionException():IOException("同步对象已存在");
public sealed record SyncConflict(string WalletId,string Field,SharedValue[] Options,decimal? Common,string Reason);
public sealed record SharedResult(SharedValue? Value,SyncConflict? Conflict);
