<script lang="ts">
type UsagePreferences={rolling:boolean;session?:string;hours:boolean;providers:string[];balance?:string}
const preferences:Record<string,UsagePreferences>={}
</script>
<script setup lang="ts">
import ManualGroups from './ManualGroups.vue'
import {defineAsyncComponent,computed,watch,ref,shallowRef,reactive,onUnmounted,nextTick} from 'vue'
import {catalog,changing,error,tab,walletId,hidden,state,source,current,call,scan,now,save,version,activeVersions,locate,label,page,vendor,type Monitor,type Report,type Version,type Wallet} from './store'
import DisplayPicker from './DisplayPicker.vue'
import SessionPicker from './SessionPicker.vue'
import Metrics from './Metrics.vue'
import Icon from './Icon.vue'
import Breakdown from './Breakdown.vue'
import MinuteBars from './MinuteBars.vue'
import Reprice from './Reprice.vue'
const ProviderRoutes=defineAsyncComponent(()=>import('./ProviderRoutes.vue'))
const key=source.value,p=reactive<UsagePreferences>(preferences[key]??={rolling:false,hours:false,providers:[]})
const report=shallowRef<Report>(),monitor=shallowRef<Monitor>()
function speeds(items:Report['models']){
 return Object.fromEntries(Object.entries(items).map(([name,{tps,basis}])=>[name,{tps,basis}]))
}
const fixed=shallowRef<{models:ReturnType<typeof speeds>;hours:ReturnType<typeof speeds>}>()
let fixedKey=''
const minute=computed(()=>Math.floor(now.value/60000))
const remaining=computed(()=>Math.min(30,Math.max(0,Math.ceil((state.scan.deadline-now.value)/1000))))
const recent=computed(()=>monitor.value?.sessions.find(r=>r.session===monitor.value?.selected))
const autoReason=computed(()=>{
 const s=current.value
 if(key==='WorkBuddy')return '仅支持手动选组'
 if(!s?.root)return '请先启用来源'
 if(!s.reviewed)return '请先在设置中复核来源'
 if(s.paused)return '请先恢复采集'
 return catalog.candidates.length?'':'需关联远程密钥'
})
const sessions=computed(()=>(monitor.value?.sessions??[]).slice().sort((a,b)=>a.started-b.started||a.serial-b.serial))
const active=computed(()=>sessions.value.filter(s=>s.state==='活跃'))
const used=computed(()=>[...new Set(active.value.map(s=>s.groupId))])
const manual=computed(()=>current.value?.manualGroups??[])
const displayGroups=computed(()=>{
 const byId=new Map(activeVersions.value.map(v=>[v.groupId,v]))
 if(!current.value?.autoGroup)return manual.value.map(id=>byId.get(id)).filter((v):v is Version=>!!v)
 const recognized=active.value.length?used.value:[version(current.value.version)?.groupId??sessions.value.find(s=>s.groupId)?.groupId]
 return recognized.filter(id=>id&&catalog.candidates.includes(id)).map(id=>byId.get(id!)).filter((v):v is Version=>!!v)
})
const pinned=computed(()=>displayGroups.value[0])
const unknown=computed(()=>active.value.filter(s=>!s.groupId||!catalog.candidates.includes(s.groupId)).length)
// Keep arrival order and the displayed wallet independent of the billing group's position.
const accountIds=computed(()=>[...new Set(displayGroups.value.map(v=>v.provider))])
watch(accountIds,ids=>{
 if(current.value?.name!==key||current.value.autoGroup&&!monitor.value)return
 const kept=p.providers.filter(id=>ids.includes(id))
 p.providers=[...kept,...ids.filter(id=>!kept.includes(id))]
 if(!p.balance||!ids.includes(p.balance))p.balance=p.providers[0]
},{immediate:true})
const accounts=computed(()=>p.providers.filter(id=>accountIds.value.includes(id)).map(vendor)
 .filter((a):a is Wallet=>a?.provider.state==='active'))
function caption(v:Version){return label(v)+' · '+v.factor+'×'}
async function autoChange(e:Event){
 const el=e.target as HTMLInputElement,enabled=el.checked
 el.checked=!enabled
 await save('automatic',{name:key,enabled},enabled?'已开启自动选组':'已切换到手动分组')
}
const reprice=ref(false)
let request=0, chart=0
watch([()=>current.value?.revision,()=>state.settings.offset,()=>p.rolling,()=>p.hours,minute,hidden],async()=>{
 const id=++request
 if(hidden.value){report.value=undefined;fixed.value=undefined;fixedKey='';return}
 const range=[minute.value,p.rolling,p.hours,state.settings.offset].join('|')
 const data=await call<Report>('usage',{source:key,rolling:p.rolling,hours:p.hours,withSpeed:range!==fixedKey})
 if(id===request){
  report.value=data
  if(range!==fixedKey){fixed.value={models:speeds(data.models),hours:speeds(data.hours)};fixedKey=range}
 }
},{immediate:true})
async function readMinute(session?:string){
 if(hidden.value)return
 const n=++chart
 const data=await call<Monitor>('monitor',{source:key,session})
 if(n===chart){
  const old=monitor.value
  if(old&&old.selected===data.selected&&old.end===data.end&&JSON.stringify(old.minutes)===JSON.stringify(data.minutes))data.minutes=old.minutes
  monitor.value=data;p.session=data.selected??undefined
 }
}
watch([minute,hidden,()=>current.value?.revision],(_,previous)=>{
 if(hidden.value){chart++;monitor.value=undefined;return}
 if(previous?.[2]!==current.value?.revision||previous?.[1]||monitor.value?.end!==minute.value*60000)return readMinute(p.session)
},{immediate:true})
onUnmounted(()=>{request++;chart++})
async function enable(){
 const path=await locate(key)
 if(path)await save('source',{name:key,root:path,review:true,paused:false,visible:true},'已定位并启用 '+key)
 else {const msg=error.value;page.value='设置';await nextTick();error.value=msg}
}
</script>
<template><template v-if="current">
<header class="usage-head"><div class="grow"><h1>{{key}}</h1><div v-if="current.root" class="muted path" :title="current.root">{{current.root}}</div><button v-else class="link" @click="enable"><Icon name="folder" :size="16"/>自动定位并启用</button></div>
 <div class="end"><div class="row tools"><span class="ring" :style="{'--progress':remaining*12+'deg'}" v-if="state.settings.countdown" :title="`距下一轮 ${remaining} 秒`"><b>{{remaining}}</b></span><button class="primary" :disabled="state.scan.busy" @click="scan"><Icon name="refresh"/>{{state.scan.busy?'更新中':'立即更新'}}</button><span class="status" :title="state.scan.status"><i :class="{live:current.reviewed&&!current.paused}"></i>{{current.status}}</span></div>
 <DisplayPicker :items="accounts" :selected="p.balance" @select="p.balance=$event"/>
 </div></header>
<div class="spread wrap group-bar"><div class="tabs"><button :class="{active:!p.rolling}" @click="p.rolling=false">今天</button><button :class="{active:p.rolling}" @click="p.rolling=true">近 24 小时</button></div>
 <div class="row wrap"><label class="check"><input type="checkbox" :checked="current.autoGroup" :disabled="changing||!current.autoGroup&&!!autoReason" :aria-describedby="autoReason?'auto-reason':undefined" @change="autoChange"/>自动选组</label>
 <small v-if="autoReason" id="auto-reason">{{autoReason}}</small>
 <div class="group-column">
  <ProviderRoutes v-if="current.autoGroup" :name="key" :notice="current.groupNotice">
   <span class="group-name" :title="pinned?caption(pinned):current.groupNotice||'查看识别详情'">{{pinned?caption(pinned):'未识别'}}</span>
   <small v-if="pinned&&unknown" class="warning">{{unknown}} 待核对</small>
  </ProviderRoutes>
  <ManualGroups v-else :name="key" :groups="displayGroups" :sessions="sessions">
   <span class="group-name" :title="pinned?caption(pinned):'手动选组'">{{pinned?caption(pinned):'手动选组'}}</span>
  </ManualGroups>
  <div class="additional" v-for="v in displayGroups.slice(1)" :key="v.groupId" :title="caption(v)">{{caption(v)}}</div>
 </div>
 <button @click="reprice=!reprice"><Icon name="calc" :size="16"/>重算</button></div></div>
<div class="row wrap" v-if="!current.autoGroup&&current.groupNotice"><span class="warning">{{current.groupNotice}}</span><button class="link" @click="tab='供应商';walletId='';page='供应商与钱包'">管理价格组</button></div>
<Reprice v-if="reprice" :fixed="key" :session="recent?.session" :serial="recent?.serial" mode="time"/>
<template v-if="report">
<Metrics :t="report.total" ledger/>
<section v-if="monitor" class="panel monitor"><div class="spread"><h2>近期缓存监控</h2><SessionPicker :items="monitor.sessions" :selected="monitor.selected" @select="readMinute"/></div>
<MinuteBars v-if="!hidden" :items="monitor.minutes" :end="monitor.end"/></section>
<section v-if="report.total.count" class="panel"><h2>模型明细</h2><Breakdown :rows="report.models" title="模型" :fixed="fixed?.models"/></section>
<section v-if="report.total.count" class="panel"><button class="plain section" @click="p.hours=!p.hours" :aria-expanded="p.hours">{{p.hours?'▾':'▸'}} 小时明细</button><Breakdown v-if="p.hours" :rows="report.hours" title="小时" :fixed="fixed?.hours"/></section>
</template></template></template>
<style scoped>
.usage-head .end{max-width:100%}
.group-bar,.group-bar>.row{align-items:flex-start}.group-bar>.row{max-width:100%}.group-bar>.row>small{padding:9px 0}
.group-column{display:grid;gap:4px;max-width:min(340px,42vw);min-width:0}
.group-name,.additional{text-overflow:ellipsis;overflow:hidden;white-space:nowrap}
.additional{font-size:13px;padding:4px 12px;border-left:2px solid var(--line);color:var(--muted);max-width:100%}
.group-column>button{justify-content:space-between}
</style>
