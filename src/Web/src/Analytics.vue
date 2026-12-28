<script lang="ts">
import {computed,ref,reactive,shallowRef,watch,nextTick} from 'vue'
import {publication,cloudRevision,hidden,call,toast,statTab,state,vendor,num,money,amounts,pct,type Report} from './store'
import {Budget,defaults,endpoints,normalized,useDay,useRead,type Range,type Drill} from './reports'
const history=ref(defaults()),analysis=ref(defaults()),theme=ref('成本'),sessions=ref(false),standard=ref(false)
const workload=reactive({normal:100000,output:100000,read:800000,write:0})
const graph=()=>({unit:'',moving:false,dimension:'',expanded:false,off:[] as string[],active:-1})
const graphs=reactive({cost:graph(),cache:graph()})
const table=()=>({search:'',sort:'name',column:'',desc:false,page:0,top:0})
const view=()=>({models:table(),time:table(),hours:table(),showModels:false,showTime:false,day:''})
const pages=reactive({history:view(),analysis:view()})
</script>
<script setup lang="ts">
import {defineAsyncComponent} from 'vue'
import type {Device} from './sync/cloud'
import Metrics from './Metrics.vue'
import ReportTable,{type Detail} from './ReportTable.vue'
import ReportToolbar from './ReportToolbar.vue'
import Bars from './Bars.vue'
const SessionDetails=defineAsyncComponent(()=>import('./SessionDetails.vue'))
const Trends=defineAsyncComponent(()=>import('./Trends.vue'))
const ModelComparison=defineAsyncComponent(()=>import('./ModelComparison.vue'))
const isAnalysis=computed(()=>statTab.value==='数据分析')
const f=computed({get:()=>isAnalysis.value?analysis.value:history.value,set:value=>{if(isAnalysis.value)analysis.value=value;else history.value=value}})
const ui=computed(()=>isAnalysis.value?pages.analysis:pages.history)
const {data:status,read:readDevices,cancel:cancelDevices}=useRead<{identity?:{space:string;lastSuccess:number};devices:Device[]}>('reportDevices')
watch([cloudRevision,hidden,()=>state.cloudConnected],()=>{
 cancelDevices(false)
 if(!hidden.value && state.cloudConnected)void readDevices({})
 else if(!state.cloudConnected)cancelDevices()
},{immediate:true})
const devices=computed(()=>status.value?.devices??[])
const remote=computed(()=>!!f.value.device)
const combined=computed(()=>f.value.device==='all')
function choose(value:string){
 const selected=devices.value.find(d=>d.device+'/'+d.lineage===value)
 if(value && value!=='all'&&!selected)return
 const device=selected?.device??(value==='all'?'all':null)
 const changed=(prior:ReturnType<typeof defaults>)=>({...defaults(),mode:prior.mode,month:prior.month,
  includeToday:device?(!prior.device||prior.includeToday):false,source:prior.source,device,
  lineage:selected?.lineage??null,space:device?status.value?.identity?.space??null:null})
 sessions.value=false
 standard.value=false
 Object.assign(pages.history,view())
 if(value!=='all')Object.assign(pages.analysis,view())
 for(const g of Object.values(graphs)){g.off=[];g.active=-1}
 history.value=changed(history.value)
 if(value!=='all')analysis.value=changed(analysis.value)
}
watch([status,()=>state.cloudConnected],([cloud,connected])=>{
 if(!history.value.device&&!analysis.value.device)return
 if(!connected || cloud&&[history.value,analysis.value].some(x=>x.device&&
  (x.space!==cloud.identity?.space||x.device!=='all'&&!cloud.devices.some(d=>d.device===x.device&&d.lineage===x.lineage))))choose('')
},{immediate:true})
const inspecting=computed(()=>sessions.value&&!isAnalysis.value&&!remote.value)
const topic=computed(()=>isAnalysis.value?theme.value:'历史')
const comparing=computed(()=>['TPS','性价比'].includes(topic.value))
const simulated=computed(()=>!remote.value&&topic.value==='性价比'&&standard.value)
const request=ref(0),busy=ref(false),today=useDay()
const drill=ref<Drill>(),anchor=ref<HTMLElement>()
const localControls=ref(table())
const modelControls=computed(()=>drill.value?localControls.value:ui.value.models)
let returnPosition=0,returnFocus:HTMLElement|null=null
function exitDrill(){
 drill.value=undefined
 returnFocus=null
}
const summary=shallowRef<Range>(),comparisonLoading=ref(false),last=shallowRef<Range>()
const {data:report,read,loading,cancel}=useRead<Report>('stats',true)
const stamped=computed(()=>comparing.value?summary.value:report.value||last.value)
const evidence=useRead<Pick<Report,'actual'|'adjustments'|'revision'>>('accountEvidence')
const cache=new Budget<Report>(2),details=new Budget<Detail>(4),version=ref(0)
const args=computed(()=>({...normalized(f.value),analysis:isAnalysis.value,topic:topic.value,overview:true}))
const range=computed(()=>endpoints(f.value,today.value))
const scope=computed(()=>JSON.stringify([normalized(f.value),remote.value?cloudRevision.value:null,...range.value,state.settings.offset,isAnalysis.value,inspecting.value,
 f.value.categories.length?state.catalogRevision:null]))
const key=computed(()=>JSON.stringify([scope.value,topic.value]))
let revision=0
function invalidate(){
 cache.clear();details.clear();revision=0
}
function reload(){cancel(false);evidence.cancel();invalidate();request.value++}
watch(scope,()=>{last.value=undefined;summary.value=undefined;exitDrill()},{flush:'sync'})
watch(hidden,v=>{
 if(v){returnFocus=null;invalidate();evidence.cancel()}
},{flush:'sync'})
watch(scope,()=>{
 invalidate();cancel();evidence.cancel()
},{flush:'sync'})
watch([scope,isAnalysis],(_,previous)=>{
 const v=ui.value
 if(previous[1]!==isAnalysis.value)return
 if(isAnalysis.value)for(const g of Object.values(graphs)){g.off=[];g.active=-1}
 v.models.page=v.hours.page=v.time.page=0
 v.models.top=v.hours.top=v.time.top=0
 if(v.day<range.value[0]||v.day>range.value[1])v.day=''
})
watch(topic,()=>{last.value=undefined;exitDrill();cancel();evidence.cancel();summary.value=undefined;comparisonLoading.value=false},{flush:'sync'})
async function summarize(){
 busy.value=true
 try{const data=await call<{pending:boolean}>('summarize');state.hasPending=data.pending;reload();toast('已汇总已提交的用量')}
 finally{busy.value=false}
}
watch(publication,p=>{
 if(remote.value&&!combined.value||!p||hidden.value||inspecting.value||!p.days.some(d=>d>=range.value[0]&&d<=range.value[1]))return
 if(p.revision<=revision)return
 cancel(false);evidence.cancel()
 invalidate()
 if(!busy.value&&!simulated.value)request.value++
},{flush:'sync'})
watch([key,request,hidden],()=>{
 if(comparing.value||hidden.value||inspecting.value)return
 const saved=cache.get(key.value+'@'+revision)
 if(saved){report.value=saved;return}
 cancel(false)
 void read(args.value,r=>{
  if(r.from!==range.value[0]||r.to!==range.value[1])return false
  if(revision!==r.revision)invalidate()
  revision=r.revision;version.value++
  const {from,to,through,pending,incomplete}=r
  last.value={from,to,through,pending,incomplete,revision}
  cache.set(key.value+'@'+revision,r)
  return true
 })
},{immediate:true})
const minute=computed(()=>f.value.includeToday?Math.floor(state.now/60000):0)
watch([report,minute,()=>state.settlementRevision,()=>state.hasPending,()=>state.balanceRevision],()=>{
 evidence.cancel()
 const r=report.value
 if(remote.value||!r||!r.total.count||r.incomplete||loading.value||hidden.value||topic.value!=='成本'||f.value.provider===''||f.value.model||f.value.source||f.value.groupId!=null||f.value.categories.length)return
 void evidence.read({...args.value,revision:r.revision},data=>{
  if(data.revision!==r.revision){reload();return false}
  return r===report.value
 })
})
function detailArgs(){return {...args.value,period:scope.value,request:version.value}}
function switchSessions(on:boolean){sessions.value=on;if(!on)history.value.includeToday=false}
async function inspect(local:Drill){
 returnPosition=document.querySelector('main')?.scrollTop||0
 returnFocus=document.activeElement instanceof HTMLElement?document.activeElement:null
 localControls.value={...ui.value.models,page:0,top:0}
 drill.value=local
 await nextTick();anchor.value?.scrollIntoView({block:'start'});anchor.value?.focus({preventScroll:true})
}
function back(){
 const origin=returnFocus
 exitDrill()
 nextTick(()=>{
  document.querySelector('main')?.scrollTo(0,returnPosition)
  if(origin?.isConnected)origin.focus({preventScroll:true})
 })
}
function toggleModels(event:Event){
 const open=(event.target as HTMLDetailsElement).open
 if(!drill.value)ui.value.showModels=open
 else if(!open){exitDrill();ui.value.showModels=false}
}
function apply(local:Drill){
 exitDrill()
 f.value={...f.value,...local}
 document.querySelector('main')?.scrollTo(0,0)
}
</script>
<template>
<ReportToolbar :devices="devices" :last-sync="status?.identity?.lastSuccess" @choose="choose" v-model="f" v-model:theme="theme" :analysis="isAnalysis" :standard="simulated" :inspecting="inspecting" :busy="busy"
 :today="today" :summary="stamped" :loading="loading||comparisonLoading" @refresh="reload" @summarize="summarize" @sessions="switchSessions"/>
<SessionDetails v-if="inspecting" :filter="history" :refresh="request" :range="range"/>
<ModelComparison v-else-if="comparing" v-model:standard="standard" :refresh="request" :filter="analysis" :load="workload" :velocity="theme==='TPS'" :today="today"
 @summary="summary=$event" @loading="comparisonLoading=$event" @select="apply({model:$event})"/>
<template v-else-if="report">
 <div v-if="!report.total.count" class="panel empty">{{remote?'当前范围暂无共享日用量。请检查来源设备的上传范围、日期和筛选条件。':'当前条件没有交集，请在筛选中清除模型、分类或组，或调整时间。'}}</div>
 <template v-else-if="!isAnalysis">
  <small v-if="combined&&report.dimensions" class="row wrap">{{report.dimensions.devices}} 台设备 · 仅合计用量和同币种费用，命中率和 TPS 请按设备查看。<span v-if="report.dimensions.partial" class="warning">部分设备未提供当前范围的数据。</span></small>
  <Metrics :t="report.total" :combined="combined" :remote="remote"/><section class="panel"><div class="spread"><h2>用量分布</h2><small>{{state.settings.dark?'金':'蓝'}} · 非命中输入　青 · 命中　紫 · 输出</small></div><Bars :combined="combined" :items="Object.values(report.periods)" :labels="Object.keys(report.periods)"/></section>
  <section class="panel stack"><h2>模型明细</h2><ReportTable kind="models" v-model="ui.models" :report="report" :args="detailArgs()" :cache="details" @stale="reload"/></section>
  <section class="panel stack" v-if="!remote&&f.mode!=='year'">
   <label>小时明细<select v-model="ui.day" aria-label="展开账务日"><option value="">选择日期</option><option v-for="d in Object.keys(report.periods)" :key="d">{{d}}</option></select></label>
   <ReportTable v-if="ui.day" kind="hours" :day="ui.day" v-model="ui.hours" :report="report" :args="detailArgs()" :cache="details" @stale="reload"/>
  </section>
 </template>
 <template v-else>
  <Trends :key="theme" :report="report" :options="theme==='成本'?graphs.cost:graphs.cache" :theme="theme" @inspect="inspect"/>
  <section class="panel stack" v-if="theme==='成本'&&Object.keys(report.providers).length">
   <h2>按供应商比较</h2>
   <div class="spread wrap" v-for="(t,id) in report.providers" :key="id"><button class="link provider" @click="inspect({provider:String(id)})">{{remote?id||'未共享或未归属供应商':vendor(String(id))?.provider.name||'未归属供应商'}}</button>
    <span>{{remote?'设备估算':'本地估算'}} {{amounts(t.cost)}} <small v-if="t.unknown">{{t.unknown}} 笔未定价</small></span>
    <span v-if="evidence.data.value?.adjustments[id]">校准差额 {{money(evidence.data.value.adjustments[id],vendor(String(id))?.provider.currency)}}</span>
    <span v-if="evidence.data.value?.actual[id]">同期实扣 {{money(evidence.data.value.actual[id].amount,vendor(String(id))?.provider.currency)}}</span>
    <span>{{num(t.total)}} Token · {{pct(t.rate)}} 命中</span>
   </div>
  </section>
  <details class="panel" :open="ui.showTime" @toggle="ui.showTime=($event.target as HTMLDetailsElement).open"><summary>时段明细</summary>
   <ReportTable v-if="ui.showTime" kind="periods" v-model="ui.time" :report="report" :args="detailArgs()" :cache="details"/>
  </details>
  <details class="panel" :open="!!drill||ui.showModels" @toggle="toggleModels">
   <summary ref="anchor" style="scroll-margin-top:calc(var(--warning-height,0px) + var(--scope-height,145px) + 12px)">模型对比 · {{report.modelCount}}</summary>
   <ReportTable v-if="drill||ui.showModels" :key="drill?'local':'overview'" kind="models" :drill="drill" :model-value="modelControls" :report="report" :args="detailArgs()" :cache="details" @back="back" @apply="apply" @stale="reload"/>
  </details>
 </template>
</template>
</template>
<style scoped>
.provider{white-space:normal;overflow-wrap:anywhere;text-align:left}
</style>
