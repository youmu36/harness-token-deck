<script setup lang="ts">
import {reactive,ref,watch,computed,onBeforeUnmount,onMounted} from 'vue'
import MinutePicker from './MinutePicker.vue'
import {hidden,call,save,type Branch,now,state,source,groupPrice,activeVersions,date,label,money,vendor} from './store'
const props=defineProps<{mode:'time'|'branches'|'missing';fixed?:string;model?:string;session?:string;serial?:number}>()
const src=ref(props.fixed||source.value||state.sources[0].name),target=ref(''),ids=ref<number[]>([]),branches=ref<Branch[]>([])
const pickingAt=ref<number>()
function picking(open:boolean){pickingAt.value=open?now.value:undefined}
const end=computed(()=>Math.floor((pickingAt.value??now.value)/60000)*60000)
const start=computed(()=>Math.ceil(((pickingAt.value??now.value)-86400000)/60000)*60000)
const range=reactive({from:end.value-3600000,until:end.value})
watch([start,end],([min,max])=>{
 range.from=Math.max(min,Math.min(range.from,max-60000))
 range.until=Math.min(max,Math.max(range.until,range.from+60000))
})
const groups=computed(()=>Object.groupBy(branches.value,b=>b.session))

type Plan={scope:{session:string|null;verifiedOnly:boolean;source:string;target:string;from:number|null;until:number|null;branches:number[]|null;missing:string|null};id:string;count:number;skipped:number;missingPrice:number;impacts:{provider:string;group:string|null;factor:string|null;currency:string;count:number;before:number|null;after:number;walletDelta:number}[]}
type Suggestion={branch:number;session:string;slot:number;start:number;end:number;target:string;group:string;factor:string;count:number}
const suggestions=ref<Suggestion[]>([]),onlySession=ref(false)
const enabled=computed(()=>state.sources.find(s=>s.name===src.value)?.autoGroup)
watch([src,enabled,hidden],async([source,auto,off],_,cleanup)=>{
 suggestions.value=[]
 if(!auto||off||props.mode==='missing')return
 let live=true;cleanup(()=>{live=false})
 const data=await call<Suggestion[]>('suggestions',{source})
 if(live)suggestions.value=data
},{immediate:true})
const preview=ref<Plan>()
const restored=ref(false)
watch([src,hidden],async([s,off],[old])=>{if(old!==s&&!restored.value)ids.value=[];if(!off&&props.mode==='branches'){const data=await call<Branch[]>('branches',{source:s});if(src.value===s)branches.value=data}},{immediate:true})
watch(activeVersions,items=>{if(target.value&&!items.some(v=>v.id===target.value))target.value=''})
let generation=0
const planning=ref(false)
function discard(){
 generation++
 if(preview.value?.count)void call('discardPreview',{id:preview.value.id})
 preview.value=undefined
 restored.value=false
}
watch([src,target,ids,range,onlySession,()=>props.session],discard,{deep:true,flush:'sync'})
onBeforeUnmount(discard)
onMounted(async()=>{
 const id=generation
 const item=await call<Plan|null>('pendingPreview')
 if(!item||id!==generation)return
 const s=item.scope
 const mode=s.verifiedOnly?props.mode:s.branches?'branches':s.missing?'missing':'time'
 if(mode!==props.mode||props.fixed&&s.source!==props.fixed||props.model&&s.missing!==props.model)return
 if(s.session&&!s.verifiedOnly&&props.session!==s.session)return
 onlySession.value=!!s.session&&!s.verifiedOnly
 src.value=s.source
 target.value=s.target
 if(s.branches)ids.value=s.branches
 if(s.from!=null&&s.until!=null)Object.assign(range,{from:s.from,until:s.until})
 preview.value=item
 restored.value=true
})
async function plan(suggestion?:Suggestion){
 if(planning.value)return
 planning.value=true
 const id=++generation
 try{
 const result=await call<Plan>('preview',suggestion?
 {source:src.value,target:suggestion.target,verifiedOnly:true,session:suggestion.session,branches:[suggestion.branch]}:
 {source:src.value,target:target.value,session:onlySession.value?props.session:null,...(props.mode==='time'?range:props.mode==='missing'?{missing:props.model}:{branches:ids.value})})
 if(generation===id){preview.value=result;restored.value=false}
 else if(result.count)await call('discardPreview',{id:result.id})
 }finally{planning.value=false}
}
</script>
<template><section class="panel stack"><h2>{{mode==='branches'?'按分支重算':mode==='missing'?`补算 · ${model}`:'近 24 小时 · 完整分钟'}}</h2>
<div class="row wrap"><select v-if="!fixed" v-model="src" aria-label="选择来源"><option v-for="s in state.sources">{{s.name}}</option></select><select v-model="target" aria-label="目标报价"><option value="">选择目标价格组</option><option v-for="v in activeVersions" :value="v.id">{{label(v)}} · {{v.factor}}×</option></select></div>
<div class="stack" v-if="suggestions.length">
 <b>与已核对的请求不符</b>
 <div class="spread wrap" v-for="s in suggestions" :key="s.branch+s.target">
  <span>会话 {{s.slot}} · {{date(s.start)}} — {{date(s.end)}} · {{s.count}} 笔 → {{label(groupPrice(s.group))}} · {{s.factor}}×</span>
  <button :disabled="planning" @click="plan(s)">预览纠错</button>
 </div>
</div>
<template v-if="mode==='time'">
<label class="check" v-if="session"><input type="checkbox" v-model="onlySession"/>仅重算当前会话 {{serial}}</label>
<small v-if="enabled">没有当时密钥证据的请求需手动指定范围，当前密钥不会用于推算旧账。</small>
<div class="row wrap"><MinutePicker label="开始" v-model="range.from" :min="start" :max="range.until-60000" @open="picking"/><MinutePicker label="结束（不含）" v-model="range.until" :min="range.from+60000" :max="end" @open="picking"/></div>
<small>账务时间 {{date(start)}} 至 {{date(end)}} · 已选 {{(range.until-range.from)/60000}} 分钟</small>
</template>
<template v-if="mode==='branches'"><details v-for="(list,k) in groups" :key="k"><summary>会话 {{list?.[0].serial}} · {{date(list![0].started)}} · {{list?.[0].model}} · {{list?.length}} 个分支</summary><button class="link" @click="ids=[...new Set([...ids,...(list||[]).filter(x=>x.eligible).map(x=>x.id)])]">选择合格分支</button><label class="check" v-for="b in list"><input type="checkbox" v-model="ids" :value="b.id" :disabled="!b.eligible"/>分支 {{b.number}} · {{date(b.first)}} — {{date(b.last)}} · {{b.eligible?b.state:'已超出七天'}}</label></details><p v-if="!branches.length" class="muted">暂无实时分支</p></template>
<button :disabled="planning||!target||mode==='branches'&&!ids.length" @click="plan()">预览变更</button>
<template v-if="preview"><div class="row"><small v-if="restored">已恢复上次预览，请重新核对后确认。</small><button class="link" @click="discard">放弃预览</button></div><b>变更 {{preview.count}} 笔 · 跳过 {{preview.skipped}} 笔（缺价 {{preview.missingPrice}}，无变化 {{preview.skipped-preview.missingPrice}}）</b>
<div v-for="(p,i) in preview.impacts" class="spread"><span>{{i===preview.impacts.length-1?'目标':'原价'}} · {{p.group?vendor(p.provider)?.provider.name+' · '+p.group+' · '+p.factor+'×':'未选价格组'}}</span><span>{{i===preview.impacts.length-1?money(p.after,p.currency):money(p.before,p.currency)}} · 钱包变动 {{p.provider?money(p.walletDelta,vendor(p.provider)?.provider.currency):'—'}}</span></div>
<button class="primary" :disabled="!preview.count" @click="save('confirm',{id:preview.id},'重算已提交').then(ok=>{if(ok){preview=undefined;suggestions=[]}})">确认重算</button></template></section></template>
