namespace Deck;

public sealed record BindingProposal(Binding Binding,string? ExpectedFile,string Previous);
public sealed record WalletCandidate(string CandidateId,string ProviderId,long Revision,string Site,string Kind,
    string Unit,decimal Balance,long ObservedAt,bool Renew,long ExpiresAt,decimal? Used,string? MaskedAccount=null);
public sealed record HistoryInput(string Choice,decimal? Value=null,string? EvidenceSetId=null);
public sealed record UpgradeInput(string ProviderId,long ExpectedRevision,string CandidateId,HistoryInput Credit,HistoryInput Spend);
public sealed record SupplementInput(string ProviderId,string PeriodId,long ExpectedRevision,string Axis,long CoveredThrough,decimal TargetTotal);
public sealed record ConfirmInput(string PreviewId,string CommandId);
public sealed record WalletCommit(string ProviderId,string PeriodId,long Revision);
public sealed record WalletPreview(string PreviewId,string ProviderId,string Kind,long ExpiresAt,long Cutoff,decimal Before,
    decimal After,decimal BalanceDelta,decimal? Credit=null,decimal? Spend=null,string? Axis=null,string? Outcome=null)
{
    public decimal Delta=>After-Before;
}

internal sealed record Baseline(HistoryInput Credit,HistoryInput Spend,Reading First);
internal sealed record WalletDraft(WalletPreview View,WalletPeriod Original,string? Binding,string? Candidate=null,
    Baseline? Baseline=null,SupplementInput? Supplement=null,string? ReceiptSet=null,string? SharedPeriod=null);
internal sealed record CandidateRecord(WalletCandidate View,BindingProposal Proposal,Reading Reading,string Account);
