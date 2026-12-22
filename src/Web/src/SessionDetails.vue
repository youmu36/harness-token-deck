<script setup lang="ts">
import {computed,ref,watch} from 'vue'
import {hidden,amounts,date,num,state} from './store'
import {normalized,useRead,type Filter} from './reports'
type Cost={tokens:number;count:number;unknown:number;first:number;last:number;cost:Record<string,string>}
type Session=Cost&{source:string;day:string;serial:number;branches:Record<string,Cost>}
type Page={from:string;to:string;more:boolean;sessions:Session[];unassigned:number}
const props=defineProps<{filter:Filter;refresh:number;range:string[]}>()
const {data:report,read,cancel,loading}=useRead<Page>('sessionCosts')
const page=ref(0)
const scope=computed(()=>JSON.stringify([normalized(props.filter),props.range,state.settings.offset,props.refresh]))
watch(scope,()=>{page.value=0;cancel()},{flush:'sync'})
watch([scope,page,hidden],(_,__,cleanup)=>{
 if(hidden.value)return
 cancel()
 const timer=setTimeout(()=>read({...normalized(props.filter),page:page.value}),100)
 cleanup(()=>clearTimeout(timer))
},{immediate:true})
</script>
<template>
<section class="panel stack">
 <div class="spread wrap"><h2>会话明细</h2><small v-if="report">{{report.from}} 至 {{report.to}} · 按请求发生日统计已提交的本地估算</small></div>
 <div v-if="loading" class="empty" role="status">正在按会话和分支汇总…</div>
 <template v-else-if="report">
  <small v-if="report.unassigned" class="warning">{{num(report.unassigned)}} 笔补采或旧记录缺少会话归属，仅计入概览。</small>
  <div v-if="!report.sessions.length" class="empty">所选日期和筛选条件下没有可归属的会话。</div>
  <details v-for="s in report.sessions" :key="[s.source,s.day,s.serial,page].join('/')">
   <summary><span><b>{{s.source}} · 会话 {{s.serial}}</b>　{{s.day}}　<small>{{Object.keys(s.branches).length}} 个分支 · {{num(s.tokens)}} Token</small></span>
    <strong>{{amounts(s.cost)}} <small v-if="s.unknown">{{s.unknown}} 笔未定价</small></strong>
   </summary>
   <div class="spread wrap" v-for="(b,no) in s.branches" :key="no">
    <b>分支 {{no}}</b><small>{{date(b.first)}} – {{date(b.last)}}</small>
    <span>{{num(b.count)}} 笔 · {{num(b.tokens)}} Token</span>
    <span>{{amounts(b.cost)}} <small v-if="b.unknown">{{b.unknown}} 笔未定价</small></span>
   </div>
  </details>
  <div v-if="page||report.more" class="row"><button :disabled="!page" @click="page--">上一页</button>第 {{page+1}} 页<button :disabled="!report.more" @click="page++">下一页</button></div>
 </template>
</section>
</template>
<style scoped>
details{border:1px solid var(--line);border-radius:12px;overflow:hidden;font-variant-numeric:tabular-nums}
summary{padding:14px 18px;cursor:pointer;display:flex;gap:14px;align-items:center;line-height:1.6}
summary::before{content:'▸';color:var(--muted)}details[open] summary{margin:0}details[open] summary::before{content:'▾'}
summary span{flex:1}summary small{font-weight:400;margin-top:4px}
summary:hover,details[open] summary{background:var(--soft)}strong{font-size:20px;text-align:right;color:var(--accent)}
details div{padding:12px 18px;border-top:1px solid var(--line)}
</style>
