using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Deck.Rules;

namespace Deck;

public sealed record SyncSettings(string Alias,bool Models=false,bool Unassigned=false,bool Startup=false,
    bool Periodic=false,bool Remind=false,string Transport="graph",string Environment="test",bool MatchAccounts=false,int IntervalHours=8,
    bool DailyUsage=false,bool Pricing=false,bool ReportGroups=false);
public sealed record SyncIdentity(string Space,string Device,string Lineage,long Sequence,string? Head,
    long Scope,SyncSettings Settings,long LastSuccess);
public sealed record SyncLink(string Provider,string WalletId,string PeriodId,string LocalPeriod,string Alias,
    string Mode,string Unit,int Offset,string? AccountRef=null,long? Cutoff=null,bool Backup=false,
    bool? CreditPendingAtLink=null,bool? SpendPendingAtLink=null,bool Modern=false,bool Split=false);
public sealed record SyncLinkPreview(string PreviewId,long ExpiresAt,SyncLink Link,long WalletRevision,
    decimal Opening,decimal PastCredit,decimal PastSpent,int Days,bool Existing,string? First,string? Last,bool Replica,bool Matched=false,
    string? NewProvider=null,bool Replacing=false,bool CreditPending=false,bool SpendPending=false,BookAmounts? Local=null,BookTotals? Supplier=null,BookAmounts? Initial=null);
public sealed record SyncPreferences(SyncIdentity? Identity,SyncLink[] Links,int Pending,SyncDevice[] Devices,bool Connected);
public sealed record SyncDevice(string Device,string Lineage,string Alias,long UploadedAt,bool Retired=false,string? Through=null);
public sealed record SyncExclusion(string Device,string Lineage,string Source,string First,string Last);
public sealed record SharedValue(string Id,string Field,decimal Amount,string[] Parents,string? Through=null,decimal? Target=null);
public sealed record AccountHint(string Site,string Kind,string User);
public sealed record WalletOption(string WalletId,string Alias,string Mode,string Unit,int Offset,bool Matched,bool Modern=false,BookTotals? Totals=null,bool Split=false);
public sealed record CloudWallet(string WalletId,string PeriodId,string Alias,string Mode,string Unit,int Offset,
    string? AccountRef,long Cutoff,long ObservedAt,decimal? Balance,string? Scale,bool CreditPending,bool SpendPending,
    SharedValue[] Values,decimal CoveredCredit=0,decimal CoveredSpend=0,AccountHint? Hint=null);
// Only accounting fields cross devices. Local IDs can contain branch, account or provider identifiers.
public sealed record CloudPosting(string Kind,decimal Amount,decimal Credit,decimal? Paid,string? Unit,long At,
    decimal? Before,decimal? After,decimal? BalanceDelta);
public sealed record DayMoney(string Unit,decimal Credit,decimal Gift,decimal Spent,decimal Pending,decimal Adjustment,
    decimal Correction,long Missing,Dictionary<string,decimal> Paid,decimal? Actual,decimal Refund,
    decimal Unclassified,string Basis,bool Complete,decimal Estimate,bool IncomeComplete=false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] CloudPosting[]? Entries=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] decimal DefaultCredit=0);
public sealed record CloudDay(string WalletId,string PeriodId,string Day,string Stream,long Revision,long Through,
    int Offset,bool Official,bool Deleted,ImmutableArray<UsageNumbers> Rows,DayMoney? Money=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] DayVelocity[]? Speeds=null);
public sealed record MonthPart(int Schema,string Space,string Device,string Lineage,string WalletId,string Month,
    CloudDay[] Days);
public sealed record SyncDirty(long Revision,string WalletId,string Month);

public static class SyncFormat
{
    // V4 distinguishes default payments from confirmed amounts. Unaffected parts stay V3.
    public const int SpaceSchema=1;
    public const int Schema=4;
    public const int MaxPart=2*1024*1024;
    internal static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web)
    {
        WriteIndented=true,NewLine="\n",
        Encoder=System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
        NumberHandling=JsonNumberHandling.AllowReadingFromString|JsonNumberHandling.WriteAsString,
        MaxDepth=24,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,PropertyNameCaseInsensitive=false,
        AllowDuplicateProperties=false,RespectNullableAnnotations=true,RespectRequiredConstructorParameters=true,
        Converters={new SyncDecimal()}
    };
    public static byte[] Encode<T>(T value)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(value,Json);
        Require(bytes.Length is >0 and <=MaxPart,"同步分片超过 2 MiB，请减少共享范围");
        return bytes;
    }
    // A pending acknowledgement may refer to a compact v1 manifest from a previous build.
    internal static bool MatchesManifest(byte[] bytes,SyncManifest expected)
    {
        if(bytes.Length is 0 or >MaxPart)return false;
        if(bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(expected,Json)))return true;
        var compact=new JsonSerializerOptions(Json){WriteIndented=false,Encoder=null};
        return bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(expected,compact));
    }
    public static T Decode<T>(byte[] bytes)
    {
        Require(bytes.Length is >0 and <=MaxPart,"同步分片长度异常");
        try
        {
            if(typeof(T)==typeof(MonthPart) && bytes.AsSpan().StartsWith(ReportCompression.Prefix))
                bytes=ReportCompression.UnpackPart(bytes);
            return JsonSerializer.Deserialize<T>(bytes,Json)??throw new InvalidDataException("同步数据为空");
        }
        catch(Exception ex) when(ex is JsonException or OverflowException or FormatException){throw new InvalidDataException("同步数据不兼容，请检查设备版本");}
    }
    public static bool ValidId(string? value)=>Guid.TryParseExact(value,"N",out var id) && id!=Guid.Empty && id.ToString("N")==value;
    public static bool ValidAlias(string? alias)=>!string.IsNullOrWhiteSpace(alias) && alias.Length<=48 &&
        !alias.Any(char.IsControl) && alias==alias.Trim();
}
