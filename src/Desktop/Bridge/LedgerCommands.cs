using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using System.Collections.Generic;
using System.Net.Http;

namespace Deck;

internal partial class Shell
{
    object? Dispatch(string? method, JsonElement args,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        T Read<T>(string? k = null) => (k == null ? args : args.GetProperty(k)).Deserialize<T>(Ledger.Json)!;
        string Str(string k) => Read<string>(k) ?? throw new InvalidDataException("字段不能为空");
        string? Opt(string k) => args.TryGetProperty(k, out var x) ? x.GetString() : null;
        switch (method)
        {
            case "balanceProvider": ledger.SelectBalanceProvider(Str("source"),Opt("provider"));break;
            case "summarize":return ledger.Summarize(ending.Token,!ledger.All.Any(s=>s.Reviewed && !s.Paused && s.Behind));
            case "compare": return ledger.Compare(Str("id"),Str("model"),Read<Tokens>("tokens"));
            case "locate":
                return Sources.Locations.Locate(Str("name"),Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),Environment.GetEnvironmentVariable);
            case "confirmReference":ledger.ConfirmReference(Str("name"),Str("tag"),Read<long>("number"),Str("group"));break;
            case "clearRoute":ledger.BindRoute(Str("name"),Str("tag"),null,Str("expected"));break;
            case "automatic":ledger.Automatic(Str("name"),Read<bool>("enabled"));break;
            case "profile":ledger.Profile(Str("provider"),Str("name"));break;
            case "changeState":
                foreach(var file in ledger.ChangeState(Str("provider"),Opt("group"),Str("state"))) File.Delete(KeyPath(file));
                break;
            case "clearKey":
                if(ledger.SetGroupKey(Str("group"),null) is string key) File.Delete(KeyPath(key));
                break;
            case "pauseFactor":ledger.PauseFactor(Str("provider"),Str("groupId"));break;
            case "clearFactor":ledger.ClearFactor(Str("provider"),Str("group"));break;
            case "unbind":
                Rules.Require(!loggingIn,"请先完成或取消登录");
                var remote=ledger.Remote(Str("provider"));
                ledger.Unbind(Str("provider"));
                if(remote is {KeyGroup:null})File.Delete(KeyPath(remote.Id));
                break;
            case "previewAction":return ledger.PreviewAction(Read<CloudAction>());
            case "previewSupplier":return ledger.PreviewSupplier(Read<SupplierEdit>());
            case "storeReceipts":return ledger.SaveReceiptEvidence(Str("id"),Read<long>("revision"),Read<bool>("complete"));
            case "discardSyncPreview":ledger.DiscardSyncPreview(Str("previewId"));return true;
            case "syncPreviewBalance":return ledger.PreviewSharedBalance(Str("provider"),Str("through"),Read<decimal>("target"));
            case "syncPreviewPricing":return ledger.PreviewPricing(Read<PricingSource>());
            case "syncPreviewRestore":return ledger.PreviewRestore(Str("walletId"),Str("name"));
            case "syncPreviewLink":return ledger.PreviewLink(Str("provider"),Str("alias"),Opt("walletId"),Read<bool>("replica"),modern:true,
                opening:args.TryGetProperty("opening",out _)?Read<BookOpening>("opening"):new("zero"));
            case "editLocalHistory":ledger.SetLocalHistory(Str("provider"),Str("period"),Read<long>("revision"),Read<LocalHistory>("values"));break;
            case "decideCheck":ledger.DecideCheck(Read<CheckChoice>());break;
            case "addLocalEntry":ledger.AddLocalEntry(Str("provider"),Str("period"),Str("axis"),Read<decimal>("amount"),Opt("orderNumber"));break;
            case "receiptPreview":return ledger.PreviewReceipts(Str("id"),Read<long>("revision"));
            case "receiptCurrency":return ledger.ReviewCurrency(Str("id"),Read<long>("revision"),Str("unit"),Read<int>("page"));
            case "receiptDecide":return ledger.ReviewReceipts(Str("id"),Read<long>("revision"),Read<ReceiptDecision[]>("decisions"),Read<int>("page"));
            case "receiptDiscard":ledger.DiscardReceipts(Str("id"));break;
            case "reviewRecent":ledger.ReviewRecent(Str("provider"));break;
            case "paymentRate":ledger.SetPaymentRate(Str("provider"),Str("period"),Read<long>("revision"),Read<decimal>("rate"),Str("currency"));break;
            case "previewUpgrade":return ledger.PreviewUpgrade(Read<UpgradeInput>());
            case "previewDowngrade":return ledger.PreviewDowngrade(Str("providerId"),Read<long>("expectedRevision"),Read<decimal?>("opening"));
            case "confirmCoverage":ledger.ConfirmCoverage(Str("providerId"),Str("supplementId"),Str("evidenceId"),Read<decimal>("amount"),Read<long>("expectedRevision"));break;
            case "previewSupplement":return ledger.PreviewSupplement(Read<SupplementInput>());
            case "confirmWallet":return CommitWallet(Read<ConfirmInput>());
            case "discardWalletPreview":DiscardWallet(Str("previewId"));break;
            case "calibrate":return ledger.Calibrate(Str("provider"),Read<Calibration>("expected"),Read<decimal?>("target"),Read<bool>("confirm"));
            case "correction":return ledger.Correct(Str("provider"),Str("field"),Read<decimal>("expected"),Read<decimal>("target"),Read<bool>("linked"),Read<decimal>("expectedBalance"),Read<bool>("confirm"),Opt("note"));
            case "smallReceipts":return ledger.SmallReceipts(Str("provider"));
            case "dismissSmall":ledger.DismissSmall(Str("provider"),Read<string[]>("ids"));break;
            case "markDetail":return ledger.MarkDetail(Str("id"));
            case "annotate":ledger.Annotate(Str("id"),Read<Marker>("mark"),Read<decimal>("amount"),Read<long>("expected"));break;
            case "split":
                var remainder=Read<decimal>("total")-Read<decimal>("part");
                Rules.Require(remainder>=0,"金额超过可标注净额");return remainder;
            case "actual":return ledger.Reconcile(Str("provider"),Read<long>("from"),Read<long>("until"),Read<decimal>("actual"),Read<bool>("confirm"));
            case "actualBatch":return ledger.ImportActuals(Str("provider"),Read<ActualInput[]>("records"),Read<bool>("confirm"));
            case "refund":ledger.Refund(Str("id"),Read<decimal>("expected"),Read<decimal>("amount"));break;
            case "settings":
                var p = Read<Preferences>(); var before = ledger.Settings;
                Rules.Require(p.Interval is >= 1 and <= 5 && p.Offset is >= -720 and <= 840);
                if (before.Startup != p.Startup) Startup(p.Startup);
                ledger.Save(p); break;
            case "source": ledger.Configure(Str("name"),Str("root"),Read<bool>("visible"),Read<bool>("paused"),Read<bool>("review")); break;
            case "manualGroups":
            case "assignSession":
            {
                var source=Str("source");
                var previous=ledger.Get(source).Version;
                string? target;
                if(method=="manualGroups")
                {
                    ledger.ManualGroups(source,Read<string[]>("groups"));
                    target=ledger.Get(source).Version;
                    if(previous==target)break;
                }
                else
                {
                    var group=Opt("group");
                    ledger.AssignSession(source,Str("session"),group);
                    target=group==null?previous:ledger.GroupVersion(group);
                }
                if(target!=null)
                {
                    var selected=ledger.Version(target);
                    _=factors.Check(selected.Provider,selected.Group);
                }
                break;
            }
            case "switch":
                var version=Opt("version");
                ledger.Switch(Str("source"),version);
                if(version!=null)
                {
                    var edition=ledger.Version(version);
                    _=factors.Check(edition.Provider,edition.Group);
                }
                break;
            case "category": ledger.Category(Opt("old"),Opt("name"),args.TryGetProperty("order", out var order) ? order.GetInt32() : null); break;
            case "quotes": return ledger.BatchQuotes(Str("text"),Read<bool>("confirm"),Opt("category"),Read<bool>("legacyOrder"));
            case "addLocalModels": ledger.AddLocalModels(Read<string[]>("models"),Opt("category"));break;
            case "model": ledger.Model(Str("name"),Str("category"),Read<Quote?>("quote")); break;
            case "create": ledger.Create(Read<Provider>("provider"),Read<decimal?>("opening"),Read<decimal>("credit"),Read<decimal>("spent")); break;
            case "fund": ledger.Fund(Str("id"),Str("provider"),Read<decimal>("credit"),Read<decimal>("gift"),Read<decimal?>("paid"),Opt("unit"),Opt("note"),Read<long?>("expected")); break;
            case "adjustment":
                var expected = Read<decimal>("expected"); var balance = Read<decimal>("balance");
                return new { expected, balance, delta = balance - expected };
            case "adjust": ledger.Adjust(Str("provider"),Read<decimal>("expected"),Read<decimal>("balance")); break;
            case "createGroups":
                return ledger.CreateGroups(Str("provider"),Read<GroupDraft[]>("groups"),Read<Dictionary<string,Quote>>("overrides"));
            case "publish":
                var published=ledger.Publish(Str("provider"),Str("group"),Read<decimal>("factor"),Read<string[]>("models"),Opt("groupId"),Read<Dictionary<string,Quote>>("overrides"),Opt("expected"));
                return new {published.GroupId};
            case "preview": return ledger.Preview(Read<Scope>());
            case "pendingPreview":return ledger.PendingPreview();
            case "discardPreview":ledger.DiscardPreview(Str("id"));break;
            case "discardImport":ledger.DiscardImport(Str("id"));break;
            case "confirm": return ledger.Confirm(Str("id"));
            case "pending": return ledger.PendingImport(Str("source"));
            case "plan": return ledger.Plan(Str("source"),ending.Token,Read<long?>("from"),Read<long?>("until"));
            default: throw new InvalidDataException("未知操作");
        }
        return true;
    }
}
