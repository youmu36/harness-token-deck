#if DEBUG
namespace Deck;

internal partial class Shell
{
    volatile bool blockCloudForTest;
    async Task CloudScenarios()
    {
        var directory=Path.Combine(home,"mock-drive","Harness Token Deck Tests");
        if(ledger.Identity!=null || syncTimer!=null || Directory.Exists(directory))throw new Exception("cloud should start disabled");
        await Click("跨设备汇总");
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
        await web.ExecuteScriptAsync("document.querySelectorAll('dialog form input[type=checkbox]')[5].click();document.querySelectorAll('dialog form input[type=checkbox]')[4].click()");
        await Check("[...document.querySelector('[aria-label=定时同步间隔]').options].map(o=>o.value).join(',')==='4,8,24'");
        await FillUi("[aria-label=定时同步间隔]","4","change");
        await Click("保存同步偏好");
        if(ledger.Identity?.Settings is not {Periodic:true,IntervalHours:4} || syncTimer==null)throw new Exception("schedule was not saved");
        if(ledger.Identity?.Settings.Remind!=true || ShouldOfferExitSync())throw new Exception("changing a local schedule created an upload");
        await WaitForUi("document.querySelector('.sync-wallet')");
        await web.ExecuteScriptAsync("[...document.querySelectorAll('.sync-wallet')].find(b=>b.textContent.includes('精度校验')).querySelector('button').click()");
        await FillUi("dialog input[maxlength='48']","两台电脑");
        await Click("预览关联");
        await WaitForUi("document.querySelector('dialog')?.innerText.includes('9,007,199,254,740,993.0123') && !document.querySelector('dialog').innerText.includes('.01234')");
        if(ledger.SyncLinks().Length!=0)throw new Exception("premature link");
        await Capture("sync-preview");
        await web.ExecuteScriptAsync("document.querySelector('dialog input[type=checkbox]').click()");
        await Click("确认开启同步");
        await WaitForUi("document.body.innerText.includes('两台电脑')");
        if(!ShouldOfferExitSync())throw new Exception("a pending link should enable the requested exit reminder");
        await WaitForUi("document.body.innerText.includes('关闭钱包同步')");
        await Click("立即同步");
        await WaitForUi("document.body.innerText.includes('两台电脑') && !document.body.innerText.includes('正在同步')");
        if(syncTask==null || (await syncTask).Uploaded!=2 || ledger.SyncLinks().Length!=1)throw new Exception("manual upload");
        if(ledger.HasSyncPending || ShouldOfferExitSync())throw new Exception("no changes should not prompt");
        await Click("设备汇总");
        await WaitForUi("document.querySelector('.readings') && document.body.innerText.includes('9,007,199,254,740,993.3123') && !document.body.innerText.includes('.31234')");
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
        await Click("钱包管理");
        blockCloudForTest=true;
        await Click("立即同步");
        await WaitForUi("document.body.innerText.includes('取消同步')");
        await Click("取消同步");
        await WaitForUi("document.body.innerText.includes('同步已取消')");
        blockCloudForTest=false;
        await Click("重试同步");
        await WaitForUi("document.body.innerText.includes('上次完成') && !document.body.innerText.includes('取消同步')");
        if(syncTask==null || (await syncTask).Uploaded!=1)throw new Exception("calibration should publish only the shared state");
        await Click("立即同步");
        await WaitForUi("document.body.innerText.includes('已写入 0 个文件')");
        if(syncTask==null || (await syncTask).Uploaded!=0)throw new Exception("retry wrote duplicate");
        await Click("关闭钱包同步");
        await Confirm("本机将停止共享");
        await WaitForUi("document.body.innerText.includes('已共享 0 个钱包')");
        if(ledger.SyncLinks().Length!=0)throw new Exception("shared wallet still linked");
        await Click("管理同步");
        await Click("断开 OneDrive");
        await Confirm("停止本机同步");
        if(ledger.Identity!=null || syncTimer!=null || ledger.SyncLinks().Length!=0 || !File.Exists(Path.Combine(directory,"space.json")))
            throw new Exception("disconnect did not preserve isolated space");
        await Check("!document.querySelector('[role=alert]')");
        File.WriteAllText(Path.Combine(home,"smoke.txt"),"OK: cloud discovery, scope preview, shared switch, exact decimals, reports, exit preference, cancellation, retry, disconnect");
    }
}
#endif
