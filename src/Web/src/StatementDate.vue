<script setup lang="ts">
import {computed,ref,watch} from 'vue'
import {call,hidden,revision} from './store'
const props=defineProps<{provider:string;remote:boolean;monthly?:boolean;periodId?:string}>()
const value=defineModel<string>({required:true})
const keys=ref<string[]>([]),open=ref(false),month=ref(''),ready=ref(false)
const trigger=ref<HTMLButtonElement>(),above=ref(false)
const index=computed(()=>keys.value.indexOf(value.value))
const months=computed(()=>[...new Set(keys.value.map(d=>d.slice(0,7)))])
const days=computed(()=>{
 if(!month.value)return []
 const first=new Date(month.value+'-01T00:00Z')
 const count=new Date(Date.UTC(first.getUTCFullYear(),first.getUTCMonth()+1,0)).getUTCDate()
 return Array.from({length:count},(_,i)=>month.value+'-'+String(i+1).padStart(2,'0'))
})
const start=computed(()=>(new Date(month.value+'-01T00:00Z').getUTCDay()+6)%7+1)
watch([revision,hidden,()=>props.provider,()=>props.remote,()=>props.monthly,()=>props.periodId],async(_,__,cleanup)=>{
 if(hidden.value)return
 let live=true
 cleanup(()=>{live=false})
 const data=await call<string[]>('statementDates',{provider:props.provider,periodId:props.periodId,remote:props.remote,monthly:!!props.monthly})
 if(!live)return
 const latest=!value.value||value.value===keys.value[0]
 keys.value=data;ready.value=true
 if(latest||!data.includes(value.value))value.value=data[0]||''
 if(!months.value.includes(month.value))month.value=value.value.slice(0,7)
},{immediate:true})
function select(key:string){value.value=key;month.value=key.slice(0,7);open.value=false;trigger.value?.focus()}
function toggle(){
 const box=trigger.value?.getBoundingClientRect()
 above.value=!!box&&innerHeight-box.bottom<330&&box.top>innerHeight-box.bottom
 month.value=value.value.slice(0,7);open.value=!open.value
}
function blur(e:FocusEvent){if(!(e.currentTarget as HTMLElement).contains(e.relatedTarget as Node|null))open.value=false}
</script>
<template>
<div class="row calendar" @keydown.esc.prevent="open=false;trigger?.focus()" @focusout="blur">
 <template v-if="value">
  <button :disabled="index<0||index>=keys.length-1" :aria-label="monthly?'上个月':'上一个有记录的日期'" @click="select(keys[index+1])">‹</button>
  <select v-if="monthly" v-model="value" aria-label="账本月份"><option v-for="m in months" :key="m">{{m}}</option></select>
  <template v-else>
   <button ref="trigger" aria-label="选择流水日期" :aria-expanded="open" @click="toggle">{{value}}　⌄</button>
   <div class="panel popup" :class="{above}" v-if="open">
    <select v-model="month" aria-label="有流水的月份"><option v-for="m in months" :key="m">{{m}}</option></select>
    <div class="dates">
     <small v-for="d in '一二三四五六日'" :key="d">{{d}}</small>
     <button v-for="(day,i) in days" :key="day" :aria-label="day" :disabled="!keys.includes(day)" :class="{primary:value===day}" :style="i?{}:{gridColumnStart:start}" @click="select(day)">{{+day.slice(-2)}}</button>
    </div>
   </div>
  </template>
  <button :disabled="index<=0" :aria-label="monthly?'下个月':'下一个有记录的日期'" @click="select(keys[index-1])">›</button>
 </template>
 <small v-else>{{ready?'暂无可选日期':'正在读取日期…'}}</small>
</div>
</template>
<style scoped>
.calendar{position:relative;gap:6px}.calendar>button{font-variant-numeric:tabular-nums}
.popup{position:absolute;left:0;top:calc(100% + 6px);width:292px;z-index:4;padding:14px;box-shadow:0 12px 42px #1113}
.popup.above{top:auto;bottom:calc(100% + 6px)}.popup{max-height:min(340px,48dvh);overflow:auto}.popup select{width:100%;max-width:none}.dates{display:grid;grid-template-columns:repeat(7,1fr);gap:3px;text-align:center;margin-top:12px}
.dates button{padding:0;min-height:32px;border:0}.dates button:disabled{background:none;opacity:.34;font-weight:400}
</style>
