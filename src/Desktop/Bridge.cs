using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using System.Collections.Generic;
using System.Net.Http;

namespace Deck;

internal partial class Shell
{
    // Only the WebView transport uses strings. Never round-trip money through JS Number.
    sealed class ExactDecimal : System.Text.Json.Serialization.JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetDecimal();
        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
    static readonly JsonSerializerOptions Wire = new(Ledger.Json) { Converters = { new ExactDecimal() } };
    readonly HashSet<Task> jobs = [];
    CancellationTokenSource? importing;
    sealed class SharedRead(CancellationTokenSource stop,Task<string> task)
    {
        public readonly CancellationTokenSource Stop=stop;
        public readonly Task<string> Task=task;
        public int Subscribers;
    }
    sealed class Reading(SharedRead work)
    {
        public readonly SharedRead Work=work;
        public int Waiting;
        public bool Superseded;
    }
    readonly Dictionary<string,Reading> queries=[];
    readonly Dictionary<string,SharedRead> inFlight=[];
    void DropRead(string key)
    {
        if(!queries.Remove(key,out var previous))return;
        previous.Superseded=true;
        if(--previous.Work.Subscribers==0 && !previous.Work.Task.IsCompleted)
            previous.Work.Stop.Cancel();
    }
    async Task ReadQuery(int id,string method,JsonElement args,string scope)
    {
        // Separate consumers can share a detached result. Retiring one subscriber never cancels another.
        var key=method+"/"+scope;
        var signature=method+" "+args.GetRawText();
        if(!inFlight.TryGetValue(signature,out var work) || work.Stop.IsCancellationRequested || work.Task.IsCompleted)
        {
            var stop=CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
            var snapshot=args.Clone();
            var task=Task.Run(()=>{
                var value=Dispatch(method,snapshot,stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                return JsonSerializer.Serialize(value,Wire);
            },stop.Token);
            inFlight[signature]=work=new(stop,task);
            jobs.Add(task);
        }
        // Same lane and parameters may have more than one awaiting request id.
        var current=queries.GetValueOrDefault(key);
        if(current?.Work!=work)
        {
            DropRead(key);
            queries[key]=current=new(work);
            work.Subscribers++;
        }
        current.Waiting++;
        var token=work.Stop.Token;
        try
        {
            var json=await work.Task;
            if(current.Superseded){Post(new {id,cancelled=true});return;}
            token.ThrowIfCancellationRequested();
            if(!closing && view?.CoreWebView2 is {} web)
                web.PostWebMessageAsJson("{\"id\":"+id+",\"value\":"+json+"}");
        }
        catch(Exception) when(current.Superseded || token.IsCancellationRequested){Post(new {id,cancelled=true});}
        finally
        {
            if(--current.Waiting==0 && queries.GetValueOrDefault(key)==current)DropRead(key);
            if(inFlight.GetValueOrDefault(signature)==work)inFlight.Remove(signature);
            if(jobs.Remove(work.Task))work.Stop.Dispose();
        }
    }
    record TokenSelection(string Nonce,Ledger.LinkTarget Target,SiteToken[] Tokens,SiteRatio[] Groups);
    TokenSelection? selection;
    long choiceRevision;
    PricePreview? pricePreview;
    CancellationTokenSource? priceRequest;
    async Task<object> ReadModelPrices(string provider,string? address)
    {
        Rules.Require(priceRequest==null,"正在获取模型原价");
        pricePreview=null;
        var account=string.IsNullOrWhiteSpace(address)?ledger.LookupSite(provider):RemoteClient.PublicPrices(address);
        using var request=CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
        priceRequest=request;
        try
        {
            var ct=request.Token;
            var job=Task.Run(async ()=>
            {
                var catalog=await client.ModelPrices(account,ct);
                var plan=ledger.PreviewPrices(account,catalog,ct);
                return plan;
            },ct);
            jobs.Add(job);
            try
            {
                var plan=await job;
                ct.ThrowIfCancellationRequested();
                pricePreview=plan;
                return new {plan.Id,plan.Invalid,plan.Rows};
            }
            finally { jobs.Remove(job); }
        }
        catch(Exception) when(request.IsCancellationRequested){throw new OperationCanceledException(request.Token);}
        catch(HttpRequestException ex) when(account.Id=="public" && ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            throw new InvalidDataException("站点要求登录。请在供应商中绑定账户，清空网址后从该账户读取");
        }
        catch(JsonException)
        {
            throw new InvalidDataException("返回内容不是兼容的模型价格数据，请核对站点地址和接口支持");
        }
        catch(HttpRequestException ex) when(ex.StatusCode==System.Net.HttpStatusCode.NotFound)
        {
            throw new InvalidDataException("站点没有开放模型价格接口，请使用手动报价或批量文本导入");
        }
        catch(Exception ex){throw new InvalidDataException(RemoteClient.Failure(ex));}
        finally {priceRequest=null;}
    }
    void CancelQueries()
    {
        foreach(var key in queries.Keys.ToArray())DropRead(key);
    }
    async void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (closing || e.Source != Origin + "index.html" || e.WebMessageAsJson.Length > 131072) return;
        int id = -1;
        try
        {
            using var msg = JsonDocument.Parse(e.WebMessageAsJson); var m = msg.RootElement;
            id = m.GetProperty("id").GetInt32();
            var method = m.GetProperty("method").GetString(); var a = m.GetProperty("args");
            object? answer;
            switch (method)
            {
                case "painted": ScheduleTrim();answer=true;break;
                case "cancelReads": CancelQueries();answer=true;break;
                case "cancelRead":
                    var lane=a.GetProperty("method").GetString()+"/"+a.GetProperty("scope").GetString();
                    DropRead(lane);
                    answer=true;break;
                case "candidates" or "accountEvidence" or "supplierAccounts" or "supplierAuthorization" or "groupEditor" or "statementDates" or "statement" or "sessionCosts" or "details" or "suggestions" or "routes" or "state" or "balanceCards" or "modelChanges" or "actualCharges" or "navigation" or "wallets" or "catalog" or "branches" or "receipts" or "comparisons" or "monitor" or "modelsReport" or "diary" or "stats" or "usage" or "movements" or "observations" or "pendingFunds" or "actuals":
                    if(hidden){Post(new {id,cancelled=true});return;}
                    await ReadQuery(id,method,a,m.TryGetProperty("scope",out var scope)?scope.GetString()??"":"");
                    return;
                case "modelPrices":
                    if(hidden){Post(new {id,cancelled=true});return;}
                    try { answer=await ReadModelPrices(a.GetProperty("provider").GetString()!,a.GetProperty("address").GetString()); }
                    catch(OperationCanceledException){Post(new { id,cancelled=true });return;}
                    break;
                case "closeModelPrices":
                    pricePreview=null;
                    priceRequest?.Cancel();
                    answer=true;
                    break;
                case "importPrices":
                    var plan=pricePreview;
                    Rules.Require(plan!=null && plan.Id==a.GetProperty("id").GetString(),"报价预览已失效，请重新读取");
                    var selected=a.GetProperty("selection").Deserialize<int[]>()!;
                    Rules.Require(selected is {Length:>0},"请先选择模型");
                    answer=await Work(()=>ledger.ImportPrices(plan!,selected,ending.Token));
                    if(pricePreview==plan)pricePreview=null;
                    break;
                case "ratio":
                {
                    var provider=a.GetProperty("provider").GetString()!;
                    var group=a.GetProperty("group").GetString()!;
                    var link=ledger.Links().SingleOrDefault(l=>l.Provider==provider && l.Group==group);
                    Rules.Require(link?.TokenId!=null && link.GroupId==a.GetProperty("groupId").GetString() &&
                        link.Revision==a.GetProperty("revision").GetString(),"关联已变化，请重新打开倍率设置");
                    await factors.Check(provider,group,true);
                    answer=true;
                    break;
                }
                case "sitePrices":
                {
                    var provider=a.GetProperty("provider").GetString()!;
                    var group=a.GetProperty("groupId").GetString()!;
                    var revision=++choiceRevision;
                    selection=null;
                    var target=ledger.Target(provider,group);
                    var account=ledger.FactorSite(provider);
                    try
                    {
                        var prices=account.Kind==Ledger.WebKind?await WebPricesFor(account,ending.Token):null;
                        var groups=prices?.Groups??await client.Groups(account,ending.Token);
                        var tokens=prices?.Tokens??await client.Tokens(account,groups,ending.Token);
                        Rules.Require(revision==choiceRevision && ledger.Target(provider,group)==target,"绑定已变化，请重新加载");
                        var nonce=Guid.NewGuid().ToString("N");
                        selection=new(nonce,target,tokens,groups);
                        answer=new {groups,tokens,nonce};
                    }
                    catch(Exception ex){if(RemoteClient.Unauthorized(ex))ledger.RevokeIfCurrent(account);throw new InvalidDataException(RemoteClient.Failure(ex));}
                    break;
                }
                case "closeSelection":choiceRevision++;selection=null;answer=true;break;
                case "link":
                {
                    var pick=selection??throw new InvalidDataException("请重新加载密钥");
                    Rules.Require(!a.TryGetProperty("remote",out _) && a.GetProperty("nonce").GetString()==pick.Nonce,"请重新核对密钥");
                    var token=pick.Tokens.Single(t=>t.Id==a.GetProperty("tokenId").GetInt64());
                    var target=pick.Target;
                    var site=ledger.FactorSite(target.Provider);
                    Rules.Require(ledger.Target(target.Provider,target.Group)==target,"关联已变化");
                    var link=new FactorLink(target.Provider,target.Name,target.Account,token.Group,false,TokenId:token.Id,TokenMask:token.Mask);
                    try
                    {
                        var reading=await ReadRatio(site,link,ending.Token);
                        Rules.Require(pick.Groups.SingleOrDefault(x=>x.Group==token.Group)==reading,"分组或倍率已变化，请刷新后确认");
                        Rules.Require(selection==pick,"关联窗口已关闭");
                        ledger.LinkToken(target,token.Id,token.Mask,reading,a.GetProperty("enabled").GetBoolean(),a.GetProperty("sync").GetBoolean());
                        answer=true;selection=null;
                    }
                    catch(Exception ex){if(RemoteClient.Unauthorized(ex))ledger.RevokeIfCurrent(site);throw new InvalidDataException(RemoteClient.Failure(ex));}
                    break;
                }
                case "groupKey":
                    await Task.Yield();
                    answer=Connect(a.GetProperty("provider").GetString()!,"","",null,a.GetProperty("group").GetString());break;
                case "subLogin" or "webLogin" or "newApiLogin":
                    answer=await StartLogin(a.GetProperty("provider").GetString()!,a.GetProperty("host").GetString()!,
                        method=="webLogin",a.GetProperty("request").GetInt32(),method=="newApiLogin");break;
                case "cancelEmailLogin":
                    if(emailRequestId==a.GetProperty("request").GetInt32())emailRequest?.Cancel();
                    answer=true;break;
                case "webLogout":
                    Rules.Require(!loggingIn,"请先完成或取消登录");
                    var owner=a.GetProperty("provider").GetString()!;
                    var before=ledger.WebAccount(owner);
                    ledger.SetWebAccount(owner,before,null);
                    if(before!=null)QueueProfileCleanup(before.Id,"已解除授权，旧档案清理待重试");
                    answer=true;break;
                case "changeState":
                    Rules.Require(!loggingIn,"请先完成或取消登录");
                    var previousWeb=ledger.WebAccount(a.GetProperty("provider").GetString()!);
                    answer=await Work(()=>Dispatch(method,a));
                    if(previousWeb!=null && ledger.WebAccount(previousWeb.Provider)!=previousWeb)QueueProfileCleanup(previousWeb.Id,"已解除授权，旧档案清理待重试");
                    break;
                case "bind":
                    Rules.Require(!loggingIn,"请先完成或取消登录");
                    await Task.Yield();
                    if(a.TryGetProperty("keyGroup",out var reuse) && reuse.GetString() is {Length:>0} keyGroup)
                    {
                        answer=Reuse(a.GetProperty("provider").GetString()!,a.GetProperty("kind").GetString()!,a.GetProperty("host").GetString()!,keyGroup);
                        break;
                    }
                    answer=Connect(a.GetProperty("provider").GetString()!,a.GetProperty("kind").GetString()!,a.GetProperty("host").GetString()!,a.GetProperty("user").GetString());break;
                case "scan": answer = clock.Request(); break;
                case "cancel": importing?.Cancel(); answer = true; break;
                case "pick":
                    if (a.GetProperty("name").GetString() == "Zcode")
                    {
                        var file = new OpenFileDialog { Filter = "Zcode SQLite|*.sqlite;*.db|所有文件|*.*" };
                        answer = file.ShowDialog(this) == true ? file.FileName : null;
                    }
                    else { var folder = new OpenFolderDialog { Title = "选择来源日志目录" }; answer = folder.ShowDialog(this) == true ? folder.FolderName : null; }
                    break;
                case "uninstall":
                    Rules.Require(installed!=null && InstalledUninstaller()==installed,"安装清单或卸载程序不可用");
                    Rules.Require(importing==null && relocation==null,"请等待数据任务完成");
                    if(MessageBox.Show(this,"退出程序并打开卸载向导？默认保留账本和设置。",Title,
                        MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                    {
                        uninstaller=installed;
                        Exit();return;
                    }
                    answer=null;break;
                case "moveDatabase":
                    var location=new OpenFolderDialog {Title="选择数据库文件夹"};
                    if(location.ShowDialog(this)!=true){answer=null;break;}
                    var folderName=ledger.CheckDestination(location.FolderName);
                    if(MessageBox.Show(this,$"将当前账本迁移至 {folderName} 并退出？\n校验通过后移除原数据库文件。下次启动自动使用新位置。",Title,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                    {
                        relocation=folderName;
                        Exit();return;
                    }
                    answer=null;break;
                case "backup":
                    var save = new SaveFileDialog { Filter = "Deck 备份|*.deck", FileName = $"Deck-{DateTime.Now:yyyyMMdd-HHmmss}.deck" };
                    answer = save.ShowDialog(this) == true ? await Work(() => { ledger.Backup(save.FileName); return "备份完成"; }) : null;
                    break;
                case "restore":
                    var open = new OpenFileDialog { Filter = "Deck 备份|*.deck" };
                    var dest = new OpenFolderDialog { Title = "选择父目录，将创建独立的新账本" };
                    if (open.ShowDialog(this) != true || dest.ShowDialog(this) != true) { answer = null; break; }
                    var path = Path.Combine(dest.FolderName, "Deck-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                    answer = await Work(() => { Ledger.Restore(open.FileName, path); return $"已恢复，退出后运行：\"{Environment.ProcessPath}\" --data \"{path}\""; }); break;
                case "import":
                    Rules.Require(importing == null, "正在补采");
                    importing = CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
                    try { answer = await Work(() => ledger.Import(a.GetProperty("id").GetString()!, a.TryGetProperty("target", out var t) ? t.GetString() : null, importing.Token)); }
                    finally { importing.Dispose(); importing = null; }
                    break;
                default: answer = await Work(() => Dispatch(method, a)); break;
            }
            Post(new { id, value = answer });
        }
        catch (Exception error)
        {
            Post(new { id, error = error switch { InvalidDataException ex => ex.Message, OperationCanceledException => "操作已取消，已提交批次保留", _ => "操作失败，请检查输入、同名项或文件权限" } });
        }
    }
    async Task<object?> Work(Func<object?> command)
    {
        var job = Task.Run(command, ending.Token); jobs.Add(job);
        try { return await job; } finally { jobs.Remove(job); }
    }
    object? Dispatch(string? method, JsonElement args,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        T Read<T>(string? k = null) => (k == null ? args : args.GetProperty(k)).Deserialize<T>(Ledger.Json)!;
        string Str(string k) => Read<string>(k) ?? throw new InvalidDataException("字段不能为空");
        string? Opt(string k) => args.TryGetProperty(k, out var x) ? x.GetString() : null;
        switch (method)
        {
            case "navigation":return ledger.Navigation(cancel,Opt("page"));
            case "state": return ledger.ReadState(clock.State,installed!=null,CustomHome);
            case "balanceCards":return ledger.BalanceCards(cancel);
            case "monitor":return ledger.ReadMonitor(Str("source"),Opt("session"),cancel);
            case "balanceProvider": ledger.SelectBalanceProvider(Str("source"),Opt("provider"));break;
            case "usage": return ledger.Usage(Str("source"),Read<bool>("rolling"),Opt("session"),Read<bool>("hours"),cancel,Read<bool>("withSpeed"));
            case "modelsReport":return ledger.ModelsReport(Read<Filter>(),Read<bool>("velocity"),Read<Tokens?>("load"),cancel);
            case "summarize":return ledger.Summarize(ending.Token,!ledger.All.Any(s=>s.Reviewed && !s.Paused && s.Behind));
            case "candidates":return ledger.Candidates(Read<Filter>(),Read<bool>("standard"),cancel);
            case "accountEvidence":return ledger.AccountEvidence(Read<Filter>(),cancel);
            case "details": return ledger.Details(Read<Filter>(),cancel);
            case "sessionCosts":return ledger.SessionCosts(Read<Filter>(),cancel);
            case "stats": return ledger.Stats(Read<Filter>(),cancel);
            case "actualCharges":return ledger.ActualCharges(Read<Filter>(),cancel);
            case "compare": return ledger.Compare(Str("id"),Str("model"),Read<Tokens>("tokens"));
            case "locate":
                return Sources.Locations.Locate(Str("name"),Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),Environment.GetEnvironmentVariable);
            case "suggestions":return ledger.Suggestions(Str("source"),cancel);
            case "routes":return ledger.Routes(Str("name"));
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
            case "catalog": return ledger.Catalog(cancel,Opt("provider"),Opt("group"));
            case "groupEditor":return ledger.GroupEditor(Opt("version"),cancel);
            case "supplierAccounts":return ledger.SupplierAccounts(Opt("provider"),cancel);
            case "supplierAuthorization":return ledger.SupplierAuthorization(Str("provider"),cancel);
            case "modelChanges":return ledger.ModelChanges(cancel,Opt("page")=="analysis");
            case "pauseFactor":ledger.PauseFactor(Str("provider"),Str("groupId"));break;
            case "clearFactor":ledger.ClearFactor(Str("provider"),Str("group"));break;
            case "remote":
                _=balances.Refresh(Str("provider"));break;
            case "unbind":
                Rules.Require(!loggingIn,"请先完成或取消登录");
                var remote=ledger.Remote(Str("provider"));
                if(remote!=null) { ledger.Unbind(remote.Provider); if(remote.KeyGroup==null)File.Delete(KeyPath(remote.Id)); }
                break;
            case "comparisons":return ledger.Comparisons(Str("provider"),Read<int>("page"),cancel);
            case "calibrate":return ledger.Calibrate(Str("provider"),Read<Calibration>("expected"),Read<decimal?>("target"),Read<bool>("confirm"));
            case "correction":return ledger.Correct(Str("provider"),Str("field"),Read<decimal>("expected"),Read<decimal>("target"),Read<bool>("linked"),Read<decimal>("expectedBalance"),Read<bool>("confirm"),Opt("note"));
            case "smallReceipts":return ledger.SmallReceipts(Str("provider"));
            case "dismissSmall":ledger.DismissSmall(Str("provider"),Read<string[]>("ids"));break;
            case "pendingFunds":return ledger.PendingFunds(Str("provider"),Read<int>("page"),cancel);
            case "markDetail":return ledger.MarkDetail(Str("id"));
            case "observations":return ledger.Observations(Str("provider"),Read<int>("page"),cancel);
            case "annotate":ledger.Annotate(Str("id"),Read<Marker>("mark"),Read<decimal>("amount"),Read<long>("expected"));break;
            case "split":
                var remainder=Read<decimal>("total")-Read<decimal>("part");
                Rules.Require(remainder>=0,"金额超过可标注净额");return remainder;
            case "actual":return ledger.Reconcile(Str("provider"),Read<long>("from"),Read<long>("until"),Read<decimal>("actual"),Read<bool>("confirm"));
            case "actuals":return ledger.Reconciliations(Str("provider"),Read<int>("page"),cancel);
            case "actualBatch":return ledger.ImportActuals(Str("provider"),Read<ActualInput[]>("records"),Read<bool>("confirm"));
            case "refund":ledger.Refund(Str("id"),Read<decimal>("expected"),Read<decimal>("amount"));break;
            case "statementDates":return ledger.StatementDates(Str("provider"),Read<bool>("remote"),Read<bool>("monthly"),cancel);
            case "statement":return ledger.StatementPage(Str("provider"),Str("day"),Read<bool>("remote"),Read<int>("page"),cancel);
            case "diary":return ledger.DiaryMonth(Str("provider"),Str("month"),Read<bool>("remote"),cancel);
            case "wallets": return ledger.WalletPage(Opt("provider"),cancel);
            case "receipts":return ledger.Receipts(Str("provider"),Read<int>("page"),cancel);
            case "movements": return ledger.Movements(Str("id"),Read<int>("page"),cancel);
            case "branches": return ledger.Branches(Str("source"));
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
            case "model": ledger.Model(Str("name"),Str("category"),Read<Quote?>("quote")); break;
            case "create": ledger.Create(Read<Provider>("provider"),Read<decimal?>("opening"),Read<decimal>("credit"),Read<decimal>("spent")); break;
            case "fund": ledger.Fund(Str("id"),Str("provider"),Read<decimal>("credit"),Read<decimal>("gift"),Read<decimal?>("paid"),Opt("unit"),Opt("note"),Read<long?>("expected")); break;
            case "adjustment":
                var expected = Read<decimal>("expected"); var balance = Read<decimal>("balance");
                return new { expected, balance, delta = balance - expected };
            case "adjust": ledger.Adjust(Str("provider"),Read<decimal>("expected"),Read<decimal>("balance")); break;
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
