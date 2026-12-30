using static Deck.Rules;

namespace Deck;

internal partial class Shell
{
    object CloudState()
    {
        var state=ledger.SyncStatus();
        var folder=PersonalFolder()!=null;
#if DEBUG
        if(Option("--smoke"))folder=true;
#endif
        return new {state.Connected,state.Identity,state.Pending,state.Devices,state.Links,
            conflicts=ledger.SyncConflicts(),exclusions=ledger.Exclusions(),folder,registered=Guid.TryParse(ClientId,out _),
            busy=syncTask is {IsCompleted:false},jobId=syncJob,issue=syncIssue};
    }
    async Task<object?> CloudCommand(string method,JsonElement args)
    {
        var a=new QueryArgs(args);
        if(method=="syncCancel")
        {
            if(a.Opt("jobId")==syncJob)syncCancellation?.Cancel();
            return true;
        }
        Require(!choosingCloud,"请先完成 OneDrive 登录或断开");
        if(method=="syncStart")
        {
            var pullOnly=args.TryGetProperty("pullOnly",out var pull) && pull.GetBoolean();
            var scope=a.Opt("scope");
            var preview=a.Opt("previewId");
            Require(pullOnly || preview!=null,"请先预览合并范围");
            var jobId=StartSync(pullOnly,selection:scope=="all"?null:scope,preview:preview);
            if(!pullOnly && SyncFormat.ValidId(scope) && args.TryGetProperty("wait",out var wait) && wait.GetBoolean())
            {
                var result=await syncTask!;
                if(result.Issue!=null)throw new InvalidDataException(result.Issue);
                return await Work(()=>ledger.SupplierBook(scope!));
            }
            return new {jobId};
        }
        choosingCloud=true;
        try
        {
            await Task.Yield();
            if(method=="syncDisconnect")
            {
                await StopCloud();
                await Work(()=>
                {
                    ledger.DisconnectSync();
                    if(microsoft!=null){microsoft.Disconnect();microsoft=null;}
                    else
                    {
                        File.Delete(Path.Combine(home,"onedrive.protected"));
                        File.Delete(Path.Combine(home,"onedrive.protected.new"));
                    }
                    return true;
                });
                syncIssue=null;syncTask=null;syncJob=null;
            }
            else if(method=="syncConnect")
            {
                Require(ledger.Identity==null,"请先断开原同步账户");
                var alias=a.Str("alias");
                Require(SyncFormat.ValidAlias(alias),"请填写设备别名，最长 48 字");
                var environment=a.Str("environment");
                var transport=a.Str("transport");
                Require(environment is "test" or "production" && transport is "graph" or "folder");
                var settings=new SyncSettings(alias,Transport:transport,Environment:environment);
                var operation=ConnectCloud(settings,ending.Token);
                jobs.Add(operation);
                try{await operation;}finally{jobs.Remove(operation);}
                syncIssue=null;
            }
            else
            {
                Require(syncTask is not {IsCompleted:false},"请等待本轮同步完成或先取消");
                if(method=="syncAction")
                {
                    StartSync(actionId:a.Str("id"));
                    await syncTask!;
                    return true;
                }
                if(method=="syncManage")
                {
                    StartSync(management:a.Str("previewId"));
                    await syncTask!;
                    return true;
                }
                if(method=="syncReadBook" || method=="syncPlan")
                {
                    var selected=method=="syncReadBook"?a.Str("walletId"):a.Str("scope");
                    StartSync(pullOnly:true,restore:method=="syncReadBook" || SyncFormat.ValidId(selected)?selected:null);
                    await syncTask!;
                    return await Work(()=>method=="syncReadBook"?ledger.SupplierBook(a.Str("walletId")):ledger.PlanMerge(a.Str("scope")));
                }
                if(method=="syncConfirmLink" && ledger.PendingRestore(a.Str("previewId")) is {} wallet)
                {
                    // Stage and validate every publisher before creating a local account or changing its balance.
                    StartSync(pullOnly:true,restore:wallet);
                    await syncTask!;
                }
                await Work(()=>
                {
                    switch(method)
                    {
                        case "syncMigrate":ledger.MigrateBook(a.Str("provider"),a.Str("walletId"),a.Read<long>("revision"));break;
                        case "syncUpgradeBackup":ledger.UpgradeBackup(a.Str("provider"),a.Str("walletId"));break;
                        case "syncImportPricing":ledger.ImportPricing(a.Read<PricingSelection>());break;
                        case "syncSettings":ledger.ChangeSync(a.Read<SyncSettings>());break;
                        case "syncDisable":ledger.DisableSync(a.Str("provider"),a.Str("walletId"),a.Read<bool>("keepBackup"));break;
                        case "syncResolve":ledger.ResolveSync(a.Str("walletId"),a.Str("field"),a.Read<string[]>("parents"),a.Read<decimal>("target"));break;
                        case "syncExclude":ledger.ExcludeUsage(a.Str("device"),a.Str("lineage"),a.Str("source"),a.Str("first"),a.Str("last"),a.Read<bool>("exclude"));break;
                        case "syncRetire":ledger.RetireDevice(a.Str("device"),a.Str("lineage"),a.Str("through"));break;
                        case "syncConfirmBalance":ledger.ConfirmSharedBalance(a.Str("previewId"),a.Str("commandId"));break;
                        case "syncConfirmLink":ledger.ConfirmLink(a.Str("previewId"),a.Str("commandId"),!args.TryGetProperty("subscribe",out var subscribe) || subscribe.GetBoolean());break;
                        default:throw new InvalidDataException("未知同步操作");
                    }
                    return true;
                });
            }
            if(method is "syncSettings" or "syncConnect")ScheduleCloud();
            return true;
        }
        catch(Exception ex)
        {
            syncIssue=SafeCloudError(ex);
            throw new InvalidDataException(syncIssue);
        }
        finally{choosingCloud=false;}
    }
    async Task ConnectCloud(SyncSettings settings,CancellationToken ct)
    {
        string space;
        if(settings.Transport=="folder")
        {
            var folder=FolderStore(settings.Environment);
            await Task.Run(()=>folder.Open(null,ct),ct);
            space=folder.Space;
        }
        else
        {
            microsoft?.Dispose();microsoft=new MicrosoftAccount(home,ClientId??"");
            var connection=await microsoft.SignIn(settings.Environment,ct);
            space=connection.Space;
        }
        ct.ThrowIfCancellationRequested();
        await Work(()=>{ledger.ConnectSync(space,settings);return true;});
    }
}
