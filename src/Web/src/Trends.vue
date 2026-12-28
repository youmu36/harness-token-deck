<script setup lang="ts">
import {computed,ref,watch,toRefs} from 'vue'
import {type Report,type Totals,money,num,pct,date,groupPrice,label,vendor,catalog,wallets} from './store'
import {type Drill,sumMoney,compareMoney} from './reports'
const p=defineProps<{report:Report;theme:string;options:{unit:string;moving:boolean;dimension:string;expanded:boolean;off:string[];active:number}}>()
const {unit,moving,dimension,expanded,off,active}=toRefs(p.options)
const emit=defineEmits<{inspect:[value:Drill]}>()
const cost=computed(()=>p.theme==='成本')
const dates=computed(()=>Object.keys(p.report.periods))
const units=computed(()=>[...new Set([...Object.keys(p.report.total.cost),...Object.keys(p.report.providers).map(providerUnit).filter(Boolean)])])
function providerName(id:string){return p.report.dimensions?id||'未共享或未归属供应商':vendor(id)?.provider.name||'未归属供应商'}
function providerUnit(id:string){return p.report.dimensions?.providers[id]??vendor(id)?.provider.currency??''}
const owners=computed(()=>new Map(catalog.versions.map(v=>[v.groupId,v.provider])))
function owner(id:string){return p.report.dimensions?.groups[id]??owners.value.get(id)??''}
function groupLabel(id:string){if(p.report.dimensions)return id||'未共享或未归属组';return id?label(groupPrice(id)):'未归属组'}
const current=computed(()=>units.value.includes(unit.value)?unit.value:units.value[0]||'USD')
const highlight=ref(''),equivalent=ref(false)
const palette=computed(()=>{
 const colors=new Map<string,string>()
 function put(key:string,index:number){
  colors.set(key,'hsl('+Math.round((208+index*137.508)%360)+' 62% var(--lightness))')
 }
 catalog.versions.forEach((v,i)=>put('g'+v.groupId,i))
 wallets.value.forEach((w,i)=>put('p'+w.provider.id,i))
 if(p.report.dimensions){
  Object.keys(p.report.groups).forEach((id,i)=>put('g'+id,i))
  Object.keys(p.report.providers).forEach((id,i)=>put('p'+id,i))
 }
 return colors
})
watch([dimension,current],()=>{off.value=[];expanded.value=false;active.value=-1})
const byProvider=computed(()=>dimension.value==='供应商')
const ids=computed(()=>Object.keys(p.report.groups))
const providerGroups=computed(()=>Object.groupBy(ids.value,owner))
const values=computed(()=>byProvider.value?p.report.providers:p.report.groups)
const rows=computed(()=>Object.entries(values.value).filter(([k,t])=>!cost.value||t.cost[current.value]!=null||
 providerUnit(byProvider.value?k:owner(k))===current.value).sort((a,b)=>(cost.value?compareMoney(b[1].cost[current.value]??'-1',a[1].cost[current.value]??'-1'):b[1].cacheSamples-a[1].cacheSamples)||a[0].localeCompare(b[0])))
function ink(k:string,provider=false){
 return palette.value.get((provider?'p':'g')+k)||'var(--muted)'
}
const shares=computed(()=>{
 const sum=Number(p.report.total.cost[current.value])
 let offset=0
 return ids.value.map(id=>({id,amount:p.report.groups[id].cost[current.value]})).filter(x=>Number(x.amount)>0)
 .sort((a,b)=>compareMoney(b.amount,a.amount)).map(x=>{
  const percent=Number(x.amount)*100/sum,start=offset
  offset+=percent
  return {...x,percent,start,color:ink(x.id)}
 })
})
const components=computed(()=>['普通输入','缓存读取','缓存写入','输出'].map((name,i)=>({name,value:p.report.dimensions?.components[current.value]?.[i]??sumMoney(ids.value
 .filter(k=>p.report.groups[k].cost[current.value]!=null).map(id=>p.report.groups[id].components[i]))})))
const ranking=computed(()=>p.report.ranking[current.value]??[])
const partial=computed(()=>p.report.to>=date(Date.now(),true).slice(0,10))
const daily=computed(()=>dates.value.map(day=>{
 const missing=p.report.missingByDay[day]||[]
 const v=p.report.periods[day].cost[current.value]
 return partial.value&&day===p.report.to||missing.includes(current.value)||missing.includes('')||v==null?null:v
}))
const valid=computed(()=>daily.value.filter(v=>v!=null))
const average=computed(()=>valid.value.length?sumMoney(valid.value,valid.value.length):null)
const description=computed(()=>cost.value?'已计价成本 · '+current.value:'加权缓存命中率 · %')
type Value=string|number|null
function point(keys:string[],day:string):Value{
 let read=0,covered=0
 const amounts:string[]=[]
 for(const id of keys){
  const v=p.report.trends[id]?.[day]
  if(!v)continue
  if(cost.value){
   const amount=v.cost?.[current.value]
   if(amount!=null){if(keys.length===1)return amount;amounts.push(amount)}
  }else{read+=v.read||0;covered+=v.covered||0}
 }
 return cost.value?(amounts.length?sumMoney(amounts):null):covered?read*100/covered:null
}
const series=computed(()=>{
 const points=dates.value.map(day=>cost.value?p.report.periods[day].cost[current.value]??null:p.report.periods[day].rate)
 const lines:{id:string;name:string;color:string;points:Value[];caption:string;dash:string}[]=[]
 if(!dimension.value||!cost.value)lines.push({id:'total',name:'合计',color:'var(--accent)',points,caption:'',dash:''})
 if(!dimension.value&&cost.value&&moving.value){
  lines.push({id:'average',name:'7 日均线',color:'var(--warn)',caption:'仅连续 7 日',dash:'7 4',points:daily.value.map((_,i)=>{
   const slice=daily.value.slice(i-6,i+1)
   return i<6||slice.some(x=>x==null)?null:sumMoney(slice as string[],7)
  })})
 }
 if(dimension.value){
  const count=cost.value?5:3
  const shown=expanded.value?rows.value:rows.value.slice(0,count)
  function add(k:string,t:Totals|undefined,keys:string[],i:number){
   const merged=keys.map(id=>p.report.groups[id])
   const amounts=merged.map(row=>row.cost[current.value]).filter(v=>v!=null)
   const amount=t?.cost[current.value]??(amounts.length?sumMoney(amounts):null),sum=p.report.total.cost[current.value]
   const covered=merged.reduce((n,t)=>n+t.covered,0)
   const rate=covered?100*merged.reduce((n,t)=>n+t.read,0)/covered:null
   const name=!t?'其余合并':byProvider.value?providerName(k):groupLabel(k)
   lines.push({id:t?'item'+k:'others',name,color:t?ink(k,byProvider.value):'var(--muted)',
    points:dates.value.map(d=>point(keys,d)),dash:['','6 3','2 3','9 3 2 3'][i%4],
    caption:cost.value?money(amount,current.value)+(Number(sum)>0&&amount!=null?' · '+pct(100*Number(amount)/Number(sum)):''):pct(rate)})
  }
  const keys=(k:string)=>byProvider.value?providerGroups.value[k]||[]:[k]
  shown.forEach(([k,t],i)=>add(k,t,keys(k),i))
  if(!expanded.value&&rows.value.length>count)add('',undefined,rows.value.slice(count).flatMap(([k])=>keys(k)),count)
 }
 return lines
})
const visible=computed(()=>series.value.filter(s=>!off.value.includes(s.id)))
const scale=computed(()=>{
 let min=Infinity,max=-Infinity
 for(const s of visible.value)for(const v of s.points)if(v!=null){min=Math.min(min,+v);max=Math.max(max,+v)}
 return !Number.isFinite(min)?{min:0,max:cost.value?1:100}:cost.value?{min:0,max:max||1}:{min:Math.max(0,Math.floor(min-1)),max:Math.min(100,Math.ceil(max+1))}
})
function x(n:number){return dates.value.length===1?410:86+650*n/Math.max(1,dates.value.length-1)}
function y(n:Value){return 214-188*(Number(n)-scale.value.min)/(scale.value.max-scale.value.min)}
const ticks=computed(()=>Array.from({length:5},(_,i)=>scale.value.min+i*(scale.value.max-scale.value.min)/4))
const lines=computed(()=>visible.value.map(s=>{
 const dots:number[]=[]
 const path=s.points.map((v,i)=>{
  if(v==null)return ''
  if(s.points[i-1]==null&&s.points[i+1]==null)dots.push(i)
  return (s.points[i-1]==null?'M':'L')+x(i)+' '+y(v)
 }).join(' ')
 return {...s,path,dots}
}))
function format(v:Value){return cost.value?money(v,current.value):pct(v)}
function move(e:MouseEvent){
 const svg=e.currentTarget as SVGSVGElement
 const m=svg.getScreenCTM()
 if(m)select(Math.round((new DOMPoint(e.clientX,e.clientY).matrixTransform(m.inverse()).x-86)*(dates.value.length-1)/650))
}
function select(i:number){active.value=Math.min(Math.max(i,0),dates.value.length-1)}
function toggle(id:string){highlight.value='';off.value=off.value.includes(id)?off.value.filter(v=>v!==id):[...off.value,id]}
const selectedDay=computed(()=>dates.value[active.value])
const emptyHint=computed(()=>!lines.value.length?'已隐藏所有曲线，点击图例恢复':
 !lines.value.some(s=>s.path.trim())?'此范围暂无可比样本':'')
const hint=computed(()=>emptyHint.value||(!selectedDay.value?'悬停或聚焦图表，按左右键逐日查看':
 selectedDay.value+' · '+visible.value.map(s=>s.name+' '+format(s.points[active.value])).join('　')))
</script>
<template>
<section class="panel stack graph">
 <div class="spread wrap"><h2>{{description}}</h2>
  <div class="row wrap">
   <select v-if="cost&&units.length" :value="current" @change="unit=($event.target as HTMLSelectElement).value" aria-label="分析币种"><option v-for="u in units">{{u}}</option></select>
   <div class="tabs"><button v-for="d in ['','供应商','价格组']" :aria-pressed="dimension===d" :class="{active:dimension===d}" @click="dimension=d">{{d?'按'+d:'总体'}}</button></div>
  </div>
 </div>
 <div v-if="cost" class="row wrap">
  <b>累计 {{money(report.total.cost[current],current)}}</b>
  <span>完整日均 {{money(valid.length===dates.length&&!partial?average:null,current)}}</span>
  <span>已计价活跃日均 {{money(average,current)}}</span>
  <small title="活跃日均只取有本币已知金额的完整日期，排除暂计、缺日和本币缺价。">{{valid.length}} / {{dates.length}} 日可比 · 全范围 {{report.total.unknown}} 笔未定价</small>
  <label v-if="!dimension" class="check"><input type="checkbox" v-model="moving"/>7 日移动平均</label>
 </div>
 <div v-else class="row wrap"><b>{{pct(report.total.rate)}}</b><span>{{report.total.cacheSamples}} / {{report.total.count}} 笔可核对</span>
  <span>读取 {{num(report.total.cacheSamples?report.total.read:null)}} · 新增 {{num(report.total.fresh)}} · 压缩 {{report.total.compact}} 次</span>
  <small>纵轴 {{scale.min}}% – {{scale.max}}%</small>
 </div>
 <div class="row wrap legends">
  <button v-for="s in series" :key="s.id" :aria-pressed="!off.includes(s.id)" @click="toggle(s.id)" @mouseenter="highlight=s.id" @mouseleave="highlight=''">
   <i :style="{background:s.color}"></i>{{s.name}} {{s.caption}}</button>
  <button class="link" v-if="dimension&&rows.length>(cost?5:3)" @click="expanded=!expanded">{{expanded?'收起其余':'展开其余'}}</button>
 </div>
 <svg class="trend" viewBox="0 0 770 252" tabindex="0" role="slider" :aria-label="description" :aria-valuenow="Math.max(0,active)" :aria-valuetext="hint" aria-valuemin="0" :aria-valuemax="dates.length-1"
 @mousemove="move" @mouseleave="active=-1" @focus="select(0)" @blur="active=-1" @keydown.left.prevent="select(active-1)" @keydown.right.prevent="select(active+1)" @keydown.home.prevent="select(0)" @keydown.end.prevent="select(dates.length-1)">
  <g v-for="n in ticks"><line x1="86" x2="736" :y1="y(n)" :y2="y(n)" stroke="var(--line)"/><text x="72" :y="y(n)+4" text-anchor="end">{{cost?money(n,''):num(n,2)+'%'}}</text></g>
  <template v-for="(day,i) in dates"><text v-if="i%Math.ceil(dates.length/7)===0" :x="x(i)" y="240" text-anchor="middle">{{day.slice(5)}}</text></template>
  <g v-for="s in lines" :key="s.id" :opacity="!highlight||highlight===s.id?1:.25">
   <path :d="s.path" :stroke="s.color" :stroke-dasharray="s.dash" stroke-width="2.5" fill="none"/>
   <circle v-for="i in s.dots" :cx="x(i)" :cy="y(s.points[i])" :fill="s.color" r="3.5"/>
   <circle v-if="s.points[active]!=null" :cx="x(active)" :cy="y(s.points[active])" :fill="s.color" r="4"/>
  </g>
  <line v-if="active>=0" :x1="x(active)" :x2="x(active)" y1="26" y2="214" stroke="var(--muted)" stroke-dasharray="4 4"/>
 </svg>
 <div class="readout" role="status" aria-atomic="true">
  <template v-if="selectedDay&&!emptyHint">
   <time>{{selectedDay}}</time>
   <span v-for="s in visible" :key="s.id" :style="{color:s.color}">{{s.name}} <b>{{format(s.points[active])}}</b></span>
  </template>
  <template v-else>{{hint}}</template>
 </div>
 <button class="link raw" :aria-expanded="equivalent" @click="equivalent=!equivalent">{{equivalent?'收起':'查看'}}曲线数据表</button>
 <div class="table" v-if="equivalent"><table><thead><tr><th>账务日</th><th v-for="s in visible">{{s.name}}</th></tr></thead><tbody>
  <tr v-for="(day,i) in dates"><th>{{day}}</th><td v-for="s in visible">{{format(s.points[i])}}</td></tr>
 </tbody></table></div>
 <div class="grid" v-if="cost">
  <div class="stack"><h2>价格组占比 · {{current}}</h2>
   <svg v-if="shares.length" viewBox="0 0 120 120" class="donut" role="img" aria-label="各价格组成本占比">
    <circle v-for="s in shares" :key="s.id" cx="60" cy="60" r="46" fill="none" :stroke="s.color" stroke-width="17" transform="rotate(-90 60 60)" pathLength="100"
     :stroke-dasharray="s.percent+' 100'" :stroke-dashoffset="-s.start" @click="emit('inspect',{groupId:s.id})"><title>{{groupLabel(s.id)}} · {{pct(s.percent)}} · {{money(s.amount,current)}}</title></circle>
   </svg>
   <small v-else>本币种没有正费用</small>
   <button class="link" v-for="s in shares" @click="emit('inspect',{groupId:s.id})"><i :style="{background:s.color}"></i>{{groupLabel(s.id)}} · {{money(s.amount,current)}} · {{pct(s.percent)}}</button>
  </div>
  <div v-if="report.dimensions?.hasComponents!==false" class="stack"><h2>四项费用</h2><div v-for="c in components"><div class="spread">{{c.name}}<b>{{money(report.total.cost[current]==null?null:c.value,current)}}</b></div><progress v-if="report.total.cost[current]!=null" :value="Number(c.value)" :max="Number(report.total.cost[current])||1"/></div></div>
  <div class="stack ranking"><h2>模型消费前 25 名</h2><button class="spread plain" v-for="(item,i) in ranking" @click="emit('inspect',{model:item.model})">{{i+1}} · {{item.model}}<b>{{+item.amount===0?'免费':money(item.amount,current)}}</b></button></div>
 </div>
 <template v-else>
  <h2>{{byProvider?'供应商':'价格组'}}缓存明细</h2>
  <div class="table"><table><thead><tr><th>{{byProvider?'供应商':'价格组'}}</th><th>有效样本</th><th>读取</th><th>新增输入</th><th>命中率</th><th>压缩</th><th>逐笔异常</th><th>模型</th></tr></thead>
  <tbody><tr v-for="[k,t] in rows"><th>{{byProvider?providerName(k):groupLabel(k)}}</th><td>{{t.cacheSamples}} / {{t.count}}</td><td>{{t.cacheSamples?num(t.read):'—'}}</td><td>{{num(t.fresh)}}</td><td>{{pct(t.rate)}}</td><td>{{t.compact}}</td><td>{{t.classified?t.breaks+' / '+t.largeMisses:'—'}}<small v-if="t.classified&&t.classified<t.count">覆盖 {{t.classified}} 笔</small></td>
   <td><button class="link" @click="emit('inspect',byProvider?{provider:k}:{groupId:k})">{{byProvider?'查看模型':'查看组内模型'}}</button></td>
  </tr></tbody></table></div>
  <small>命中率按有效输入加权。异常列依次为缓存击穿、大量未命中笔数。无逐笔证据显示 —，不推断原因。</small>
 </template>
</section>
</template>
<style scoped>
.graph{--lightness:34%;min-width:0}.dark .graph{--lightness:71%}
.readout{display:flex;align-items:center;flex-wrap:wrap;gap:6px 20px;border:1px solid var(--line);border-radius:9px;padding:11px 15px;min-height:50px;font-size:16px;color:var(--muted);font-variant-numeric:tabular-nums}
.readout time{color:var(--ink);font-weight:600}
.readout span{min-width:0;font-weight:550;overflow-wrap:anywhere}
.readout b{margin-left:4px}
.graph i{width:10px;height:10px;border-radius:50%;flex:none}.graph .link,.legends button{text-align:left;white-space:normal;overflow-wrap:anywhere}
.legends{gap:6px}.legends button{font-size:12px;min-height:28px;padding:4px 9px}.legends [aria-pressed=false]{opacity:.6;text-decoration:line-through}
.ranking{max-height:380px;overflow:auto}
.grid .spread.plain{font-size:15px;white-space:normal;text-align:left;overflow-wrap:anywhere}
.trend{width:100%;max-height:290px;cursor:crosshair}.trend text{font-size:12px;fill:var(--muted)}.donut{height:150px;max-width:100%}.donut circle{cursor:pointer}.donut circle:hover{stroke-width:21}
progress{width:100%;height:9px;accent-color:var(--accent)}.grid{align-items:start}.stack{min-width:0;overflow-wrap:anywhere}
.raw{align-self:flex-start}.table{max-height:380px;overflow:auto}
</style>
