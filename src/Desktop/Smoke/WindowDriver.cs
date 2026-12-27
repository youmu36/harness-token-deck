#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    // A single debug run owns the driver and request counters on the UI dispatcher.
    CoreWebView2 web=null!;
    bool extended;
    async Task Check(string script)
    {
        var ret = await web.ExecuteScriptAsync(script);
        if (ret != "true") throw new Exception(script + " = " + ret + await web.ExecuteScriptAsync("document.body.innerText"));
    }
    async Task Capture(string name)
    {
        using var png = File.Create(Path.Combine(home,name+".png"));
        await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,png);
    }
    async Task Confirm(string text="")
    {
        await Task.Delay(100);
        await Check($"document.querySelector('dialog.confirm[open]')?.innerText.includes('{text}')");
        await web.ExecuteScriptAsync("document.querySelector('dialog.confirm .primary').click()");
        await Task.Delay(200);
    }
    async Task PriceSwitch(bool dark)
    {
        await web.ExecuteScriptAsync("var group=document.querySelector('[aria-label=当前价格组]'), priorLabel=group.innerText;group.click()");
        await Task.Delay(120);
        await web.ExecuteScriptAsync("document.querySelectorAll('.group-menu .choice')[1].querySelector('button').click()");
        await Task.Delay(150);
        await Check("document.querySelector('.confirm').innerText.includes('切换价格组') && document.activeElement.innerText==='取消' && getComputedStyle(document.querySelector('.confirm')).backgroundColor==='"+(dark?"rgb(23, 20, 16)":"rgb(255, 255, 255)")+"'");
        await Capture(dark?"confirm-dark":"confirm");
        await web.ExecuteScriptAsync("document.activeElement.click()");
        await Task.Delay(90);
        await Check("!document.querySelector('.confirm') && group.innerText===priorLabel");
    }
    async Task Click(string label)
    {
        var name = JsonSerializer.Serialize(label);
        await Check($"(() => {{ const button=[...document.querySelectorAll('button')].find(x=>!x.disabled && x.textContent.trim()==={name}); if (!button) return false; button.click(); return true; }})()");
        await Task.Delay(190);
    }
    int monitors=0,fullReads=0,usageReads=0,balanceReads=0,analysisReads=0,sessionReads=0,ledgerSessions=0;
    void CountRequests(object? sender,CoreWebView2WebMessageReceivedEventArgs e)
    {
        using var message=JsonDocument.Parse(e.WebMessageAsJson);
        switch(message.RootElement.GetProperty("method").GetString())
        {
            case "monitor":monitors++;break;
            case "usageSessions":ledgerSessions++;break;
            case "sessionCosts":sessionReads++;break;
            case "stats" or "details" or "modelsReport" or "actualCharges":analysisReads++;break;
            case "navigation" or "catalog" or "wallets" or "modelChanges":fullReads++;break;
            case "usage":usageReads++;break;
            case "balanceCards":balanceReads++;break;
        }
    }
}
#endif
