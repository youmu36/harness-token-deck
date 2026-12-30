// This runs only inside the user-selected account page. Never read the embedded shop or login fields.
(kind, action, range) => {
  const visible = x => x && x.getClientRects().length && getComputedStyle(x).visibility !== 'hidden'
  const list = (root, selector) => [...root.querySelectorAll(selector)].filter(visible)
  const text = x => (x?.innerText || '').replace(/[\t ]+/g,' ').trim()
  const label = x => (x?.getAttribute('aria-label') || x?.title || text(x)).trim()
  const pick = (root, selector, pattern) => list(root,selector).find(x => pattern.test(label(x)))
  const buttons = 'button,[role=button],.semi-page-item,a[aria-label]'
  const time = /\b\d{4}[-/]\d{1,2}[-/]\d{1,2}[ T]\d{2}:\d{2}(?::\d{2})?\b/
  const parentWith = (x, test) => {
    for (let node=x; node && node!==document.body; node=node.parentElement)
      if (test(node)) return node
    return null
  }
  // The site header has a second search button. Only submit the form next to the log reset.
  const custom = kind==='log' && parentWith(pick(document,buttons,/^重置$/), node =>
    pick(node,buttons,/^搜索$/) && node.querySelector('[role=combobox]') && !node.querySelector('table'))
  const filter = custom || list(document,'[data-log-filter],form,[role=search],.semi-form').find(f=>/日志类型/.test(text(f)))
  const combos = filter ? list(filter,'[role=combobox]') : []
  const combo = combos.find(el=>/^(日志类型|全部类型|充值)$/.test(text(el)) || /日志类型/.test(label(el))) ||
    (combos.length===1 ? combos[0] : null)
  if (kind==='log' && action==='type') {
    if (!combo || text(combo)==='充值') return false
    combo.click()
    return true
  }
  if (kind==='log' && action==='choose') {
    const options=list(document,'[role=option],[role=menuitem]').filter(x=>text(x)==='充值')
    if(options.length!==1)return false
    options[0].click()
    return true
  }
  const dates = filter ? list(filter,'input').filter(el =>
    el.type==='datetime-local' || /开始时间|结束时间|开始日期|结束日期/.test(el.placeholder)) : []
  if (kind === 'log' && action === 'filter') {
    if (filter) return true
    const open = pick(document,'button,[role=button]',/^筛选$/)
    if (open && open.type!=='submit') open.click()
    return !!open
  }
  const rowSelector = 'tbody tr,[role=row],[data-receipt-card],.semi-card,.order-card,.activity-item'
  let root = document, nodes
  if(kind==='wallet') {
    root=list(document,'[role=dialog],dialog,.semi-modal').find(el=>/计费历史|订单历史/.test(text(el)))
    if(!root || list(root,'input').some(i=>i.value.trim()))return null
    const number=/订单(?:编号|号)\s*[:：]?\s*([a-zA-Z0-9_-]{1,96})/
    const candidates=list(root,'div,li,article,section').filter(el=>number.test(text(el)) && time.test(text(el)) &&
      /Success|Pending|Refund|成功|待支付|退款|取消|失败|Failed|Cancelled/i.test(text(el)))
    nodes=candidates.filter(el=>!candidates.some(child=>child!==el && el.contains(child)))
  } else if (kind === 'activity') {
    const heading = pick(document,'h1,h2,h3,h4,[role=heading],.section-title',/^最近活动$/)
    if (!heading) return null
    root=parentWith(heading.parentElement,el=>/总计|共\s*\d+/.test(text(el)) && time.test(text(el))) ||
      parentWith(heading.parentElement,el=>el.querySelector(rowSelector))
    if(!root)return null
    if(!list(root,rowSelector).length) {
      const titles=list(root,'p,span,div').filter(x=>!x.childElementCount && /^余额充值/.test(text(x)))
      nodes=titles.map(title=>parentWith(title,el=>root.contains(el) && el!==root &&
        time.test(text(el)) && /\+\s*[$＄]/.test(text(el))))
      if(nodes.some(x=>!x) || new Set(nodes).size!==nodes.length)return null
    }
  } else {
    const table = list(document,'table,[role=table]').find(t =>
      (kind === 'log' ? /详情|日志内容/ : /订单/).test(text(t.querySelector('thead,[role=row]'))))
    if (table) root = table.closest('main,section,[data-receipt-list],.semi-table-wrapper') || table.parentElement
    else root = list(document,'[data-receipt-list],main')[0] || document
  }
  const pager=kind==='wallet' && parentWith(pick(root,'span,p,div',/^显示第/),el=>root.contains(el) &&
    list(el,'button').filter(b=>!label(b) && b.querySelector('svg')).length===2)
  const arrows=pager?list(pager,'button').filter(b=>!label(b) && b.querySelector('svg')):[]
  const next = pick(root,buttons,/^(前往下一页|下一页|下页|Next|Next page|›|>)$/i) || arrows[1]
  const previous = pick(root,buttons,/^(前往上一页|上一页|上页|Previous|Previous page|‹|<)$/i) || arrows[0]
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
    } else if (text(combo)!=='充值' && !/日志类型\s*[:：]?\s*充值/.test(text(form))) return false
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
  const rows = []
  for (const node of nodes || list(root,rowSelector)) {
    if (!nodes && (node.closest('thead') || node.parentElement.closest(rowSelector))) continue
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
    } else if (kind === 'wallet') {
      const ref=line.match(/订单(?:编号|号)\s*[:：]?\s*([a-zA-Z0-9_-]{1,96})/)?.[1]
      const state=line.match(/Success|Pending|Refund\w*|成功|待支付|退款|取消|失败|Failed|Cancelled/i)?.[0]
      const quota=line.match(/额度\s*[:：]?\s*[$＄]\s*[\d.]+/)?.[0].replace(/^额度\s*[:：]?\s*/,'')
      const paid=line.match(/(?:支付|实付)(?:金额)?\s*[:：]?\s*(?:(?:USD|CNY)\s*)?[¥￥$＄]?\s*[\d.]+(?:\s*(?:USD|CNY))?/i)?.[0].replace(/^(?:支付|实付)(?:金额)?\s*[:：]?\s*/,'')
      rows.push({time:stamp,type:/订阅/.test(line)?'订阅':'余额',reference:ref,state,details:quota||'',paid})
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
  const slice=info.match(/显示第\s*(\d+)\s*[-–—至]\s*(\d+)\s*条\s*[,，]?\s*共\s*(\d+)/)
  const count=info.match(/(?:总计|共)\s*[:：]?\s*(\d+)\s*(?:条|笔|个)|(?:\/|of)\s*(\d+)\s*(?:条|笔|个)/i)
  const total=slice?Number(slice[3]):count?Number(count[1]||count[2]):null
  if(slice && Number(slice[2])-Number(slice[1])+1!==rows.length)return null
  const parts=info.match(/第?\s*(\d+)\s*页?\s*(?:\/|共)\s*(\d+)\s*页/)
  const pageCount=parts?Number(parts[2]):null
  const explicit=Number(text(list(root,'[aria-current=page],.semi-page-item-active,.pagination .active')[0]) ||
    parts?.[1] || info.match(/第\s*(\d+)\s*页/)?.[1] || 0)
  const pageSize=Number(info.match(/(?:每页|page size)\s*[:：]?\s*(\d+)/i)?.[1] ||
    info.match(/(\d+)\s*条\s*\/\s*页/)?.[1] || 0)
  const start=slice?Number(slice[1])-1:0
  const page=explicit || (slice && start>0 && pageSize && start%pageSize===0?start/pageSize+1:
    disabled(previous) && start===0?1:0)
  const selected=filter && list(filter,'select').map(el=>el.selectedOptions[0]?.textContent.trim())
  const matches=kind!=='log' || !!filter && (selected.includes('充值') || text(combo)==='充值' || /日志类型\s*[:：]?\s*充值/.test(text(filter)))
  const restricted=filter && list(filter,'input:not([type=password])').some(i=>!dates.includes(i) && i.value.trim())
  const unrestricted=kind!=='wallet' && (kind==='log' ? matches && !restricted && !dates.some(d=>d.value) && /全部时间|不限时间|全部日期/.test(text(filter)) :
    !list(root,'[type=search]').some(el=>el.value.trim()) &&
    !list(root,'select').some(el=>el.value && !/全部|所有/.test(text(el.selectedOptions[0]))))
  return {page,start:slice?start:null,total,pageCount,more:!disabled(next),matches:matches && selectedRange && !restricted && (kind==='log'||kind==='wallet'||unrestricted),unrestricted,rows}
}
