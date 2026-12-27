// This runs only inside the user-selected account page. Never read the embedded shop or login fields.
(kind, action, range) => {
  const visible = x => x && x.getClientRects().length && getComputedStyle(x).visibility !== 'hidden'
  const list = (root, selector) => [...root.querySelectorAll(selector)].filter(visible)
  const text = x => (x?.innerText || '').replace(/[\t ]+/g,' ').trim()
  const label = x => (x?.getAttribute('aria-label') || x?.title || text(x)).trim()
  const pick = (root, selector, pattern) => list(root,selector).find(x => pattern.test(label(x)))
  const filter = list(document,'[data-log-filter],form,[role=search],.semi-form').find(f=>/日志类型/.test(text(f)))
  const dates = filter ? list(filter,'input').filter(el =>
    el.type==='datetime-local' || /开始时间|结束时间|开始日期|结束日期/.test(el.placeholder)) : []
  if (kind === 'log' && action === 'filter') {
    if (filter) return true
    const open = pick(document,'button,[role=button]',/^筛选$/)
    if (open && open.type!=='submit') open.click()
    return !!open
  }
  const rowSelector = 'tbody tr,[role=row],[data-receipt-card],.semi-card,.order-card,.activity-item'
  let root = document
  if (kind === 'activity') {
    const heading = pick(document,'h1,h2,h3,h4,[role=heading],.section-title',/^最近活动$/)
    if (!heading) return null
    root = heading.parentElement
    while (root && root !== document.body && !root.querySelector(rowSelector)) root = root.parentElement
    if (!root || root === document.body) return null
  } else {
    const table = list(document,'table,[role=table]').find(t =>
      (kind === 'log' ? /详情|日志内容/ : /订单/).test(text(t.querySelector('thead,[role=row]'))))
    if (table) root = table.closest('main,section,[data-receipt-list],.semi-table-wrapper') || table.parentElement
    else root = list(document,'[data-receipt-list],main')[0] || document
  }
  const buttons = 'button,[role=button],.semi-page-item,a[aria-label]'
  const next = pick(root,buttons,/^(下一页|下页|Next|Next page|›|>)$/i)
  const previous = pick(root,buttons,/^(上一页|上页|Previous|Previous page|‹|<)$/i)
  const disabled = x => !x || x.disabled || x.getAttribute('aria-disabled') === 'true' || x.classList.contains('disabled')
  const first = pick(root,buttons,/^(首页|第一页|First|1)$/)
  if (['next','first'].includes(action)) {
    const button = action === 'next' ? next : first || previous
    if (disabled(button) || button.closest('form') && button.type === 'submit') return false
    button.click()
    return true
  }
  if (action === 'apply' && kind === 'log') {
    const form=filter
    if (!form) return false
    const type = list(form,'select').find(x=>[...x.options].some(o=>o.textContent.trim()==='充值'))
    if (type) {
      type.selectedIndex=[...type.options].findIndex(o=>o.textContent.trim()==='充值')
      type.dispatchEvent(new Event('change',{bubbles:true}))
    } else if (!/充值/.test(text(form))) return false
    if (range) {
      if (dates.length!==2 || dates.some(el=>el.disabled || el.readOnly)) return false
      const set=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set
      for (const [i,value] of [range.first,range.last].entries()) {
        const input=dates[i]
        set.call(input,input.type==='datetime-local'?value.replace(' ','T'):value)
        for(const event of ['input','change','blur'])input.dispatchEvent(new Event(event,{bubbles:true}))
      }
      return true
    }
    const search=pick(form,buttons,/^搜索$/)
    if (!search || disabled(search)) return false
    search.click()
    return true
  }
  const normalized = el=>el.value.trim().replace('T',' ').replaceAll('/','-').replace(/( \d\d:\d\d)$/,'$1:00')
  const selectedRange = !range || dates.length===2 && normalized(dates[0])===range.first && normalized(dates[1])===range.last
  if (action==='search') {
    const search=filter && pick(filter,buttons,/^搜索$/)
    if (!selectedRange || disabled(search)) return false
    search.click()
    return true
  }
  if (list(root,'[aria-busy=true],.loading,.semi-spin-spinning,.skeleton').length) return null
  const time = /\d{4}[-/]\d{2}[-/]\d{2} \d{2}:\d{2}:\d{2}/
  const rows = []
  for (const node of list(root,rowSelector)) {
    if (node.closest('thead') || node.parentElement.closest(rowSelector)) continue
    const line = text(node)
    const stamp = line.match(time)?.[0]
    if (!stamp) return null
    const headers = list(node.closest('table') || root,'thead th,[role=columnheader]').map(text)
    const cells = list(node,'td,[role=cell]').map(text)
    const field = (pattern) => cells[headers.findIndex(n=>pattern.test(n))] || ''
    if (kind === 'log') {
      const type = field(/类型/) || line.match(/充值退款|退款|充值/)?.[0] || ''
      const details = field(/详情|日志内容/) || line.split('\n').find(s=>/使用在线充值成功/.test(s)) || ''
      rows.push({time:stamp,type,details:details.slice(0,500)})
    } else if (kind === 'order') {
      const ref = field(/订单编号|订单号/) || line.match(/订单(?:编号|号)\s*[:：]?\s*([a-zA-Z0-9_-]+)/)?.[1]
      const paid = field(/实付/) || line.match(/实付(?:金额)?\s*[:：]?\s*([¥￥$＄]\s*[\d.]+)/)?.[1]
      const state = field(/状态/) || line.match(/已完成|待支付|已取消|失败|已退款|退款中/)?.[0]
      rows.push({time:stamp,type:/订阅/.test(line)?'订阅':'余额',reference:ref,paid,state,details:''})
    } else {
      const amount = line.match(/\+\s*[$＄]\s*\d+(?:\.\d+)?/)?.[0] || ''
      rows.push({time:stamp,type:line.includes('余额充值')?'余额充值':'其他',details:amount})
    }
    if (rows.length>200) return null
  }
  const info=text(root).slice(-1200)
  const count=info.match(/共\s*(\d+)\s*(?:条|笔|个)|(?:\/|of)\s*(\d+)\s*(?:条|笔|个)/i)
  const total=count?Number(count[1]||count[2]):null
  const parts=info.match(/第?\s*(\d+)\s*页?\s*(?:\/|共)\s*(\d+)\s*页/)
  const pageCount=parts?Number(parts[2]):null
  const page=Number(text(list(root,'[aria-current=page],.semi-page-item-active,.pagination .active')[0]) ||
    parts?.[1] || info.match(/第\s*(\d+)\s*页/)?.[1] || (disabled(previous)?1:0))
  const selected=filter && list(filter,'select').map(el=>el.selectedOptions[0]?.textContent.trim())
  const matches=kind!=='log' || !!filter && (selected.includes('充值') || /日志类型\s*[:：]?\s*充值/.test(text(filter)))
  const restricted=filter && list(filter,'input:not([type=password])').some(i=>!dates.includes(i) && i.value.trim())
  const unrestricted=kind==='log' ? matches && !restricted && !dates.some(d=>d.value) && /全部时间|不限时间|全部日期/.test(text(filter)) :
    !list(root,'[type=search]').some(el=>el.value.trim()) &&
    !list(root,'select').some(el=>el.value && !/全部|所有/.test(text(el.selectedOptions[0])))
  return {page,total,pageCount,more:!disabled(next),matches:matches && selectedRange && (!range || !restricted),unrestricted,rows}
}
