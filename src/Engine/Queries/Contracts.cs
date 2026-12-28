using static Deck.Rules;
namespace Deck;

public record Filter(string? Source = null, string? Provider = null, string? GroupId = null, string? Model = null, string Mode = "7", bool Analysis = false, string? Month = null, bool Hours = false,
    bool IncludeToday=false,int Page=0,string? DetailDay=null,long? Revision=null,string? Topic=null,
    string[]? Categories=null,string? Search=null,string? Sort=null,bool Desc=false,string? Column=null,
    string? WithinProvider=null,string? WithinGroup=null,string? WithinModel=null,bool Overview=false,
    string? Device=null,string? Lineage=null,string? Space=null);
public record BranchInfo(long Id, string Session, long Number, long First, long Last, string Day, string Model, string State, bool Eligible, long Serial, long Started);
public record Report(Totals Total, Dictionary<string, Totals> Models, Dictionary<string, Totals> Hours,
    Dictionary<string, Totals> Periods, Dictionary<string, Totals> Groups, string From, string To)
{
    public long Revision {get;init;}
    public long Through {get;init;}
    public bool Pending {get;init;}
    public bool Incomplete {get;init;}
    public int Page {get;init;}
    public bool More {get;set;}
    public Dictionary<string,List<RankedCost>> Ranking {get;}=[];
    public Dictionary<string,decimal> Adjustments {get;}=[];
    public Dictionary<string,Totals> Providers { get; }=[];
    public Dictionary<string,Charge> Actual { get; }=[];
    public Dictionary<string,Dictionary<string,TrendPoint>> Trends {get;}=[];
    public Dictionary<string,HashSet<string>> MissingByDay {get;}=[];
    public int ModelCount {get;set;}
    public ReportDimensions? Dimensions {get;init;}
}

[System.Text.Json.Serialization.JsonDerivedType(typeof(CostPoint))]
[System.Text.Json.Serialization.JsonDerivedType(typeof(CachePoint))]
public abstract class TrendPoint
{
    [System.Text.Json.Serialization.JsonIgnore]
    public virtual IReadOnlyDictionary<string,decimal> Cost=>System.Collections.Immutable.ImmutableDictionary<string,decimal>.Empty;
    public abstract void Add(Totals row);
}
public sealed class CostPoint:TrendPoint
{
    readonly Dictionary<string,decimal> amounts=[];
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.Never)]
    public override IReadOnlyDictionary<string,decimal> Cost=>amounts;
    public long Unknown {get;private set;}
    public override void Add(Totals row)
    {
        Unknown+=row.Unknown;
        foreach(var (unit,amount) in row.Cost)amounts[unit]=amounts.GetValueOrDefault(unit)+amount;
    }
}
public sealed class CachePoint:TrendPoint
{
    public long Read {get;private set;}
    public long Covered {get;private set;}
    public long Samples {get;private set;}
    public override void Add(Totals row){Read+=row.Read;Covered+=row.Covered;Samples+=row.CacheSamples;}
}

public record RankedCost(string Model,decimal Amount);
public record DetailPage(long Revision,int Page,bool More,Dictionary<string,Totals> Rows,int Matched=0,int Total=0)
{
    // Object property enumeration in JavaScript reorders integer-like model names.
    public IEnumerable<string> Keys=>Rows.Keys;
}
public record Account(Provider Provider, Wallet Wallet, Totals Day, Totals Month, Dictionary<string,decimal> Paid, BalanceInfo Available,decimal Credit,decimal TotalCredit,Charge Today,Charge ThisMonth,
    decimal PendingSpend,decimal PendingReceipt,decimal? PendingRemote)
{
    public decimal PostedSpend=>Wallet.NetSpent-PendingSpend;
    public decimal PostedTotal=>Wallet.TotalSpent-PendingSpend;
}
public record Summary(string Currency, decimal? Balance, decimal? Day, decimal? Month, decimal? Paid, long DayMissing, long MonthMissing,string DaySource,string MonthSource);
public record WalletReport(Account[] Accounts, Summary[] Overview);
