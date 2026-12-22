<script setup lang="ts">
import {computed,ref,nextTick,watch} from 'vue'
import {date,state} from './store'
const props=defineProps<{label:string;min:number;max:number}>()
const emit=defineEmits<{open:[value:boolean]}>()
const value=defineModel<number>({required:true})
const hour=(ms:number)=>ms-((ms/60000+state.settings.offset)%60)*60000
const hours=computed(()=>{
 const first=hour(props.min),last=hour(props.max)
 return Array.from({length:1+(last-first)/3600000},(_,i)=>first+i*3600000)
})
const minutes=computed(()=>{
 const first=Math.max(hour(value.value),props.min)
 const last=Math.min(hour(value.value)+59*60000,props.max)
 return Array.from({length:1+(last-first)/60000},(_,i)=>first+i*60000)
})
const above=ref(false),alignRight=ref(false),open=ref(false),panel=ref<HTMLElement>(),trigger=ref<HTMLButtonElement>()
const activeHour=computed(()=>hour(value.value))
const loop=computed(()=>minutes.value.length===60)
const row=32
function center(){
 const [h,m]=panel.value?.querySelectorAll<HTMLElement>('[role=listbox]')??[]
 if(!h||!m)return
 h.scrollTop=hours.value.indexOf(activeHour.value)*row
 m.scrollTop=(minutes.value.indexOf(value.value)+(loop.value?61:0))*row
}
watch(open,v=>emit('open',v),{flush:'sync'})
watch([open,value],async()=>{if(open.value){await nextTick();center()}},{flush:'post'})
function rotate(e:Event){
 if(!loop.value)return
 const list=e.currentTarget as HTMLElement,cycle=61*row
 if(list.scrollTop<cycle/2)list.scrollTop+=cycle
 else if(list.scrollTop>=cycle*1.5)list.scrollTop-=cycle
}
function chooseHour(h:number){
 value.value=Math.min(props.max,Math.max(props.min,h+value.value-activeHour.value))
}
function move(column:number,step:number){
 const items=column===0?hours.value:minutes.value
 const idx=items.indexOf(column===0?activeHour.value:value.value)+step
 if(column===0)chooseHour(items[Math.min(items.length-1,Math.max(0,idx))])
 else value.value=items[loop.value?(idx+60)%60:Math.min(items.length-1,Math.max(0,idx))]
}
function close(){open.value=false;trigger.value?.focus({preventScroll:true})}
async function toggle(){
 above.value=(trigger.value?.getBoundingClientRect().bottom??0)+186>window.innerHeight
 alignRight.value=(trigger.value?.parentElement?.getBoundingClientRect().left??0)+264>window.innerWidth
 open.value=!open.value
 if(open.value){await nextTick();panel.value?.querySelector<HTMLElement>('[role=listbox]')?.focus({preventScroll:true})}
}
function blur(e:FocusEvent){
 if(!(e.currentTarget as HTMLElement).contains(e.relatedTarget as Node|null))open.value=false
}
</script>
<template>
<div class="row minute-picker" @focusout="blur" @keydown.esc.prevent="close">
 <span>{{label}}</span>
 <button ref="trigger" :aria-label="label+'时间 '+date(value)" :aria-expanded="open" aria-haspopup="dialog" @click="toggle" @keydown.down.prevent="toggle">{{date(value)}} ▾</button>
 <div v-if="open" class="wheels" :class="{above,alignRight}" ref="panel" role="dialog" :aria-label="label+'时间'" @keydown.enter.prevent="close">
  <div v-for="(items,col) in [hours,minutes]" :key="col" role="listbox" tabindex="0" :aria-label="label+(col?'分钟':'日期与小时')" :aria-activedescendant="label+col+'-'+(col?value:activeHour)"
    @keydown.up.prevent="move(col,-1)" @keydown.down.prevent="move(col,1)" @scroll="col&&rotate($event)">
   <template v-for="n in col&&loop?3:1" :key="n">
    <div v-if="n>1" aria-hidden="true" class="spacer"></div>
    <button v-for="m in items" :key="m" tabindex="-1" :id="!col||!loop||n===2?label+col+'-'+m:undefined"
     :aria-hidden="!!col&&loop&&n!==2" role="option" :aria-selected="m===(col?value:activeHour)"
     @mousedown.prevent @click="col?(value=m,close()):chooseHour(m)">{{col?date(m).slice(-2)+' 分':date(m).slice(0,-3)+' 时'}}</button>
   </template>
  </div>
 </div>
</div>
</template>
<style scoped>
.minute-picker{position:relative;gap:6px;font-size:13px;font-variant-numeric:tabular-nums}
.wheels{display:flex;gap:6px;padding:6px;position:absolute;top:calc(100% + 5px);left:0;z-index:5;border:1px solid var(--line);border-radius:12px;background:var(--surface);box-shadow:0 10px 32px #0002}
.above{top:auto;bottom:calc(100% + 5px)}
.alignRight{left:auto;right:0}
[role=listbox]{height:160px;overflow-y:auto;overscroll-behavior:contain;padding-block:64px;scrollbar-width:thin;min-width:86px;outline-offset:1px;border-radius:7px}
[role=listbox]:first-child{min-width:142px}
[role=option],.spacer{width:100%;height:32px;min-height:32px;border:0;background:none;font-size:13px;padding:0 5px}
[aria-selected=true]{background:var(--soft);color:var(--accent);font-weight:650}
[role=option]:hover{background:var(--nav)}
</style>
