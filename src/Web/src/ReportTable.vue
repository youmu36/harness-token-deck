<script setup lang="ts">
import {computed,nextTick,ref,watch} from 'vue'
import {groupPrice,label,vendor,hidden,type Report,type Totals} from './store'
import {Budget,compareMoney,useRead,type Drill} from './reports'
import Breakdown from './Breakdown.vue'
export type Detail={revision:number;page:number;more:boolean;rows:Report['models'];keys:string[];matched:number;total:number}
const p=defineProps<{kind:'models'|'periods'|'hours';report:Report;args:{device?:string|null};cache:Budget<Detail>;day?:string;drill?:Drill}>()
const emit=defineEmits<{stale:[];back:[];apply:[v:Drill]}>()
const controls=defineModel<{search:string;sort:string;column:string;desc:boolean;page:number;top:number}>({required:true})
const q=computed(()=>controls.value)
const {data,loading,cancel,read}=useRead<Detail>('details')
const table=ref<InstanceType<typeof Breakdown>>()
const name=computed(()=>p.kind==='models'?'模型':p.kind==='hours'?'时段':'日期')
const combined=computed(()=>p.args.device==='all')
const caption=computed(()=>p.args.device?(p.drill?.model??p.drill?.groupId??p.drill?.provider)||'未共享或未归属':p.drill?.model??(p.drill?.groupId!=null?(p.drill.groupId?label(groupPrice(p.drill.groupId)):'未归属组'):vendor(p.drill?.provider)?.provider.name||'未归属供应商'))
const sortOptions=computed(()=>({name:'名称',total:'总 Token',fresh:'新增输入',output:'输出',read:'缓存读取',...(combined.value?{}:{rate:'命中率',tps:'吞吐 TPS'}),USD:'费用 · USD',CNY:'费用 · CNY'}))
function reset(){Object.assign(q.value,{search:'',column:'',sort:'name',desc:false,page:0,top:0})}
watch(()=>[q.value.search,q.value.column,q.value.sort,q.value.desc,p.drill,p.day],()=>{q.value.page=0;q.value.top=0})
watch(()=>q.value.page,()=>q.value.top=0)
const query=computed(()=>JSON.stringify({...p.args,table:p.kind,revision:p.report.revision,detailDay:p.day||null,
 ...(p.kind==='models'?{page:q.value.page,search:q.value.search,sort:q.value.sort,desc:q.value.desc,column:q.value.column,
 withinGroup:p.drill?.groupId,withinModel:p.drill?.model,withinProvider:p.drill?.provider}:{})}))
watch([query,hidden],([key],old,cleanup)=>{
 if(hidden.value||p.kind==='periods')return
 const args=JSON.parse(key)
 const cacheKey=JSON.stringify({...args,request:undefined})
 const hit=p.cache.get(cacheKey)
 const previous=old?.[0]&&JSON.parse(old[0])
 cancel(!previous||previous.request===args.request||previous.page!==args.page||previous.detailDay!==args.detailDay)
 if(hit){data.value=hit;return}
 const timer=setTimeout(()=>read({...args,period:undefined,request:undefined},r=>{
  if(r.revision!==p.report.revision){emit('stale');return false}
  if(p.kind==='models'&&r.page!==q.value.page){q.value.page=r.page;return false}
  p.cache.set(cacheKey,r);return true
 }),previous&&args.search!==previous.search?180:0)
 cleanup(()=>clearTimeout(timer))
},{immediate:true})
const result=computed(()=>{
 if(p.kind==='models')return data.value
 const rows=p.kind==='periods'?p.report.periods:data.value?.rows
 if(!rows)return
 const {search,column,sort,desc,page}=q.value
 const all=Object.entries(rows)
 const matches=all.filter(([k,t])=>k.includes(search.trim())&&(!column||(column==='cache'?t.rate!=null:column==='missing'?t.unknown:t.cost[column]!=null)))
 const value=(k:string,t:Totals)=>sort==='name'?k:!t.count?null:sort==='USD'||sort==='CNY'?t.cost[sort]:sort==='read'&&!t.cacheSamples?null:t[sort as keyof Totals]
 matches.sort(([a,t],[b,u])=>{
  const x=value(a,t),y=value(b,u)
  if(x==null||y==null)return Number(x==null)-Number(y==null)||a.localeCompare(b)
  const order=sort==='name'?a.localeCompare(b):compareMoney(String(x),String(y))
  return (desc?-order:order)||a.localeCompare(b)
 })
 const slice=matches.slice(page*25,page*25+25)
 return {total:all.length,matched:matches.length,keys:slice.map(([key])=>key),rows:Object.fromEntries(slice),more:matches.length>(page+1)*25}
})
watch(result,v=>{if(v&&q.value.page*25>=v.matched&&q.value.page>0)q.value.page=0})
function position(){const el=table.value?.$el as HTMLElement|undefined;if(el)el.scrollTop=q.value.top}
watch([result,table],()=>nextTick(position),{immediate:true})
</script>
<template>
<div class="stack">
 <div class="row wrap" v-if="drill"><b>{{caption}}</b><button class="link" @click="emit('back')">返回概览</button><button @click="emit('apply',drill)">应用到整页</button></div>
 <div class="row wrap">
  <input type="search" maxlength="256" :aria-label="name+'表搜索'" :placeholder="'搜索'+name" v-model="q.search"/>
  <select :aria-label="name+'表列筛选'" v-model="q.column"><option value="">全部记录</option><option value="missing">有未计价</option><option v-if="!combined" value="cache">有命中率</option><option>USD</option><option>CNY</option></select>
  <select :aria-label="name+'表排序'" v-model="q.sort"><option v-for="(text,k) in sortOptions" :value="k">{{k==='name'?name:text}}</option></select>
  <button @click="q.desc=!q.desc">{{q.desc?'降序 ↓':'升序 ↑'}}</button><button class="link" @click="reset">重置表格</button>
  <small v-if="result">表内 {{result.matched}} / 范围 {{result.total}}</small><small v-if="loading" role="status">更新中…</small>
 </div>
 <template v-if="result">
  <div v-if="!result.matched" class="empty">无匹配记录 · {{[drill&&caption,q.search,q.column].filter(Boolean).join(' / ')||'该时段无可用明细'}}</div>
  <Breakdown v-else :combined="combined" :remote="!!args.device" ref="table" :rows="result.rows" :ordered="result.keys" :title="name" @scroll="q.top=($event.target as HTMLElement).scrollTop"/>
  <div class="row" v-if="q.page||result.more"><button :disabled="!q.page||loading" @click="q.page--">上一页</button>第 {{q.page+1}} 页<button :disabled="!result.more||loading" @click="q.page++">下一页</button></div>
 </template>
</div>
</template>
<style scoped>.row b{overflow-wrap:anywhere}input{max-width:185px}</style>
