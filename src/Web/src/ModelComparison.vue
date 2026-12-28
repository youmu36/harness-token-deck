<script setup lang="ts">
import {computed,ref,watch} from 'vue'
import {hidden,cloudRevision,catalog,date,state,toast,groupPrice,label,num,speed} from './store'
import {endpoints,normalized,useRead,type Filter,type Range} from './reports'
type Rate={days:number;missing:number;tps:string|null;basis:string|null;samples:number}
type Row={key:string;speed:Rate|null;trend:Record<string,Rate>|null;cost:{currency:string;tokensPerUnit:string|null;free:boolean;missing:string|null;tokens:number;priced:number;count:number}|null}
type Data={revision:number;through:number;page:number;more:boolean;pending:boolean;incomplete:boolean;from:string;to:string;rows:Row[]}
const props=defineProps<{refresh:number;filter:Filter;velocity:boolean;today:string;load:{normal:number;output:number;read:number;write:number}}>()
const emit=defineEmits<{select:[model:string];summary:[value?:Range];loading:[value:boolean]}>()
const {data:report,loading,cancel,read}=useRead<Data>('modelsReport')
const standard=defineModel<boolean>('standard',{required:true})
const focus=ref(''),model=computed(()=>props.filter.model||focus.value)
const load=props.load
const remote=computed(()=>!!props.filter.device)
const simulated=computed(()=>!remote.value&&!props.velocity&&standard.value)
const period=computed(()=>endpoints(props.filter,props.today))
const valid=computed(()=>Object.values(load).every(v=>Number.isSafeInteger(v)&&v>=0)&&Object.values(load).some(v=>v>0)
 &&load.normal+load.read+load.write<=1e12&&load.output<=1e12)
const page=ref(0),active=ref(0),list=ref<HTMLElement>()
let previousTop=0,previousPage=0
function inspect(name:string){
 if(model.value)return
 previousTop=list.value?.scrollTop??0;previousPage=page.value;focus.value=name
}
function back(){focus.value='';page.value=previousPage}
const prices=computed(()=>simulated.value?catalog.versions.map(v=>v.id).join(','):'')
const scope=computed(()=>JSON.stringify([normalized(props.filter,simulated.value),remote.value?cloudRevision.value:null,props.velocity,simulated.value,
 simulated.value?null:[period.value,state.settings.offset],props.filter.categories.length?state.catalogRevision:null]))
const simulation=computed(()=>simulated.value?JSON.stringify([prices.value,load]):'')
watch(scope,()=>{previousTop=0;focus.value='';page.value=0;active.value=0},{flush:'sync'})
watch(simulation,()=>{previousTop=0;previousPage=page.value=0;cancel()},{flush:'sync'})
watch([scope,focus],()=>{page.value=0;cancel();emit('summary',undefined)},{flush:'sync'})
watch(loading,v=>emit('loading',v))
watch([scope,focus,page,hidden,()=>props.refresh,simulation],(_,old,cleanup)=>{
 if(hidden.value)return
 if(simulated.value&&!valid.value)return
 const paging=old?.[2]!==page.value
 const last=paging?report.value?.revision:undefined
 cancel(paging)
 const id=setTimeout(()=>read({...normalized(props.filter,simulated.value),model:model.value||null,velocity:props.velocity,page:page.value,revision:last,
   load:simulated.value?{input:load.normal+load.read+load.write,output:load.output,read:load.read,write:load.write}:null},data=>{
    if(!simulated.value&&(data.from!==period.value[0]||data.to!==period.value[1]))return false
    if(data.page!==page.value){toast('汇总已更新，已回到第一页');page.value=0}
    const {rows,...summary}=data
    emit('summary',summary)
    if(!model.value&&previousTop){
     const top=previousTop
     previousTop=0
     requestAnimationFrame(()=>list.value?.scrollTo(0,top))
    }
    return true
   }),simulated.value?200:0)
 cleanup(()=>clearTimeout(id))
},{immediate:true})
function value(r:Row){return r.speed?.tps??r.cost?.tokensPerUnit??null}
function groupName(key:string){if(remote.value)return key||'未共享或未归属组';return key?label(groupPrice(key)):'未归属组'}
function volume(r:Row){
 if(r.cost?.free)return '免费'
 const raw=value(r),n=raw==null?null:Number(raw)/10000
 return n==null?'—':Number(n)<0.01?'< 0.01':num(n,Number(n)<100?2:0)
}
const sections=computed(()=>{
 const units=new Map<string,Row[]>()
 for(const row of report.value?.rows||[]){
  const unit=row.cost?.free?'免费':row.cost&&row.cost.tokensPerUnit==null?'不可比':row.cost?.currency??'TPS'
  if(!units.has(unit))units.set(unit,[])
  units.get(unit)!.push(row)
 }
 return [...units].map(([unit,rows])=>({
  unit,rows,
  max:Math.max(0,...rows.map(r=>Number(value(r))))
 }))
})
const days=computed(()=>{
 const d=report.value
 if(!d)return []
 return Array.from({length:1+(Date.parse(d.to)-Date.parse(d.from))/86400000},(_,i)=>new Date(Date.parse(d.from)+i*86400000).toISOString().slice(0,10))
})
const ceiling=computed(()=>Math.max(1,...(report.value?.rows||[]).flatMap(r=>Object.values(r.trend||{}).map(t=>Number(t.tps)))))
function hint(r:Row){
 const day=days.value[active.value],t=r.trend?.[day]
 return day+' · '+(t?.tps==null?'无样本':speed(t)+' TPS · '+t.samples+' 个会话 · '+t.basis)
}
</script>
<template>
<section class="panel stack comparison">
 <div class="spread wrap">
  <div><button v-if="focus" class="link" @click="back">← 返回概览</button><button v-if="focus" class="link" @click="emit('select',focus)">应用到整页</button>
   <h2>{{model||'模型概览'}} · {{velocity?'输出速度':'性价比'}}</h2></div>
  <div v-if="!velocity&&!remote" class="tabs"><button :class="{active:!standard}" @click="standard=false">实际使用</button><button :class="{active:standard}" @click="standard=true">标准化比较</button></div>
 </div>
 <div v-if="simulated" class="fields"><label v-for="(title,k) in {normal:'普通输入',output:'输出',read:'缓存读取',write:'缓存创建'}">{{title}}<input type="number" min="0" max="1000000000000" :aria-label="title" v-model.number="load[k]"/></label></div>
 <small v-if="simulated">按当前报价模拟，概览列出各模型最低可比价。缺少阶梯或时段条件时不参与比较。<span class="warning" v-if="!valid">请输入非负整数，总量须大于零，输入合计和输出各不超过一万亿。</span></small>
 <small v-else-if="report&&report.from>report.to">本期尚无完整账务日</small>
 <small v-else-if="report">{{report.from}} 至 {{report.to}} · {{report.to>=date(state.now,true).slice(0,10)?'暂计 · ':''}}{{report.through?'汇总于 '+date(report.through,true)+' · ':''}}{{report.incomplete?'来源待补 · ':''}}{{velocity?'先按会话平均，再对有效日等权平均。≈ 表示含估算。' :'已计价 Token 总量除以同币种费用，数值越大越划算。'}}</small>
 <small>条长按本页同币种或同口径最大值缩放。{{velocity&&model?'每日柱共用上限 '+num(ceiling,1)+' TPS，方向键逐日查看。':''}}</small>
 <div ref="list" class="scroll-list"><div v-for="s in sections" :key="s.unit" class="stack">
  <div class="spread"><b>{{model?'供应商 · 价格组':'模型'}}　{{s.rows.length}}</b><small>{{velocity?'Token / 秒':s.max?'万 Token / '+s.unit:s.unit}}</small></div>
  <div class="compare-cards">
  <component :is="model?'div':'button'" v-for="r in s.rows" :key="JSON.stringify([r.key,r.cost?.currency])" class="compare-line" @click="inspect(r.key)">
   <span>{{model?groupName(r.key):r.key}} {{model?'':'›'}}</span>
   <div><div v-if="value(r)!=null" class="track"><i :style="{width:(s.max?Number(value(r))*100/s.max:0)+'%'}"></i></div>
    <small v-if="r.speed">{{r.speed.basis||'无计时'}} · {{r.speed.samples}} 个会话 · {{r.speed.days}} 天 {{r.speed.missing?'· 缺失 '+r.speed.missing+' 笔':''}}</small>
    <small v-if="r.cost">{{r.cost.priced}} / {{r.cost.count}} {{simulated?'组可比':'笔已计价 · '+num(r.cost.tokens)+' Token'}}</small>
    <small class="warning" v-if="r.cost?.missing">{{r.cost.missing}}</small>
   </div>
   <strong>{{r.speed?speed(r.speed):volume(r)}} <small>{{velocity?'TPS':value(r)==null?r.cost?.currency||'未定价':'万 / '+s.unit}}</small></strong>
   <div v-if="r.trend" class="daily" tabindex="0" role="slider" :aria-label="groupName(r.key)+' 每日 TPS'" :aria-valuenow="active" aria-valuemin="0" :aria-valuemax="days.length-1" :aria-valuetext="hint(r)"
    @keydown.left.prevent="active=Math.max(0,active-1)" @keydown.right.prevent="active=Math.min(days.length-1,active+1)"
    @keydown.home.prevent="active=0" @keydown.end.prevent="active=days.length-1">
    <span v-for="(day,i) in days" :class="{current:i===active}" @mouseenter="active=i" :key="day" :title="day+' · '+(r.trend[day]?.tps!=null?speed(r.trend[day])+' TPS':'无样本')">
     <i v-if="r.trend[day]?.tps!=null" :style="{height:100*Number(r.trend[day].tps)/ceiling+'%'}"></i>
    </span>
   </div>
   <small v-if="r.trend" class="spread dates"><span>{{days[0]}}</span><span>{{hint(r)}}</span><span>{{days.at(-1)}}</span></small>
  </component></div>
 </div>
 </div>
 <div v-if="report&&(page||report.more)" class="row"><button :disabled="!page" @click="page--">上一页</button>第 {{page+1}} 页<button :disabled="!report.more" @click="page++">下一页</button></div>
 <p v-if="report&&!sections.length" class="empty">{{simulated?'当前条件没有可用报价，请检查供应商、价格组和模型筛选。':remote?'当前范围没有可比的日统计。请检查日期，并在来源设备升级后同步日用量。':'此范围暂无可比记录，请检查时间和筛选条件。'}}</p>
</section>
</template>
<style scoped>
.scroll-list{max-height:min(650px,65vh);overflow:auto;overscroll-behavior:contain}
.compare-cards{display:grid;grid-template-columns:repeat(auto-fill,minmax(min(345px,100%),1fr));gap:16px;padding:2px}
.compare-line>span{font-size:16px;font-weight:600}
.compare-line>div:not(.daily){grid-column:1/-1;grid-row:2}
.compare-line>strong{grid-column:2;grid-row:1;font-size:26px;color:var(--accent)}
.compare-line>strong small{display:block;font-size:12px;font-weight:400}
.compare-line .track i{background:linear-gradient(90deg,var(--accent),var(--cyan))}
button.compare-line:hover{border-color:var(--accent);background:var(--soft)}
.comparison h2{overflow-wrap:anywhere}.compare-line{display:grid;grid-template-columns:minmax(0,1fr) minmax(95px,auto);align-items:center;gap:14px;width:100%;text-align:left;height:auto;min-height:142px;padding:20px;background:linear-gradient(120deg,var(--surface),var(--bg));border:1px solid var(--line);border-radius:12px;white-space:normal;overflow-wrap:anywhere}
.track{height:7px;background:var(--line);border-radius:8px;margin-bottom:6px}.track i,.daily i{display:block;background:var(--accent);border-radius:6px;height:100%}.compare-line strong{text-align:right;font-variant-numeric:tabular-nums}
.daily span.current{outline:1px solid var(--accent)}.dates{grid-column:1/-1}.daily{grid-column:1/-1;display:flex;gap:4px;height:52px}.daily span{display:flex;flex:1;align-items:end;background:var(--bg)}.daily i{width:100%;border-radius:4px 4px 0 0}
</style>
