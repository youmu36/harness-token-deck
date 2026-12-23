<script setup lang="ts">
import {computed,ref,nextTick,watch} from 'vue'
import {money,wallet,type BalanceCard} from './store'
import Icon from './Icon.vue'
const props=defineProps<{items:BalanceCard[];selected?:string}>()
const emit=defineEmits<{select:[id:string]}>()
const current=computed(()=>props.items.find(w=>w.provider.id===props.selected)??props.items[0])
const multiple=computed(()=>props.items.length>1)
const open=ref(false),trigger=ref<HTMLButtonElement>(),panel=ref<HTMLElement>()
function amount(w:BalanceCard){return money(w.available.amount,w.provider.currency,2)}
function close(){open.value=false;trigger.value?.focus()}
function choose(id:string){emit('select',id);close()}
async function toggle(){
 if(!multiple.value){
  if(current.value)wallet(current.value.provider.id)
  return
 }
 open.value=!open.value
 if(open.value){await nextTick();panel.value?.querySelector<HTMLButtonElement>('[aria-selected=true]')?.focus()}
}
function move(dir:number){
 const options=Array.from(panel.value?.querySelectorAll('button')??[])
 const i=options.indexOf(document.activeElement as HTMLButtonElement)
 options[(i+dir+options.length)%options.length]?.focus()
}
function blur(e:FocusEvent){if(!(e.currentTarget as HTMLElement).contains(e.relatedTarget as Node|null))open.value=false}
watch(multiple,v=>{if(!v)open.value=false})
</script>
<template>
<div v-if="current" class="balances" @focusout="blur" @keydown.esc.prevent="close">
 <button class="balance-card" ref="trigger" :aria-haspopup="multiple?'listbox':undefined" :aria-expanded="multiple?open:undefined"
  :title="current.provider.name+' · '+(multiple?'切换显示余额':'查看钱包')" @click="toggle" @keydown.down.prevent="multiple&&!open&&toggle()">
  <span>{{current.provider.name}}</span><b>余额 {{amount(current)}}</b><small>{{current.available.source}}</small>
  <Icon :name="multiple?'down':'arrow'" :size="15"/>
 </button>
 <div v-if="open" class="balance-menu">
  <div ref="panel" role="listbox" aria-label="切换显示余额" @keydown.down.prevent="move(1)" @keydown.up.prevent="move(-1)">
   <button v-for="a in items" :key="a.provider.id" role="option" :aria-selected="a===current" tabindex="-1"
    :title="a.provider.name+' · '+amount(a)" @click="choose(a.provider.id)">
    <span>{{a.provider.name}}</span><small>{{a.available.source}}</small><b>{{amount(a)}}</b>
    <Icon v-if="a===current" name="check" :size="15"/>
   </button>
  </div>
  <div class="spread"><small>只切换余额显示</small><button class="link" @click="wallet(current.provider.id)">查看钱包<Icon name="arrow" :size="14"/></button></div>
 </div>
</div>
<span v-else class="muted">余额 —</span>
</template>
<style scoped>
.balances{position:relative;max-width:min(440px,100%)}
.balance-card{padding:8px 14px;gap:9px;border-radius:10px;box-shadow:var(--shadow)}
span,b{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
b{color:var(--accent)}
button>span{flex:1;text-align:left}
.balance-menu{position:absolute;right:0;top:calc(100% + 6px);width:max(100%,350px);max-width:68vw;z-index:6;padding:6px;border-radius:12px;background:var(--surface);border:1px solid var(--line);box-shadow:0 12px 36px #0002}
[role=listbox]{max-height:min(300px,45vh);overflow:auto}
[role=option]{display:grid;width:100%;grid-template-columns:minmax(0,1fr) auto minmax(0,max-content) 15px;border-color:transparent;gap:12px}
[aria-selected=true]{color:var(--accent);background:var(--soft)}
.spread{margin:5px 6px 0;padding:6px 4px 0;border-top:1px solid var(--line)}
@media(max-width:900px){.balance-menu{right:auto;left:0;max-width:100%;min-width:min(315px,55vw)}}
</style>
