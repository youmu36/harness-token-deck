import { watch } from 'vue'
import { names, page, source, tab, statTab, priceTab } from './state'
try {
  const nav = JSON.parse(localStorage.getItem('navigation') || '{}')
  if (nav.page === "跨设备汇总") page.value = names[4]
  if (names.includes(nav.page)) page.value = nav.page
  if (typeof nav.source === 'string') source.value = nav.source
  if (['供应商', '钱包'].includes(nav.tab)) tab.value = nav.tab
  if (['模型池', '未定价模型', '历史价格重算'].includes(nav.priceTab)) priceTab.value = nav.priceTab
  if (['用量与成本', '数据分析'].includes(nav.statTab)) statTab.value = nav.statTab
} catch {}
watch([page, source, tab, priceTab, statTab], () => {
  try {
    localStorage.setItem(
      'navigation',
      JSON.stringify({
        page: page.value,
        source: source.value,
        tab: tab.value,
        priceTab: priceTab.value,
        statTab: statTab.value
      })
    )
  } catch {}
})
