namespace Deck;

public record Binding(string Id,string Provider,string Kind,string Address,string? User,string Currency,
    Reading? Last=null,string State="待查询",bool Stale=false,RemotePeriod? Period=null,string? KeyGroup=null,
    long? DetailSince=null,string? DetailState=null,int Failures=0,string? LastFailure=null,bool NeedsLogin=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    int LoginFailures=0,bool Paused=false,string? LoginProfile=null);
public record RemotePeriod(long From,decimal Opening,decimal? Debit,decimal Receipts=0,decimal Rounding=0);
public record Reading(long At,decimal Balance,decimal? Used=null,decimal? Scale=null,long? AccountId=null,decimal? Recharged=null);
public record Evidence(string Id,string Provider,string Binding,long From,long At,string Day,decimal Balance,decimal? Debit,decimal? Net,string? Kind=null,
    decimal? BalanceDelta=null,decimal? LocalEstimate=null,decimal? Candidate=null,string? Proof=null,decimal? Original=null,long Revision=0,
    long? ObservedAt=null,decimal? VerifiedAmount=null,bool PaymentUnknown=false,bool? SuspectedOtherDevice=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    PaymentDefault? Payment=null);
public record PaymentDefault(decimal Rate,string Currency);
public record Marker(string Kind, decimal Credit=0,decimal? Paid=null,string? Unit=null,string? Link=null,string? Note=null);
public record Funds(Evidence Observation, Marker? Mark);
public sealed record LoginOrigin(string Kind,string Address);
public record BalanceInfo(decimal Amount,string Source,Binding? Remote,int Pending,int SmallCount=0,decimal SmallTotal=0,string? WebSite=null,LoginOrigin? PreviousSite=null);
public record Reconciliation(string Id,string Provider,long From,long Until,decimal Actual,decimal? Estimate,long Missing,string Day,decimal Refund=0);

public record SiteRatio(string Group,decimal Factor,long? Id=null);
public record SiteToken(long Id,string Alias,string Mask,string Group);
