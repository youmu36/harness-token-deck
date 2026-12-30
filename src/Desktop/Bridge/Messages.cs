using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using System.Collections.Generic;
using System.Net.Http;

namespace Deck;

internal partial class Shell
{
    readonly HashSet<Task> jobs = [];
    CancellationTokenSource? importing;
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
                case string query when ReadRoutes.ContainsKey(query):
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
                case "ratio" or "sitePrices" or "closeSelection" or "link":
                    answer=await FactorCommands(method,a);break;
                case "groupKey" or "webLogin" or "unbind" or "changeState" or "bind":
                    answer=await AccountCommands(method,a);break;
                case "syncAction" or "syncManage" or "syncReadBook" or "syncPlan" or "syncMigrate" or "syncConnect" or "syncDisconnect" or "syncSettings" or "syncStart" or "syncCancel" or "syncDisable"
                    or "syncConfirmLink" or "syncUpgradeBackup" or "syncImportPricing" or "syncConfirmBalance" or "syncResolve" or "syncRetire" or "syncExclude":
                    answer=await CloudCommand(method,a);break;
                case "receiptStart":
                    // Release WebMessageReceived before entering a modal WebView2 message loop.
                    await Task.Yield();
                    var collect=OpenReceipts(a);
                    jobs.Add(collect);
                    try{answer=await collect;}finally{jobs.Remove(collect);}
                    break;
                case "refreshWalletCandidate":
                    var refresh=RefreshCandidate(a.GetProperty("candidateId").GetString()!);
                    jobs.Add(refresh);
                    try{answer=await refresh;}finally{jobs.Remove(refresh);}
                    break;
                case "remote":
                    var retry=balances.Refresh(a.GetProperty("provider").GetString()!);
                    jobs.Add(retry);
                    try{await retry;answer=true;}finally{jobs.Remove(retry);}
                    break;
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
                    CheckLocation(location.FolderName);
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
                    answer = await Work(() => { CheckLocation(path); Ledger.Restore(open.FileName, path,desktop:true); return $"已恢复，退出后运行：\"{Environment.ProcessPath}\" --data \"{path}\""; }); break;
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
}
