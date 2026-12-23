#if DEBUG
using Microsoft.Web.WebView2.Core;
namespace Deck;

internal partial class Shell
{
    async Task NavigationScenarios()
    {
        foreach (var item in new[]{("价格与模型","模型池"),("供应商与钱包","示例账户"),("钱包","钱包总览"),("数据统计与分析","过去 7 天"),("数据分析","性价比"),("设置","复核并启用"),("用量账本",extended?"估算小计":"估算成本"),("深色模式","浅色模式")})
        {
            await web.ExecuteScriptAsync($"[...document.querySelectorAll('button')].find(b=>b.textContent.trim()==='{item.Item1}').click()");
            await Task.Delay(220);
            switch(item.Item1)
            {
                case "设置": await SettingsScenarios(); break;
                case "价格与模型": await PricingScenarios(); break;
                case "数据统计与分析": await ReportScenarios(); break;
                case "数据分析": await AnalysisScenarios(); break;
                case "供应商与钱包": await SupplierScenarios(); break;
                case "钱包": await WalletScenarios(); break;
            }
            await Check($"document.body.textContent.includes('{item.Item2}')&&!document.querySelector('.alert')");
        }
    }
}
#endif
