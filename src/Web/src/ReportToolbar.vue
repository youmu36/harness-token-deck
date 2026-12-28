<script setup lang="ts">
import {computed,nextTick,ref,watch,watchEffect} from 'vue'
import type {Device} from './sync/cloud'
import type {ReportDimensions} from './contracts'
import {cloudRevision,catalog,groupPrice,label,vendor,wallets,date,state,hidden} from './store'
import {defaults,endpoints,normalized,useRead,type Filter,type Range} from './reports'
const p=defineProps<{devices:Device[];lastSync?:number;analysis:boolean;inspecting:boolean;standard:boolean;busy:boolean;loading:boolean;summary?:Range;today:string}>()
const theme=defineModel<string>('theme',{required:true})
const applied=defineModel<Filter>({required:true})
const emit=defineEmits<{choose:[value:string];refresh:[];summarize:[];sessions:[value:boolean]}>()
const more=ref(false),open=ref(false),toggle=ref<HTMLButtonElement>(),draft=ref(defaults()),note=ref(''),search=ref(''),all=ref(false)
const toolbar=ref<HTMLElement>()
const remote=computed(()=>!!applied.value.device)
const combined=computed(()=>applied.value.device==='all')
const selection=computed(()=>combined.value?'all':remote.value?applied.value.device+'/'+applied.value.lineage:'')
const currentDevice=computed(()=>p.devices.find(d=>d.device+'/'+d.lineage===selection.value))
function selectDevice(event:Event){
 open.value=more.value=false
 emit('choose',(event.target as HTMLSelectElement).value)
}
watchEffect(cleanup=>{
 const el=toolbar.value,main=el?.closest('main')
 if(!el||!main)return
 const observer=new ResizeObserver(()=>main.style.setProperty('--scope-height',el.offsetHeight+'px'))
 observer.observe(el)
 cleanup(()=>{observer.disconnect();main.style.removeProperty('--scope-height')})
})
const changed=computed(()=>JSON.stringify(draft.value)!==JSON.stringify(applied.value))
const modes=computed(()=>p.analysis?['7','30','month']:['7','30','month','year'])
const captions:Record<string,string>={'7':'过去 7 天','30':'过去 30 天',month:'月度',year:'年度'}
const copy=()=>({...applied.value,categories:[...applied.value.categories]})
function reset(){draft.value=copy();note.value='';search.value='';all.value=false}
watch(applied,reset,{immediate:true,deep:true})
watch([()=>p.analysis,()=>p.inspecting],()=>{open.value=false;reset()})
function fold(discard=false){if(discard)reset();open.value=false;more.value=false;nextTick(()=>toggle.value?.focus())}
function historyFields(f:Filter){
 const {mode,month,includeToday,source}=f
 return {mode,month,includeToday,source}
}
function restore(){
 const {device,lineage,space}=applied.value
 draft.value={...defaults(),device,lineage,space,...(p.standard?historyFields(applied.value):{})}
 note.value='';search.value='';all.value=false
}
function apply(){
 if(conflict.value||unavailable.value)return
 if(p.standard)Object.assign(draft.value,historyFields(applied.value))
 if(!['month','year'].includes(draft.value.mode))draft.value.month=''
 applied.value={...draft.value,categories:[...draft.value.categories]}
 fold()
}
function quick(e:Event){
 const mode=(e.target as HTMLSelectElement).value
 if(open.value){draft.value.mode=mode;return}
 const keep=changed.value,prior=draft.value
 applied.value={...applied.value,mode,month:['month','year'].includes(mode)?applied.value.month:''}
 if(keep)nextTick(()=>{draft.value={...prior,mode,month:applied.value.month}})
 if(['month','year'].includes(mode))open.value=true
}
function providerChanged(){
 const f=draft.value
 note.value=''
 if(f.groupId!=null&&f.provider!=null&&(remote.value?options.data.value?.groups[f.groupId]:f.groupId?groupPrice(f.groupId)?.provider:'')!==f.provider){
  f.groupId=null;note.value='原价格组不属于所选供应商，已清除价格组。'
 }
}
const unavailable=computed(()=>p.standard&&(draft.value.provider!=null&&vendor(draft.value.provider)?.provider.state!=='active'||
 draft.value.groupId!=null&&!groups.value.some(g=>g.groupId===draft.value.groupId)))
const groups=computed(()=>catalog.versions.filter(v=>(draft.value.provider==null||draft.value.provider===v.provider)&&(!p.standard||
 catalog.groups.some(g=>g.id===v.groupId&&g.state==='active')&&vendor(v.provider)?.provider.state==='active')))
const distinct=computed(()=>{
 const counts=new Map<string,number>()
 for(const v of groups.value){const text=label(v);counts.set(text,(counts.get(text)||0)+1)}
 return counts
})
const {read,data,cancel,loading}=useRead<string[]>('candidates')
const options=useRead<ReportDimensions>('reportOptions')
const peers=computed(()=>options.data.value)
const peerGroups=computed(()=>Object.entries(peers.value?.groups??{}).filter(([,id])=>draft.value.provider==null||id===draft.value.provider))
const peerModels=computed(()=>(peers.value?.models??[]).filter(m=>m.toLowerCase().includes(search.value.trim().toLowerCase())))
const candidateScope=computed(()=>JSON.stringify({...normalized(applied.value,p.standard),categories:[],model:null,topic:theme.value,
 standard:p.standard}))
const latest=computed(()=>p.standard?catalog.versions.map(v=>v.id).join(','):p.today+'-'+state.settings.offset+'-'+p.summary?.revision)
watch([candidateScope,latest,open,hidden,cloudRevision],()=>{
 cancel();options.cancel()
 if(open.value&&!hidden.value){
  if(remote.value)void options.read({...JSON.parse(candidateScope.value),analysis:p.analysis})
  else if(p.analysis)void read(JSON.parse(candidateScope.value))
 }
})
const used=computed(()=>new Set(data.value))
const counts=computed(()=>{
 const totals=new Map<string,number>()
 for(const m of catalog.models)if(used.value.has(m.name))totals.set(m.category,(totals.get(m.category)||0)+1)
 return totals
})
const candidates=computed(()=>catalog.models.filter(m=>(all.value&&!p.standard||used.value.has(m.name))&&
 (!draft.value.categories.length||draft.value.categories.includes(m.category))&&m.name.toLowerCase().includes(search.value.trim().toLowerCase())))
const conflict=computed(()=>!remote.value&&!!draft.value.model&&!catalog.models.some(m=>m.name===draft.value.model&&
 (!draft.value.categories.length||draft.value.categories.includes(m.category))))
const range=computed(()=>endpoints(applied.value,p.today))
const selected=computed(()=>{
 const f=applied.value
 if(remote.value)return [f.source,f.provider??null,f.groupId??null,f.model].filter(Boolean)
 return [!p.standard&&f.source,f.provider!=null&&(vendor(f.provider)?.provider.name||'未归属供应商'),
  f.groupId!=null&&(f.groupId?label(groupPrice(f.groupId)):'未归属组'),...f.categories,f.model].filter(Boolean)
})
</script>
<template>
<section ref="toolbar" class="scope panel" @keydown.esc.prevent="more?more=false:fold(true)">
 <div class="row wrap">
  <label v-if="state.cloudConnected||remote" class="device-picker">数据源
   <select aria-label="报表数据源" :value="selection" @change="selectDevice">
    <option value="">仅限本机</option>
    <option v-if="!analysis" value="all" :disabled="!devices.length">所有设备合计</option>
    <option v-for="d in devices" :key="d.device+d.lineage" :value="d.device+'/'+d.lineage">{{d.alias}} · {{d.device.slice(0,6)}}{{d.retired?'（已接管）':''}}</option>
   </select>
  </label>
  <div class="tabs" v-if="analysis"><button v-for="t in ['成本','TPS','性价比','缓存']" :aria-pressed="theme===t" :class="{active:theme===t}" @click="theme=t">{{t}}</button></div>
  <div class="tabs" v-else-if="!remote"><button :class="{active:!inspecting}" @click="emit('sessions',false)">用量概览</button><button :class="{active:inspecting}" @click="emit('sessions',true)">会话明细</button></div>
  <select class="quick" aria-label="时间窗" :disabled="standard" :value="open?draft.mode:applied.mode" @change="quick">
   <option v-for="m in modes" :value="m">{{standard?'当前报价':captions[m]}}</option>
  </select>
  <button ref="toggle" aria-label="筛选" aria-controls="filters" :aria-expanded="open" @click="open=!open">筛选 {{selected.length||''}} {{open?'▴':'▾'}}{{changed?' · 未应用':''}}</button>
  <button class="refresh" @click="emit('refresh')" :disabled="busy">刷新报表</button>
  <div v-if="!remote" class="more"><button aria-label="更多报表操作" :aria-expanded="more" @click="more=!more">•••</button>
   <button class="summarize" v-if="more" :disabled="busy" @click="more=false;emit('summarize')">立即汇总</button></div>
 </div>
 <div class="summary row">
  <small v-if="!standard">{{range[0]>range[1]?'本期尚无完整账务日':range.join(' 至 ')}}{{range[1]>=today?' · 暂计':''}}</small>
  <small class="grow" :title="selected.join(' · ')">{{selected.join(' · ')||(standard?'当前可用报价':'全部范围')}}</small>
  <small v-if="remote">{{currentDevice?.uploadedAt?'设备发布于 '+date(currentDevice.uploadedAt,true):lastSync?'上次同步 '+date(lastSync,true):'已同步的日用量'}}</small>
  <small v-else-if="!standard&&!inspecting&&summary?.through">汇总于 {{date(summary.through,true)}}</small>
  <small class="warning" v-if="!standard&&!inspecting&&(summary?.incomplete||summary?.pending||!remote&&state.hasPending)">{{summary?.incomplete?'来源待补 · ':''}}{{summary?.pending?'当前范围待更新':'统计待更新'}}</small>
  <small role="status" v-if="busy||loading">{{busy?'正在汇总…':'正在更新…'}}</small>
 </div>
 <form id="filters" v-if="open" class="stack filters" @submit.prevent="apply">
  <div class="fields">
   <label v-if="['month','year'].includes(draft.mode)">账务月份<input type="month" v-model="draft.month" :disabled="standard" :placeholder="today.slice(0,7)" min="0001-01" max="9998-12"/></label>
   <label v-if="analysis||inspecting||remote" class="check"><input aria-label="包含今天" type="checkbox" v-model="draft.includeToday" :disabled="standard"/>包含今天</label>
   <label>来源<select aria-label="来源" v-model="draft.source" :disabled="standard"><option :value="null">全部来源</option><option v-for="s in state.sources">{{s.name}}</option></select></label>
   <template v-if="remote">
    <label v-if="!combined">供应商<select aria-label="供应商" v-model="draft.provider" @change="providerChanged"><option :value="null">全部供应商</option><option v-for="(_,id) in peers?.providers" :value="id">{{id||'未共享或未归属'}}</option></select></label>
    <label v-if="!combined">价格组<select aria-label="价格组" v-model="draft.groupId"><option :value="null">全部价格组</option><option v-for="[id] in peerGroups" :value="id">{{id||'未共享或未归属'}}</option></select></label>
   </template>
   <template v-else>
   <label>供应商<select aria-label="供应商" v-model="draft.provider" @change="providerChanged"><option :value="null">全部供应商</option><option v-for="w in wallets.filter(w=>!standard||w.provider.state==='active')" :value="w.provider.id">{{w.provider.name}}{{w.provider.state==='active'?'':w.provider.state==='deleted'?'（已删除）':'（已归档）'}}</option><option v-if="!standard" value="">未归属供应商</option></select></label>
   <label>价格组<select aria-label="价格组" v-model="draft.groupId"><option :value="null">全部价格组</option><option v-for="v in groups" :value="v.groupId">{{label(v)}}{{(distinct.get(label(v))||0)>1?' · '+v.groupId.slice(0,6):''}}</option><option v-if="!standard&&!draft.provider" value="">未归属组</option></select></label>
   </template>
  </div>
  <div v-if="remote" class="row wrap">
   <input maxlength="256" aria-label="搜索模型" type="search" v-model="search" placeholder="搜索模型"/>
   <select aria-label="模型" v-model="draft.model"><option :value="null">全部模型 · {{peerModels.length}}</option>
    <option v-if="draft.model&&!peerModels.includes(draft.model)" :value="draft.model">{{draft.model}} · 当前候选外</option>
    <option v-for="m in peerModels" :key="m">{{m}}</option>
   </select>
   <small>{{options.loading.value?'正在读取候选…':'按设备账务日统计，候选取自已应用的日期和来源。'}}</small>
  </div>
  <template v-else-if="analysis">
   <small>模型分类按当前目录，可多选。{{standard?'仅含可用报价。':'候选按已应用的时间和来源等条件统计，历史金额按实际版本。'}}</small>
   <div class="row wrap"><label class="check" v-for="c in catalog.categories" :key="c"><input type="checkbox" :value="c" v-model="draft.categories"/>{{c==='待分组'?'未分类':c}}<small v-if="data">{{counts.get(c)||0}}</small></label></div>
   <div class="row wrap">
    <input maxlength="256" aria-label="搜索模型" type="search" v-model="search" placeholder="搜索模型"/>
    <select aria-label="模型" v-model="draft.model"><option :value="null">全部模型 · {{candidates.length}}</option>
     <option v-if="draft.model&&!candidates.some(m=>m.name===draft.model)" :value="draft.model">{{draft.model}} · 当前候选外</option>
     <option v-for="m in candidates">{{m.name}}</option>
    </select>
    <label v-if="!standard" class="check"><input type="checkbox" v-model="all"/>显示全部</label>
    <small v-if="loading">正在读取候选…</small>
    <button v-if="draft.model" type="button" class="link" @click="draft.model=null">清除模型</button>
   </div>
  </template>
  <div class="row wrap" v-if="draft.source||draft.provider!=null||draft.groupId!=null||draft.categories.length">
   <button type="button" v-if="draft.source&&!standard" class="link" @click="draft.source=null">清除来源 ×</button>
   <button type="button" v-if="draft.provider!=null" class="link" @click="draft.provider=null">清除供应商 ×</button>
   <button type="button" v-if="draft.groupId!=null" class="link" @click="draft.groupId=null">清除价格组 ×</button>
   <button type="button" v-for="c in draft.categories" class="link" @click="draft.categories=draft.categories.filter(x=>x!==c)">{{c}} ×</button>
  </div>
  <small class="warning" v-if="unavailable">标准化只使用在用报价，请清除不可用的供应商或价格组。</small>
  <small class="warning" role="status" v-if="note||conflict">{{conflict?'所选模型不在当前分类中，请清除模型或修改分类。':note}}</small>
  <div class="row wrap">
   <button type="button" class="link" @click="restore">恢复默认</button>
   <button type="button" style="margin-left:auto" @click="fold(true)">取消</button><button class="primary" :disabled="conflict||unavailable">应用</button>
  </div>
 </form>
</section>
</template>
<style scoped>
.scope{position:sticky;top:var(--warning-height,0px);z-index:4;padding:10px 14px;box-shadow:0 3px 12px #00000008}
.device-picker{display:flex;align-items:center;gap:6px;white-space:nowrap;font-size:13px}.device-picker select{max-width:min(210px,42vw);text-overflow:ellipsis}
.scope .row{gap:8px}.quick{margin-left:auto}.scope .tabs{margin:0}
.more{position:relative}.summarize{position:absolute;right:0;top:100%;box-shadow:0 4px 14px #0002}
.summary{margin-top:7px;flex-wrap:wrap}.summary .grow{white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.filters{margin-top:10px;border-top:1px solid var(--line);padding:14px 3px 4px;max-height:min(56vh,420px);overflow:auto;overscroll-behavior:contain}
.filters .check input{width:16px;flex:none}.filters .check,.filters button.link{white-space:normal;overflow-wrap:anywhere}.filters .check small{font-variant-numeric:tabular-nums}.filters select{width:100%;max-width:100%}.filters .row select{max-width:260px}
@media(max-width:950px){.scope{padding:8px}.scope button,.quick{padding:5px 8px;font-size:12px}.scope .row{gap:5px}.scope .tabs button{padding:5px 7px}.summary .grow{min-width:48px}}
</style>
