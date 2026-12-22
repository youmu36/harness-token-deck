<script setup lang="ts">
import {computed,ref,onMounted,onBeforeUnmount,watch} from 'vue'
import {ask} from './confirm'
import {activeVersions,changing,current,date,label,save,type SessionInfo,type Version} from './store'
import Icon from './Icon.vue'
const props=defineProps<{groups:Version[];sessions:SessionInfo[];name:string}>()
const open=ref(false),trigger=ref<HTMLButtonElement>()
const limit=ref(50)
watch(open,()=>limit.value=50)
function outside(e:Event){
 if(open.value && !(trigger.value?.parentElement?.contains(e.target as Node)) && !(e.target as HTMLElement).closest('dialog'))open.value=false
}
onMounted(()=>document.addEventListener('click',outside,true))
onBeforeUnmount(()=>document.removeEventListener('click',outside,true))
const ids=computed(()=>props.groups.map(v=>v.groupId))
const choices=computed(()=>[...props.groups,...activeVersions.value.filter(v=>!ids.value.includes(v.groupId))])
function close(){open.value=false;trigger.value?.focus()}
function blur(e:FocusEvent){
 if(!(e.currentTarget as HTMLElement).contains(e.relatedTarget as Node|null))open.value=false
}
async function choose(v:Version,pin:boolean){
 const id=v.groupId,rest=ids.value.filter(k=>k!==id)
 const checked=rest.length!==ids.value.length
 const groups=pin?[id,...(ids.value.length>1?rest:[])]:checked?rest:[...ids.value,id]
 const affected=props.sessions.filter(s=>s.assignedGroup&&!groups.includes(s.assignedGroup))
 if(ids.value[0]!==groups[0]||affected.length){
  const next=props.groups.concat(v).find(x=>x.groupId===groups[0])
  const change=next?'将「'+label(next)+'」置顶，供新会话和跟随置顶的会话使用。':'取消所有分组，后续用量暂不计价。'
  const removed=affected.length?'另有 '+affected.length+' 个会话将取消指定并跟随置顶。':''
  if(!await ask(change+removed+'历史费用不变。','切换价格组','确认切换'))return
 }
 if(await save('manualGroups',{source:props.name,groups},'已更新手动分组')){
  if(pin)close()
 }
}
async function assign(s:SessionInfo,event:Event){
 const input=event.target as HTMLSelectElement,group=input.value||null
 input.value=s.assignedGroup||''
 const next=props.groups.find(v=>v.groupId===group)
 if(!await ask(date(s.started)+' 开始的会话 '+s.serial+' 此后'+(next?'使用「'+label(next)+'」':'跟随置顶组')+'。历史费用不变。','指定会话分组','确认指定'))return
 await save('assignSession',{source:props.name,session:s.session,group},'已更新会话分组')
}
</script>
<template>
<div class="manual" @keydown.esc.prevent="close" @focusout="blur">
 <button ref="trigger" aria-label="当前价格组" :aria-expanded="open" @click="open=!open">
  <slot/><Icon name="down" :size="14"/>
 </button>
 <div v-if="open" class="group-menu stack">
  <div class="spread"><b>手动分组</b><small>新会话跟随置顶组</small></div>
  <div v-if="!choices.length" class="empty">请先在供应商中创建价格组并保存报价</div>
  <div class="row choice" v-for="v in choices" :key="v.groupId">
   <div class="grow">{{label(v)}} · {{v.factor}}×
    <small>{{ids[0]===v.groupId?'置顶':ids.includes(v.groupId)?'已勾选':'未勾选'}}</small>
   </div>
   <button :disabled="changing||ids[0]===v.groupId" @click="choose(v,true)">切换</button>
   <button :disabled="changing" :aria-pressed="ids.includes(v.groupId)" @click="choose(v,false)">{{ids.includes(v.groupId)?'取消勾选':'勾选'}}</button>
  </div>
  <template v-if="groups.length>1&&current?.reviewed&&!current.paused">
   <div class="setting"><b>指定会话分组</b><small>指定后仅影响这个会话的新请求，历史费用可通过重算调整。</small></div>
   <small v-if="!sessions.length">等待会话开始</small>
   <label v-for="s in sessions.slice(0,limit)" :key="s.session" class="spread">
    <span>会话 {{s.serial}} · {{s.model}}<small>{{date(s.started)}} 开始 · {{s.state}}</small></span>
    <select :aria-label="'会话 '+s.serial+' 分组'" :disabled="changing" :value="s.assignedGroup||''" @change="assign(s,$event)">
     <option value="">跟随置顶</option>
     <option v-for="v in groups" :key="v.groupId" :value="v.groupId">{{label(v)}}</option>
    </select>
   </label>
   <button v-if="sessions.length>limit" @click="limit+=50">再显示 50 个会话 · {{limit}} / {{sessions.length}}</button>
  </template>
 </div>
</div>
</template>
<style scoped>
.manual{position:relative;max-width:100%}.manual>button{max-width:100%}
.group-menu{position:absolute;right:0;top:calc(100% + 6px);width:min(464px,68vw);max-height:min(440px,55vh);overflow:auto;z-index:5;background:var(--surface);box-shadow:0 12px 36px #0002;border:1px solid var(--line);border-radius:12px;padding:16px;gap:12px;overflow-wrap:anywhere}
.choice button{min-width:60px}.choice button:last-child{min-width:84px}
[aria-pressed=true],b{color:var(--accent)}.spread select{width:48%;flex:none}.setting small{margin:0}
</style>
