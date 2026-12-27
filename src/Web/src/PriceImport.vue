<script setup lang="ts">
import {ask} from './confirm'
import {computed,ref,shallowRef,onBeforeUnmount,watch} from 'vue'
import {call,refresh,wallets,error,columns,labels,toast,money,type Quote,type Rates} from './store'
import Sheet from './Sheet.vue'
import Icon from './Icon.vue'
type Change={company:string;channel:string|null;chooseChannel:boolean;review:boolean;name:string;category:string;before:Quote|null;after:Quote|null;status:string;note:string|null;selectable:boolean}
type Result={added:number;filled:number;updated:number;skipped:number}
type Plan={id:string;invalid:number;rows:Change[]}
const props=defineProps<{fixed?:string}>()
const accounts=computed(()=>wallets.value.filter(w=>w.provider.state==='active'&&['New API','sub2api 账户'].includes(w.available?.remote?.kind||'')&&(!props.fixed||w.provider.id===props.fixed)))
const shown=ref(false),provider=ref(''),address=ref(''),busy=ref(''),query=ref(''),filter=ref('全部')
const plan=shallowRef<Plan>(),checked=ref(new Set<number>())
const account=computed(()=>accounts.value.find(w=>w.provider.id===provider.value))
const rows=computed(()=>plan.value?.rows.map((r,i)=>({...r,i}))||[])
const visible=computed(()=>rows.value.filter(r=>(filter.value==='全部'||filter.value===r.status)&&
 (r.name+' '+r.category+' '+r.company+' '+(r.channel??'')).toLowerCase().includes(query.value.trim().toLowerCase())))
const statuses=computed(()=>[...new Set(rows.value.map(r=>r.status))])
const options=computed(()=>visible.value.filter(r=>r.selectable&&!r.chooseChannel&&!r.review))
const all=computed(()=>options.value.length>0&&options.value.every(r=>checked.value.has(r.i)))
const updates=computed(()=>rows.value.filter(r=>r.status==='更新'&&checked.value.has(r.i)).length)
const canRead=computed(()=>!busy.value&&(!!address.value||!!account.value))
const expanded=ref(new Set<string>())
const groups=computed(()=>{
 const map=new Map<string,typeof visible.value>()
 for(const row of visible.value){
  if(!map.has(row.company))map.set(row.company,[])
  map.get(row.company)!.push(row)
 }
 return [...map]
})
function toggle(name:string){
 if(expanded.value.has(name))expanded.value.delete(name)
 else expanded.value.add(name)
}
watch([query,filter,plan],()=>{expanded.value=new Set(visible.value.length<=50?groups.value.map(([name])=>name):[])})
let generation=0
function reset(){
 generation++
 plan.value=undefined;query.value='';filter.value='全部';checked.value.clear();error.value=''
}
function invalidate(){
 if(plan.value)void call('closeModelPrices')
 reset()
}
function release(){
 if(shown.value)void call('closeModelPrices')
 shown.value=false;reset();busy.value=''
}
onBeforeUnmount(release)
function close(){if(!busy.value||busy.value==='读取')release()}
function open(){
 provider.value=props.fixed||accounts.value[0]?.provider.id||''
 address.value='';shown.value=true
}
function choose(i:number){
 if(checked.value.delete(i))return
 const row=rows.value[i]
 if(row.chooseChannel)for(const n of checked.value)if(rows.value[n].name===row.name)checked.value.delete(n)
 checked.value.add(i)
}
function toggleAll(){
 const clear=all.value
 for(const r of options.value)if(clear)checked.value.delete(r.i);else checked.value.add(r.i)
}
function message(r:Result){return '已新增 '+r.added+' 个，补价 '+r.filled+' 个，更新 '+r.updated+' 个'}
async function read(){
 if(!canRead.value)return
 reset()
 const n=generation
 busy.value='读取'
 try{
  const data=await call<Plan>('modelPrices',{provider:address.value?'':provider.value,address:address.value||null})
  if(n!==generation)return
  plan.value=data
 }catch(e){
  if(n===generation&&e instanceof Error&&e.name!=='AbortError')error.value=e.message
 }finally{if(n===generation)busy.value=''}
}
async function apply(){
 if(!plan.value||!checked.value.size||busy.value)return
 if(rows.value.some(r=>r.review&&checked.value.has(r.i))&&!await ask('所选报价包含只能按标准价格估算的模型。长效缓存差价或独立推理倍率不会计入本地估算，确认导入标出的标准价格？'))return
 if(updates.value&&!await ask('将替换 '+updates.value+' 个模型的报价。站点提供阶梯或峰谷时会替换该模型的高级规则。已有价格组和历史费用不变。确认更新？'))return
 busy.value='保存';error.value=''
 try{
  const result=await call<Result>('importPrices',{id:plan.value.id,selection:[...checked.value]})
  await refresh();release();toast(message(result))
 }catch(e){if(e instanceof Error)error.value=e.message}
 finally{busy.value=''}
}
function rules(q:Quote|null){
 const result:{title:string;prices:Rates|null;factor?:string}[]=[]
 if(!q)return result
 if(q.above)result.push({title:'输入 > '+q.threshold?.toLocaleString()+' Token',prices:q.above})
 for(const s of q.additional??[])result.push({title:'输入 > '+s.threshold.toLocaleString()+' Token',prices:s.prices})
 if(q.peak||q.peakFactor!=null){
  const clock=(n:number)=>String(Math.floor(n/60)).padStart(2,'0')+':'+String(n%60).padStart(2,'0')
  const title=q.hours&&q.weekdays?
   (q.weekdays.length===7?'每天':'周'+q.weekdays.map(d=>'一二三四五六日'[d-1]).join('、'))+' '+(q.hours.length===24?'全天':q.hours.join('、')+' 时'):
   '每天 '+clock(q.startMinute!)+' 至 '+clock(q.endMinute!)+' 前'
  result.push({title:'峰谷 · '+title,prices:q.peak??null,factor:q.peakFactor??undefined})
 }
 return result
}
</script>
<template>
<div class="row import-buttons">
 <button type="button" :class="{link:fixed}" @click="open()"><Icon v-if="!fixed" name="down" :size="15"/>{{fixed?'预览与更新':'远程导入'}}</button>
</div>
<Teleport to="body">
 <Sheet v-if="shown" :locked="!!busy&&busy!=='读取'" class="import-window" title="远程导入模型原价" @close="close">
  <form class="stack" @submit.prevent="read()">
   <div class="row wrap">
    <label v-if="accounts.length" class="source">已绑定账户
     <select :disabled="!!busy||!!address" v-model="provider" @change="invalidate" aria-label="报价来源">
      <option v-for="a in accounts" :value="a.provider.id" :key="a.provider.id">{{a.provider.name}} · {{a.available!.remote!.kind==='sub2api 账户'?'sub2api':a.available!.remote!.kind}}</option>
     </select>
    </label>
    <label class="grow">中转站网址{{accounts.length?'（可选）':''}}
     <input type="url" :required="!account" :disabled="!!busy" placeholder="https://example.com 或 https://example.com/pricing" v-model.trim="address" @input="invalidate" aria-label="中转站网址"/>
    </label>
    <button v-if="address" type="button" class="link clear" :disabled="!!busy" @click="address='';invalidate()">清空网址</button>
   </div>
   <small>{{address||!accounts.length?'通过 New API 兼容的公开价格接口读取，不发送账户凭据。':'网址留空使用已绑定账户。填写其他中转站网址后，仅匿名读取该站点的公开价格。'}}</small>
   <div class="spread wrap">
    <small>USD / 百万 Token · 不含分组倍率 · 仅手动获取</small>
    <div v-if="!busy" class="row wrap">
     <button :disabled="!canRead">{{plan?'重新读取':'预览原价'}}</button>
    </div>
    <span v-else role="status">正在{{busy}}模型原价…</span>
   </div>
  </form>
  <p v-if="!plan&&!busy" class="hint">先预览并筛选，再勾选需要的模型。导入仅修改模型池，已有价格组和历史账单保持不变。</p>
  <template v-if="plan">
   <div class="spread wrap">
    <div class="row wrap">
     <input v-model="query" type="search" aria-label="搜索远程模型" placeholder="搜索模型或分组"/>
     <select v-model="filter" aria-label="按导入状态筛选"><option>全部</option><option v-for="s in statuses" :key="s">{{s}}</option></select>
    </div>
    <small>匹配 {{visible.length}} / {{rows.length}} 条报价{{plan.invalid?' · 另有 '+plan.invalid+' 行无效':''}}</small>
   </div>
   <small v-if="rows.some(r=>r.chooseChannel)" class="warning">同名模型有多种渠道报价，需逐个选定渠道，全选会跳过这些模型。</small>
   <small v-if="rows.some(r=>r.review)" class="warning">标有「仅标准原价」或「仅普通缓存」的模型需单独勾选，全选会跳过这些报价。</small>
   <div class="table prices" :key="query+filter" >
    <table v-if="visible.length">
     <thead><tr>
      <th><input type="checkbox" aria-label="全选筛选结果" :checked="all" :disabled="!options.length||!!busy" @change="toggleAll"/></th>
      <th>模型 / 分组</th><th v-for="n in labels">{{n}}</th><th>导入状态</th>
     </tr></thead>
     <tbody v-for="([name,list]) in groups" :key="name">
      <tr><th colspan="7" class="company"><button class="plain" type="button" :aria-expanded="expanded.has(name)" @click="toggle(name)">{{expanded.has(name)?'▾':'▸'}}　{{name}}　{{list.length}} 条报价</button></th></tr>
      <template v-if="expanded.has(name)"><template v-for="r in list" :key="r.i"><tr :class="{selected:checked.has(r.i)}">
      <td><input v-if="r.selectable" type="checkbox" :checked="checked.has(r.i)" @change="choose(r.i)" :aria-label="'选择 '+r.name+(r.chooseChannel?' '+r.channel:'')" :disabled="!!busy"/></td>
      <th :title="r.name">{{r.name}}<small>{{r.category}}</small><small v-if="r.channel" :class="{warning:r.chooseChannel}">{{r.channel}}</small></th>
      <td v-for="key in columns" :key="key"><small v-if="r.status==='更新'">{{money(r.before?.prices[key],'')}}</small>{{money(r.after?.prices[key],'')}}</td>
      <td><b :class="{warning:r.status==='跳过'}">{{r.status}}</b><small v-if="r.note" :class="{warning:r.review}">{{r.note}}</small></td>
     </tr>
     <template v-if="r.status==='更新'">
      <tr v-for="step in rules(r.before)" class="rule old"><td></td><th>原 · {{step.title}}</th><td v-if="step.factor!=null" colspan="4">各档原价 × {{step.factor}}</td><template v-else><td v-for="k in columns">{{money(step.prices?.[k],'')}}</td></template><td>本地旧价</td></tr>
     </template>
     <tr v-for="step in rules(r.after)" class="rule" :class="{selected:checked.has(r.i)}"><td></td><th>{{step.title}}</th><td v-if="step.factor!=null" colspan="4">各档原价 × {{step.factor}}</td><template v-else><td v-for="k in columns">{{money(step.prices?.[k],'')}}</td></template><td>{{r.status==='相同'?'现有规则':'拟写入规则'}}</td></tr>
     </template></template></tbody>
    </table>
    <div class="empty" v-else>没有符合筛选条件的模型</div>
   </div>
   <small>更新行上方为本地旧价，下方为拟写入原价。分时按账务时间，金额最多显示四位小数，导入保留原精度。已有价格组和历史账单不变。</small>
   <div class="spread wrap commit">
    <span>已选 {{checked.size}} 个，其中更新 {{updates}} 个</span>
    <div class="row"><button type="button" @click="close" :disabled="!!busy">关闭</button>
     <button type="button" class="primary" @click="apply" :disabled="!!busy||!checked.size">导入所选原价</button>
    </div>
   </div>
  </template>
 </Sheet>
</Teleport>
</template>
<style scoped>
.prices .company button{display:flex;justify-content:flex-start;width:100%;font-weight:650;color:var(--accent)}
.prices .company{background:var(--bg)}

.import-buttons{gap:6px;flex-wrap:wrap}
.import-window{width:min(960px,95vw);overflow-wrap:anywhere}
.import-window .spread:first-child{padding-bottom:10px}
.import-window form{gap:11px}
.source select{width:225px}
.import-window .clear{align-self:end}
.hint,.summary{border-radius:10px;padding:14px;background:var(--bg);line-height:1.7}
.summary{background:var(--soft);color:var(--accent)}
.prices{max-height:36vh;overscroll-behavior:contain;scrollbar-gutter:stable}
.prices td,.prices th{font-variant-numeric:tabular-nums;padding:10px 8px}
.prices th:nth-child(2),.prices :is(th,td):last-child{text-align:left;max-width:210px;white-space:normal;overflow-wrap:anywhere}
.prices :is(td,th):first-child{width:34px;text-align:center}
.prices thead th{z-index:1}
.prices tbody th{text-align:left;font-weight:600}
.prices small{font-weight:400}
.prices .rule :is(td,th){font-size:12px;padding-block:5px;white-space:normal;overflow-wrap:anywhere}
.prices .old{color:var(--muted)}
.prices .selected{background:var(--soft)}
.commit{position:sticky;bottom:-24px;padding:12px 0;background:var(--surface);border-top:1px solid var(--line)}
</style>

