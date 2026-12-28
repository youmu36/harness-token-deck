using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using System.Collections.Generic;
using System.Net.Http;

namespace Deck;

internal partial class Shell
{
    readonly record struct QueryArgs(JsonElement Value)
    {
        public T Read<T>(string? key=null) =>
            (key==null?Value:Value.GetProperty(key)).Deserialize<T>(Ledger.Json)!;
        public string Str(string key)=>Read<string>(key)??throw new InvalidDataException("字段不能为空");
        public string? Opt(string key)=>Value.TryGetProperty(key,out var value)?value.GetString():null;
    }
    static readonly Dictionary<string,Func<Shell,QueryArgs,CancellationToken,object?>> ReadRoutes =
        new(StringComparer.Ordinal)
        {
            ["navigation"] = static (host,a,cancel) => host.ledger.Navigation(cancel,a.Opt("page")),
            ["state"] = static (host,a,cancel) => host.ledger.ReadState(host.clock.State,host.installed!=null,host.CustomHome),
            ["balanceWarnings"] = static (host,_,_) => host.ledger.BalanceWarnings(),
            ["balanceCards"] = static (host,a,cancel) => host.ledger.BalanceCards(cancel),
            ["monitor"] = static (host,a,cancel) => host.ledger.ReadMonitor(a.Str("source"),a.Opt("session"),cancel),
            ["usage"] = static (host,a,cancel) => host.ledger.Usage(a.Str("source"),a.Read<bool>("rolling"),a.Opt("session"),a.Read<bool>("hours"),cancel,a.Read<bool>("withSpeed")),
            ["modelsReport"] = static (host,a,cancel) => host.ledger.ModelsReport(a.Read<Filter>(),a.Read<bool>("velocity"),a.Read<Tokens?>("load"),cancel),
            ["candidates"] = static (host,a,cancel) => host.ledger.Candidates(a.Read<Filter>(),a.Read<bool>("standard"),cancel),
            ["accountEvidence"] = static (host,a,cancel) => host.ledger.AccountEvidence(a.Read<Filter>(),cancel),
            ["details"] = static (host,a,cancel) => host.ledger.Details(a.Read<Filter>(),cancel),
            ["usageSessions"] = static (host,a,cancel) => host.ledger.UsageSessions(a.Str("source"),a.Read<bool>("rolling"),a.Read<int>("page"),cancel),
            ["sessionCosts"] = static (host,a,cancel) => host.ledger.SessionCosts(a.Read<Filter>(),cancel),
            ["stats"] = static (host,a,cancel) => host.ledger.Stats(a.Read<Filter>(),cancel),
            ["actualCharges"] = static (host,a,cancel) => host.ledger.ActualCharges(a.Read<Filter>(),cancel),
            ["suggestions"] = static (host,a,cancel) => host.ledger.Suggestions(a.Str("source"),cancel),
            ["routes"] = static (host,a,cancel) => host.ledger.Routes(a.Str("name")),
            ["catalog"] = static (host,a,cancel) => host.ledger.Catalog(cancel,a.Opt("provider"),a.Opt("group")),
            ["groupEditor"] = static (host,a,cancel) => host.ledger.GroupEditor(a.Opt("version"),cancel),
            ["supplierAccounts"] = static (host,a,cancel) => host.ledger.SupplierAccounts(a.Opt("provider"),cancel),
            ["scanLocalModels"] = static (host,_,cancel) => host.ledger.ScanLocalModels(cancel),
            ["modelChanges"] = static (host,a,cancel) => host.ledger.ModelChanges(cancel,a.Opt("page")=="analysis"),
            ["comparisons"] = static (host,a,cancel) => host.ledger.Comparisons(a.Str("provider"),a.Read<int>("page"),cancel),
            ["pendingFunds"] = static (host,a,cancel) => host.ledger.PendingFunds(a.Str("provider"),a.Read<int>("page"),cancel),
            ["observations"] = static (host,a,cancel) => host.ledger.Observations(a.Str("provider"),a.Read<int>("page"),cancel),
            ["actuals"] = static (host,a,cancel) => host.ledger.Reconciliations(a.Str("provider"),a.Read<int>("page"),cancel),
            ["statementDates"] = static (host,a,cancel) => host.ledger.StatementDates(a.Str("provider"),a.Read<bool>("remote"),a.Read<bool>("monthly"),cancel,a.Opt("periodId")),
            ["statement"] = static (host,a,cancel) => host.ledger.StatementPage(a.Str("provider"),a.Str("day"),a.Read<bool>("remote"),a.Read<int>("page"),cancel,a.Opt("periodId")),
            ["diary"] = static (host,a,cancel) => host.ledger.DiaryMonth(a.Str("provider"),a.Str("month"),a.Read<bool>("remote"),cancel,a.Opt("periodId")),
            ["syncStatus"] = static (host,_,_) => host.CloudState(),
            ["syncWallets"] = static (host,a,_) => host.ledger.CloudOptions(a.Str("provider")),
            ["deviceUsage"] = static (host,a,cancel) => host.ledger.DeviceUsage(a.Read<DeviceUsageFilter>(),cancel),
            ["pricingSources"] = static (host,_,_) => host.ledger.PricingSources(),
            ["deviceSummary"] = static (host,a,cancel) => host.DeviceReport(a,cancel),
            ["walletSnapshot"] = static (host,a,cancel) => host.ledger.Snapshot(a.Str("providerId"),cancel),
            ["receiptRows"] = static (host,a,_) => host.ledger.ReceiptRows(a.Str("id"),a.Read<int>("page")),
            ["receiptStatus"] = static (host,a,_) => host.ledger.RecentStatus(a.Str("provider")),
            ["coverageEntries"] = static (host,a,cancel) => host.ledger.CoverageEntries(a.Str("providerId"),a.Str("supplementId"),a.Read<int>("page"),cancel),
            ["supplements"] = static (host,a,_) => host.ledger.Supplements(a.Str("providerId"),a.Read<int>("page")),
            ["wallets"] = static (host,a,cancel) => host.ledger.WalletPage(a.Opt("provider"),cancel),
            ["receipts"] = static (host,a,cancel) => host.ledger.Receipts(a.Str("provider"),a.Read<int>("page"),cancel),
            ["movements"] = static (host,a,cancel) => host.ledger.Movements(a.Str("id"),a.Read<int>("page"),cancel),
            ["branches"] = static (host,a,cancel) => host.ledger.Branches(a.Str("source")),
        };

    object? ReadDispatch(string method,JsonElement args,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        return ReadRoutes[method](this,new(args),cancel);
    }
}
