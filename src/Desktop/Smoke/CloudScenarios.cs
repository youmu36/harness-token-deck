#if DEBUG
namespace Deck;

internal partial class Shell
{
    volatile bool blockCloudForTest;
    async Task ConfirmMerge()
    {
        await Click("预览合并");
        await WaitForUi("Array.from(document.querySelectorAll('button')).some(b=>b.textContent.trim()==='确认合并'&&!b.disabled)");
        await Click("确认合并");
    }
    async Task BackupScenarios()
    {
        var folder=FolderStore("test");
        await folder.Open(ledger.Identity!.Space,default);
        var time=new FixtureTime{Value=DateTimeOffset.UtcNow.AddHours(-30)};
        using var peer=new Ledger(Path.Combine(home,"peer"),time);
        peer.Create(new("peer","外部测试供应商","USD"),25,50,25);
        peer.Fund("receipt","peer",10,2,68,"CNY");
        peer.Model("smoke-cloud-model","待分组",new("USD",1000,new(1,1,1,1)));
        var edition=peer.Publish("peer","云端折扣",.75m,["smoke-cloud-model"]);
        peer.Configure("Codex",Directory.CreateDirectory(Path.Combine(home,"peer-input")).FullName,true,false,true);
        peer.Switch("Codex",edition.Id);
        time.Value=time.Value.AddMinutes(2);
        var usage=new Usage("key","s","smoke-cloud-model",peer.Now,new(360,180,10,40),800);
        peer.Commit(peer.Get("Codex"),"sample",new(new(),[usage],false,0),false,null);
        time.Value=time.Value.AddHours(24);
        var second=usage with {Key="second",Session="next",At=peer.Now,Tokens=new(540,270,10,60),Duration=1200};
        peer.Commit(peer.Get("Codex"),"other",new(new(),[second],false,0),false,null);
        time.Value=DateTimeOffset.UtcNow;
        peer.ConnectSync(folder.Space,new("合成笔记本",Models:true,DailyUsage:true,Pricing:true,ReportGroups:true));
        peer.ConfirmLink(peer.PreviewLink("peer","个人云备份").PreviewId,"join");
        await new SyncCoordinator(peer,folder).RunAsync();
        await Click("仅拉取");
        await WaitForUi("document.body.innerText.includes('个人云备份') && !document.body.innerText.includes('正在同步')");
        await web.ExecuteScriptAsync("[...document.querySelectorAll('button')].find(b=>b.textContent.includes('从备份创建钱包') && b.parentElement.innerText.includes('个人云备份')).click()");
        await WaitForUi("document.querySelector('dialog input')?.value==='个人云备份'");
        await Click("预览关联");
        await WaitForUi("document.querySelector('dialog input[type=checkbox]')");
        await web.ExecuteScriptAsync("document.querySelector('dialog input[type=checkbox]').click()");
        await Click("确认开启同步");
        await WaitForUi("!document.querySelector('dialog') && document.body.innerText.includes('关闭钱包同步') && !document.body.innerText.includes('正在同步')");
        var local=ledger.SyncLinks().Single();
        if(ledger.Snapshot(local.Provider).Balance!=36.25m)throw new Exception("restored balance missing");
        await Click("计价设置");
        await WaitForUi("document.body.innerText.includes('预览计价设置')");
        await Click("预览计价设置");
        await WaitForUi("document.body.innerText.includes('云端折扣') && document.body.innerText.includes('0.75×')");
        await Capture("sync-pricing");
        await Click("导入所选设置");
        await Confirm("个价格组");
        await WaitForUi("!document.body.innerText.includes('导入所选设置')");
        if(ledger.One("SELECT 1 FROM price_groups WHERE provider=$0",local.Provider)==null)throw new Exception("group not imported");
        int selectors=0,options=0,backups=0;
        void CountCloud(object? sender,Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
        {
            using var message=JsonDocument.Parse(e.WebMessageAsJson);
            switch(message.RootElement.GetProperty("method").GetString())
            {
                case "reportDevices":selectors++;break;
                case "reportOptions":options++;break;
                case "syncWallets":backups++;break;
            }
        }
        web.WebMessageReceived+=CountCloud;
        await Click("数据统计与分析");
        await Check("!document.body.innerText.includes('设备用量')");
        await Click("用量与成本");
        const string picker="[aria-label=报表数据源]";
        await WaitForUi("document.querySelector('[aria-label=报表数据源]')?.options.length===3");
        await FillUi(picker,peer.Identity!.Device+"/"+peer.Identity.Lineage,"change");
        await WaitForUi("document.querySelector('.metrics')?.innerText.includes('50%') && document.querySelector('tbody')?.innerText.includes('smoke-cloud-model')");
        await Check("!!document.querySelector('.bar') && !document.querySelector('[aria-label=展开账务日]') && !document.body.innerText.includes('会话明细')");
        await Capture("sync-bars");
        var reads=ledger.PeerDayReads;
        await web.ExecuteScriptAsync("document.querySelector('[aria-label=筛选]').click()");
        await WaitForUi("document.querySelector('[aria-label=模型]')?.options.length===2 && document.querySelector('[aria-label=供应商]')?.options.length===2");
        if(selectors!=1 || backups!=0 || options!=1 || reads!=ledger.PeerDayReads)
            throw new Exception($"report filter queries: {selectors} selectors, {backups} backups, {options} options, {ledger.PeerDayReads-reads} extra scans");
        web.WebMessageReceived-=CountCloud;
        await FillUi("[aria-label=模型]","smoke-cloud-model","change");
        await Click("应用");
        await WaitForUi("document.querySelector('.metrics')?.innerText.includes('1,000')");
        await Click("数据分析");
        await WaitForUi("document.querySelector('.trend path[d]')?.getAttribute('d').includes('L') && document.querySelector('.graph')?.innerText.includes('云端折扣')");
        await Check("document.querySelector('[aria-label=报表数据源]').options.length===2 && !document.body.innerText.includes('同期实扣')");
        await Capture("sync-trends");
        await Click("缓存");
        await WaitForUi("document.querySelector('.graph')?.innerText.includes('50%')");
        await Click("TPS");
        await WaitForUi("document.querySelector('.compare-line')?.innerText.includes('smoke-cloud-model')");
        await Click("性价比");
        await WaitForUi("document.querySelector('.compare-line')?.innerText.includes('1,000')");
        await Click("用量与成本");
        await FillUi(picker,"all","change");
        await WaitForUi("document.querySelector('.metrics')?.innerText.includes('合计估算')");
        await Check("!document.querySelector('.metrics').innerText.includes('命中率') && !document.querySelector('[aria-label=展开账务日]')");
        await Click("数据分析");
        await WaitForUi("document.querySelector('.compare-line')?.innerText.includes('smoke-cloud-model')");
        await FillUi(picker,"","change");
        await Click("用量与成本");
        await WaitForUi("document.body.innerText.includes('会话明细') && document.querySelector('[aria-label=报表数据源]').value===''");
        await Click("供应商与钱包");
        await Click("钱包");
        await WaitForUi("[...document.querySelectorAll('.account')].some(b=>b.textContent.includes('个人云备份'))");
        await web.ExecuteScriptAsync("[...document.querySelectorAll('.account')].find(b=>b.textContent.includes('个人云备份')).click()");
        await WaitForUi("document.body.innerText.includes('36.25') && document.body.innerText.includes('合成笔记本')");
        await Capture("sync-imported");
        await Check("!document.body.innerText.includes('设备汇总') && document.body.innerText.includes('校准共同余额')");
        await Click("云同步");
    }
    async Task CloudScenarios()
    {
        var directory=Path.Combine(home,"mock-drive","Harness Token Deck Tests");
        if(ledger.Identity!=null || syncTimer!=null || Directory.Exists(directory))throw new Exception("cloud should start disabled");
        await Click("云同步");
        await Click("连接 OneDrive");
        await FillUi("dialog input[maxlength='48']","合成办公室");
        await Check("document.querySelector('dialog select').value==='folder'");
        await Click("连接并查找云钱包");
        await WaitForUi("!document.querySelector('dialog') && document.body.innerText.includes('上次完成')");
        if(ledger.Identity is not {Sequence:0,Settings:{Periodic:false,Remind:false,Startup:false,Models:false,Unassigned:false}}
            || Directory.EnumerateFiles(directory,"*.json",SearchOption.AllDirectories).Count()!=1)
            throw new Exception("initial connection published data");
        await Capture("sync-connect");
        await Click("管理同步");
        await web.ExecuteScriptAsync("document.querySelector('[aria-label=退出提醒]').click();document.querySelector('[aria-label=定时同步]').click()");
        await Check("[...document.querySelector('[aria-label=定时同步间隔]').options].map(o=>o.value).join(',')==='4,8,24'");
        await FillUi("[aria-label=定时同步间隔]","4","change");
        await Click("保存同步偏好");
        if(ledger.Identity?.Settings is not {Periodic:true,IntervalHours:4} || syncTimer==null)throw new Exception("schedule was not saved");
        if(ledger.Identity?.Settings.Remind!=true || ShouldOfferExitSync())throw new Exception("changing a local schedule created an upload");
        await WaitForUi("document.querySelector('.sync-wallet')");
        // Simulate a legacy link. Newly created wallets always use daily supplier sync.
        ledger.ConfirmLink(ledger.PreviewLink("exact","两台电脑").PreviewId,"legacy-link");
        await Click("仅拉取");
        await WaitForUi("document.body.innerText.includes('两台电脑')");
        if(!ShouldOfferExitSync())throw new Exception("a pending link should enable the requested exit reminder");
        await WaitForUi("document.body.innerText.includes('关闭钱包同步')");
        await ConfirmMerge();
        await WaitForUi("document.body.innerText.includes('两台电脑') && !document.body.innerText.includes('正在同步')");
        if(syncTask==null || (await syncTask).Uploaded!=2 || ledger.SyncLinks().Length!=1)throw new Exception("manual upload");
        if(ledger.HasSyncPending || ShouldOfferExitSync())throw new Exception("no changes should not prompt");
        await Check("!document.body.innerText.includes('设备汇总') && !document.body.innerText.includes('设备用量')");
        await Click("供应商与钱包");
        await Click("钱包");
        await WaitForUi("[...document.querySelectorAll('.account')].some(b=>b.textContent.includes('精度校验'))");
        await web.ExecuteScriptAsync("[...document.querySelectorAll('.account')].find(b=>b.textContent.includes('精度校验')).click()");
        await WaitForUi("document.querySelector('.wallet-summary') && document.body.innerText.includes('9,007,199,254,740,993.3123') && !document.body.innerText.includes('.31234')");
        await Capture("sync-wallet");
        Width=764;
        await Task.Delay(200);
        await Check("document.body.scrollWidth<=window.innerWidth && document.querySelector('main').scrollWidth<=document.querySelector('main').clientWidth");
        await Capture("sync-report");
        await Click("校准共同余额");
        await FillUi("dialog input[inputmode=decimal]","80.000001");
        await Click("预览共同余额");
        await Check("document.querySelector('dialog').innerText.includes('$80') && !document.querySelector('dialog').innerText.includes('80.000001')");
        await Click("确认共同余额");
        await WaitForUi("document.body.innerText.includes('上次校准截至')");
        if(ledger.DeviceView("exact").Balance!=80.300001m)throw new Exception("shared balance altered later credits");
        await Task.Delay(120);
        await Click("云同步");
        blockCloudForTest=true;
        await Click("仅拉取");
        await WaitForUi("document.body.innerText.includes('取消同步')");
        await Click("取消同步");
        await WaitForUi("document.body.innerText.includes('同步已取消')");
        blockCloudForTest=false;
        await ConfirmMerge();
        await WaitForUi("document.body.innerText.includes('上次完成') && !document.body.innerText.includes('取消同步')");
        if(syncTask==null || (await syncTask).Uploaded!=1)throw new Exception("calibration should publish only the shared state");
        await ConfirmMerge();
        await WaitForUi("document.body.innerText.includes('已写入 0 个文件')");
        if(syncTask==null || (await syncTask).Uploaded!=0)throw new Exception("retry wrote duplicate");
        await Click("关闭钱包同步");
        await Confirm("本机将停止共享");
        await WaitForUi("document.body.innerText.includes('已共享 0 个钱包')");
        if(ledger.SyncLinks().Length!=0)throw new Exception("shared wallet still linked");
        await BackupScenarios();
        await WaitForUi("document.querySelector('.sync-wallet')");
        await web.ExecuteScriptAsync("[...document.querySelectorAll('.sync-wallet')].find(b=>b.textContent.includes('精度校验')).querySelector('button').click()");
        await FillUi("dialog input[maxlength='48']","独立验证");
        await Click("预览关联");
        await WaitForUi("document.querySelector('dialog')?.innerText.includes('初始总额')");
        await Capture("sync-preview");
        await web.ExecuteScriptAsync("document.querySelector('dialog input[type=checkbox]').click()");
        await Click("确认开启同步");
        await WaitForUi("!document.querySelector('dialog') && [...document.querySelectorAll('.sync-wallet')].some(x=>x.innerText.includes('独立验证'))");
        async Task OpenSupplier()
        {
            await web.ExecuteScriptAsync("[...document.querySelectorAll('.sync-wallet')].find(b=>b.textContent.includes('独立验证')).querySelector('button').click()");
        }
        await OpenSupplier();
        await WaitForUi("document.querySelector('dialog')?.innerText.includes('预览合并此钱包')");
        await Click("预览合并此钱包");
        await Click("确认合并此钱包");
        await WaitForUi("document.querySelector('dialog tbody')?.innerText.includes('$0.1')");
        await Check("['历史消费','历史充值','每日收支'].every(s=>document.querySelector('dialog').innerText.includes(s)) && !document.querySelector('dialog').innerText.includes('网站核对')");
        await Capture("sync-supplier");
        var local=ledger.LocalAmounts("exact");
        await Click("校准历史金额");
        await FillUi("dialog input[name=credit]","118.000001");
        await FillUi("dialog input[name=spend]","36.012345");
        await Click("预览校准");
        await Click("确认校准");
        await WaitForUi("document.querySelector('dialog')?.innerText.includes('校准历史金额') && document.querySelector('dialog').innerText.includes('$36.0123')");
        var id=ledger.SyncLinks().Single(l=>l.Modern).WalletId;
        if(ledger.SupplierBook(id) is not {Totals:{Credit.Value:118.000001m,Spend.Value:36.012345m},Days:[{Credit:.1m}]} ||
            ledger.LocalAmounts("exact")!=local)throw new Exception("independent calibration changed local amounts or daily activity");
        await web.ExecuteScriptAsync("document.querySelector('dialog [aria-label=关闭]').click()");
        await WaitForUi("!document.querySelector('dialog') && document.querySelector('.sync-wallet').parentElement.innerText.includes('历史消费 $36.0123')");
        ledger.Fund("next-deposit-test","exact",1,0,null,null);
        await OpenSupplier();
        await WaitForUi("document.querySelector('dialog')?.innerText.includes('$118') && document.querySelector('dialog tbody')?.innerText.includes('$0.1')");
        await Click("校准历史金额");
        await FillUi("dialog input[name=spend]","0");
        await Check("document.querySelector('dialog form .primary').disabled");
        await Click("预览合并此钱包");
        await Click("确认合并此钱包");
        await WaitForUi("document.querySelector('dialog tbody')?.innerText.includes('$1.1')");
        await Click("预览校准");
        await Click("确认校准");
        await WaitForUi("document.querySelector('dialog')?.innerText.includes('校准历史金额')");
        if(ledger.SupplierBook(id)?.Totals is not {Credit.Value:119.000001m,Spend.Value:0})
            throw new Exception("zero calibration or daily delta lost");
        await web.ExecuteScriptAsync("document.querySelector('dialog [aria-label=关闭]').click()");
        await WaitForUi("!document.querySelector('dialog')");
        await Click("管理同步");
        await Click("断开 OneDrive");
        await Confirm("停止本机同步");
        if(ledger.Identity!=null || syncTimer!=null || ledger.SyncLinks().Length!=0 || !File.Exists(Path.Combine(directory,"space.json")))
            throw new Exception("disconnect did not preserve isolated space");
        await Check("!document.querySelector('[role=alert]')");
        File.WriteAllText(Path.Combine(home,"smoke.txt"),"OK: cloud discovery, scope preview, backup restore, pricing import, daily device filter, imported postings, exact decimals, reports, exit preference, cancellation, retry, disconnect");
    }
}
#endif
