<script setup lang="ts">
import {computed,ref,watch,nextTick} from 'vue'
import {hidden,amounts,date,num,state,pct,speed,type SessionInfo} from './store'
import {normalized,useRead,type Filter} from './reports'
type Cost={tokens:number;count:number;unknown:number;first:number;last:number;cost:Record<string,string>}
type Session=Cost & Pick<SessionInfo,'started'|'state'|'model'|'rate'|'tps'|'basis'|'averageTps'|'averageBasis'> &
  {source:string;day:string;serial:number;branches:Record<string,Cost>}
type Page={from:string;to:string;more:boolean;sessions:Session[];unassigned:number}
const props=defineProps<{filter?:Filter;refresh:number;range?:string[];source?:string;rolling?:boolean;minute?:number}>()
const ledger=!!props.source
const {data:report,read,cancel,loading}=useRead<Page>(ledger?'usageSessions':'sessionCosts')
const page=ref(0),top=ref<HTMLElement>(),opened=ref(new Set<string>())
const sessionKey=(s:Session)=>[s.source,s.day,s.serial,s.started,page.value].join('/')
function toggle(event:Event,s:Session){
 const key=sessionKey(s)
 if((event.target as HTMLDetailsElement).open)opened.value.add(key)
 else opened.value.delete(key)
}
watch(page,()=>opened.value.clear(),{flush:'sync'})
const query=computed(()=>props.filter?normalized(props.filter):{source:props.source,rolling:!!props.rolling})
const scope=computed(()=>JSON.stringify([query.value,props.range,state.settings.offset,
  props.filter?.categories.length?state.catalogRevision:null]))
watch(scope,()=>{page.value=0;opened.value.clear();cancel()},{flush:'sync'})
watch([scope,page,hidden,()=>props.refresh,()=>props.minute],(_,old,cleanup)=>{
 if(hidden.value)return
 cancel(old?.[0]!==scope.value||old?.[1]!==page.value)
 const timer=setTimeout(()=>read({...query.value,page:page.value},data=>{
   if(page.value&&data.sessions.length===0){page.value--;return false}
   return true
 }),90)
 cleanup(()=>clearTimeout(timer))
},{immediate:true})
async function turn(by:number){
 page.value+=by
 await nextTick()
 top.value?.scrollIntoView({block:'start'})
 top.value?.focus({preventScroll:true})
}
</script>
<template>
<section ref="top" class="stack session-details" :class="{panel:!ledger}" tabindex="-1" :aria-busy="loading">
 <div class="spread wrap">
  <h2 v-if="!ledger">会话明细</h2>
  <small v-if="report">{{ledger?(rolling?'近 24 小时':'今天'):report.from+' 至 '+report.to}} · 仅汇总范围内的请求，保留会话起始时间</small>
  <small v-if="report?.more||page">每页 25 个会话</small>
 </div>
 <div v-if="loading&&!report" class="empty" role="status">正在读取会话…</div>
 <template v-if="report">
  <small v-if="report.unassigned" class="warning">{{num(report.unassigned)}} 笔补采或旧记录缺少会话归属，仅计入概览。</small>
  <div v-if="!report.sessions.length" class="empty">此范围内没有可归属的会话。</div>
  <details v-for="s in report.sessions" :key="sessionKey(s)" @toggle="toggle($event,s)">
   <summary>
    <span class="title"><b>{{ledger?'':s.source+' · '}}会话 {{s.serial}}</b><span class="model" :title="s.model">{{s.model}}</span>
     <small>{{date(s.started,true)}} 开始</small><span class="badge">{{s.state}}</span>
    </span>
    <span class="measure">
     <span>会话命中率 <b>{{pct(s.rate)}}</b></span>
     <span title="最近三个有输出分钟，≈ 表示含估算">TPS <b>{{speed(s)}}</b></span>
     <span>平均 TPS <b>{{speed({tps:s.averageTps,basis:s.averageBasis})}}</b></span>
     <span><b>{{num(s.tokens)}}</b> Token</span>
     <span>{{num(s.count)}} 笔 · {{Object.keys(s.branches).length}} 个分支</span>
    </span>
    <span class="price"><small>估算{{s.unknown?'小计':'成本'}}</small><strong>{{amounts(s.cost,10)}}</strong>
     <small class="warning" v-if="s.unknown">{{s.unknown}} 笔未定价</small>
    </span>
   </summary>
   <template v-if="opened.has(sessionKey(s))">
   <div class="spread wrap" v-for="(b,no) in s.branches" :key="no">
    <b>分支 {{no}}</b><small>{{date(b.first)}} – {{date(b.last)}}</small>
    <span>{{num(b.count)}} 笔 · {{num(b.tokens)}} Token</span>
    <span>{{amounts(b.cost,10)}} <small v-if="b.unknown">{{b.unknown}} 笔未定价</small></span>
   </div>
   </template>
  </details>
  <div v-if="page||report.more" class="row pagination" role="navigation" aria-label="会话翻页"><button :disabled="!page||loading" @click="turn(-1)">上一页</button>
   <span aria-live="polite">第 {{page+1}} 页</span><button :disabled="!report.more||loading" @click="turn(1)">下一页</button></div>
 </template>
</section>
</template>
<style scoped>
.session-details{scroll-margin-top:calc(var(--warning-height,0px) + var(--scope-height,0px) + 16px);outline:none}
.session-details:not(.panel){padding-top:8px}
details{border:1px solid var(--line);border-radius:12px;overflow:hidden;font-variant-numeric:tabular-nums}
summary{padding:14px 18px;cursor:pointer;display:grid;grid-template-columns:auto minmax(0,1fr) auto;gap:6px 14px;align-items:center;line-height:1.6}
summary::before{content:'▸';color:var(--muted);grid-row:span 2}
details[open] summary{margin:0}details[open] summary::before{content:'▾'}
.title,.measure{display:flex;gap:4px 16px;align-items:baseline;flex-wrap:wrap}
.model{overflow:hidden;text-overflow:ellipsis;white-space:nowrap;max-width:min(260px,100%)}
.measure{font-size:13px;color:var(--muted)}
.measure b{color:var(--ink)}
.price{grid-column:3;grid-row:1/3;text-align:right;max-width:220px;overflow-wrap:anywhere}
.price strong{display:block;font-size:18px;color:var(--accent)}
summary:hover,details[open] summary{background:var(--soft)}
details div{padding:12px 18px;border-top:1px solid var(--line)}
.pagination{justify-content:center}
@media(max-width:920px){summary{gap:6px 10px;padding:12px}.measure{grid-row:2;grid-column:2/4}.price{grid-row:1;max-width:145px}.title{gap:3px 10px}}
</style>
