#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    async Task SettingsScenarios()
    {
        await Check("[...document.querySelectorAll('main button')].some(b=>b.innerText==='卸载 Harness Token Deck'&&b.disabled)");
        await Capture("settings");
        var version=typeof(Shell).Assembly.GetName().Version!.ToString(3);
        await Check($"document.querySelector('main').innerText.includes('Harness Token Deck · v{version}')");
        await Click("使用指南");
        await Check("document.querySelector('dialog.guide[open] article')?.innerText.includes('记下第一笔用量') && document.querySelectorAll('.topics button').length===12 && document.querySelectorAll('.topics [aria-pressed=true]').length===1");
        await Capture("guide");
        await web.ExecuteScriptAsync("const guideSearch=document.querySelector('[aria-label=搜索指南]');const lookupGuide=text=>{guideSearch.value=text;guideSearch.dispatchEvent(new Event('input'))};lookupGuide('SuB2Api')");
        await Task.Delay(100);
        await Check("document.querySelector('.guide article').innerText.includes('登录后连接')");
        await web.ExecuteScriptAsync("lookupGuide('OneDrive')");
        await Task.Delay(100);
        await Check("document.querySelector('.guide article').innerText.includes('开启钱包同步')");
        await web.ExecuteScriptAsync("lookupGuide('no-such-topic')");
        await Task.Delay(100);
        await Check("document.querySelector('.guide [role=status]').innerText.includes('没有找到')");
        await Click("显示全部章节");
        var normalWidth=Width;var normalHeight=Height;
        Width=760;Height=600;
        await Click("钱包与流水");
        await Check("document.querySelector('.guide article').innerText.includes('资金流水') && [...document.querySelectorAll('.guide,.book,.topics,.guide article')].every(el=>el.scrollWidth<=el.clientWidth+1)");
        await web.ExecuteScriptAsync("const guideText=document.querySelector('.guide article');guideText.scrollTop=guideText.scrollHeight");
        await Task.Delay(120);
        await Check("guideText.scrollTop>0 && guideText.querySelector('.note').getBoundingClientRect().bottom<=innerHeight");
        await Capture("guide-narrow");
        await Click("备份与恢复");
        await Check("document.querySelector('.guide article').scrollTop===0 && document.querySelector('.guide article').innerText.includes('--data')");
        await web.ExecuteScriptAsync("document.querySelector('.guide [aria-label=关闭]').click()");
        Width=normalWidth;Height=normalHeight;
        await Task.Delay(160);
        await Check("!document.querySelector('dialog') && !!document.querySelector('[aria-haspopup=dialog]')");
    }
}
#endif
