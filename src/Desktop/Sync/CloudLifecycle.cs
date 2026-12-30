using Microsoft.Win32;
using static Deck.Rules;

namespace Deck;

internal partial class Shell
{
    MicrosoftAccount? microsoft;
    CancellationTokenSource? syncCancellation;
    Task<SyncResult>? syncTask;
    Timer? syncTimer;
    string? syncIssue;
    string? syncJob;
    bool choosingCloud,exitRequested;
    static string? ClientId=>Environment.GetEnvironmentVariable("HTD_ONEDRIVE_CLIENT_ID");
    static string? PersonalFolder()
    {
        try
        {
            using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts\Personal");
            return key?.GetValue("UserFolder") is string path && Directory.Exists(path)?path:null;
        }
        catch(Exception ex) when(ex is UnauthorizedAccessException or IOException){return null;}
    }
    OneDriveFolder FolderStore(string environment)
    {
#if DEBUG
        if(Option("--smoke"))return new OneDriveFolder(Directory.CreateDirectory(Path.Combine(home,"mock-drive")).FullName,"test");
#endif
        var path=PersonalFolder()??throw new InvalidDataException("请先在 OneDrive 客户端登录个人账户");
        return new OneDriveFolder(path,environment);
    }
    void ScheduleCloud(bool startup=false)
    {
        syncTimer?.Dispose();syncTimer=null;
        if(closing || ledger.Identity is not {} owner)return;
        var settings=owner.Settings;
        if(!settings.Periodic && !(startup && settings.Startup))return;
        var interval=TimeSpan.FromHours(settings.IntervalHours);
        var pull=startup && settings.Startup;
        Timer? timer=null;
        // One-shot timer. Keep an overdue run pending while a branch is still active.
        syncTimer=timer=new Timer(_=>Dispatcher.InvokeAsync(()=>
        {
            if(closing || timer!=syncTimer || ledger.Identity?.Space!=owner.Space)return;
            if(choosingCloud || syncTask is {IsCompleted:false} || !pull && !ledger.ReadyForPeriodicSync() && !ledger.SyncLinks().Any(l=>l.Modern))
            {
                timer!.Change(TimeSpan.FromMinutes(1),Timeout.InfiniteTimeSpan);
                return;
            }
            StartSync(pull,periodic:!pull);
            pull=false;
            if(settings.Periodic)timer!.Change(interval,Timeout.InfiniteTimeSpan);
        }),null,pull?TimeSpan.FromSeconds(12):interval,Timeout.InfiniteTimeSpan);
    }
    async Task<ISyncStore> OpenCloud(SyncIdentity owner,CancellationToken ct)
    {
        if(owner.Settings.Transport=="folder")
        {
            var folder=FolderStore(owner.Settings.Environment);
            await folder.Open(owner.Space,ct);
            return folder;
        }
        microsoft??=new MicrosoftAccount(home,ClientId??"");
        return await microsoft.Resume(owner.Space,ct);
    }
    static string SafeCloudError(Exception ex)=>ex switch
    {
        OperationCanceledException=>"同步已取消，保留原账与待办",
        FileNotFoundException or DirectoryNotFoundException=>"同步空间或分片尚未就绪，请核对 OneDrive 状态",
        UnauthorizedAccessException=>"无法访问同步目录，请检查 OneDrive 权限",
        Microsoft.Identity.Client.MsalUiRequiredException=>"OneDrive 需要重新登录，请在云同步中重新连接",
        Microsoft.Identity.Client.MsalException=>"微软账户登录未完成，请核对应用注册与账户授权",
        System.Net.Http.HttpRequestException=>"连接 OneDrive 失败，请检查网络并重试",
        InvalidDataException e=>e.Message,
        _=>"未能完整核对同步数据，已保留上一版，请检查网络和同步目录"
    };
    string StartSync(bool pullOnly=false,TimeSpan? timeout=null,bool periodic=false,string? restore=null,string? management=null,string? selection=null,string? preview=null,string? actionId=null)
    {
        Require(syncTask is not {IsCompleted:false},"请等待当前同步结束或先取消");
        var owner=ledger.Identity??throw new InvalidDataException("请先连接 OneDrive");
        var id=syncJob=Guid.NewGuid().ToString("N");
        syncIssue=null;
        var lifetime=syncCancellation=CancellationTokenSource.CreateLinkedTokenSource(ending.Token);
        lifetime.CancelAfter(timeout??TimeSpan.FromMinutes(4));
        var job=syncTask=Task.Run(async ()=>
        {
#if DEBUG
            if(blockCloudForTest)await Task.Delay(Timeout.Infinite,lifetime.Token);
#endif
            var store=await OpenCloud(owner,lifetime.Token);
            return await new SyncCoordinator(ledger,store,owner,periodic,restore,management,selection,preview,actionId).RunAsync(lifetime.Token,pullOnly);
        },lifetime.Token);
        jobs.Add(job);
        Post(new {cloud=new {jobId=id,busy=true}});
        _=ObserveSync(job,lifetime,id);
        return id;
    }
    async Task ObserveSync(Task<SyncResult> job,CancellationTokenSource lifetime,string id)
    {
        SyncResult? result=null;
        string? issue=null;
        try{result=await job;issue=result.Issue;}
        catch(SyncDeferredException)
        {
            if(syncTask==job && !closing)syncTimer?.Change(TimeSpan.FromMinutes(1),Timeout.InfiniteTimeSpan);
        }
        catch(Exception ex){issue=SafeCloudError(ex);}
        finally
        {
            jobs.Remove(job);lifetime.Dispose();
            if(syncTask==job)
            {
                syncCancellation=null;
                syncIssue=issue;
                if(hidden)hiddenRefresh=true;
                else Post(new {cloud=new {jobId=id,busy=false,result,issue}});
            }
        }
    }
    async Task StopCloud()
    {
        syncTimer?.Dispose();syncTimer=null;
        syncCancellation?.Cancel();
        if(syncTask!=null)
        {
            try{await syncTask;}catch(Exception){ /* ObserveSync reports the sanitized outcome. */ }
        }
    }
    bool ShouldOfferExitSync()=> !choosingCloud && uninstaller==null && relocation==null &&
        ledger.Identity?.Settings.Remind==true && ledger.HasSyncPending;
    async Task<bool> SyncBeforeExit()
    {
        if(!ShouldOfferExitSync())return true;
        var answer=MessageBox.Show("有尚未同步的更改。退出前同步到 OneDrive 吗？选择“否”将保留待办。",Title,
            MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel);
        if(answer!=MessageBoxResult.Yes)return answer==MessageBoxResult.No;
        try
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(35));
            if(syncTask is {IsCompleted:false})await syncTask.WaitAsync(deadline.Token);
            await Task.Run(ledger.Flush);
            StartSync(false,TimeSpan.FromSeconds(35));
            await syncTask!.WaitAsync(deadline.Token);
            return true;
        }
        catch(Exception)
        {
            syncCancellation?.Cancel();
            return MessageBox.Show("本次同步未完成，待办将保留。仍然退出吗？",Title,MessageBoxButton.YesNo,
                MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
        }
    }
}
