<script setup lang="ts">
import {computed,ref,nextTick} from 'vue'
import {date,pct,speed,amounts,num,type SessionInfo} from './store'
import Icon from './Icon.vue'
const props=defineProps<{items:SessionInfo[];selected:string|null}>()
const emit=defineEmits<{select:[id:string]}>()
const current=computed(()=>props.items.find(s=>s.session===props.selected))
const panel=ref<HTMLElement>(),trigger=ref<HTMLButtonElement>(),open=ref(false)
const limit=ref(50)
const shown=computed(()=>{
 const first=props.items.slice(0,limit.value)
 if(current.value&&!first.includes(current.value))first.push(current.value)
 return first
})
function millions(tokens:number){return (Math.trunc(tokens/10000)/100).toFixed(2)+'M'}
function close(){open.value=false;trigger.value?.focus()}
function move(dir:number){
 const buttons=Array.from(panel.value?.querySelectorAll('button')??[])
 const i=buttons.indexOf(document.activeElement as HTMLButtonElement)
 buttons[(i+dir+buttons.length)%buttons.length]?.focus()
}
async function toggle(){
 open.value=!open.value
 if(open.value){limit.value=50;await nextTick();panel.value?.querySelector<HTMLButtonElement>('[aria-selected=true]')?.focus()}
}
function blur(e:FocusEvent){
 if(!(e.currentTarget as HTMLElement).contains(e.relatedTarget as Node|null))open.value=false
}
</script>
<template>
<div class="picker" @focusout="blur" @keydown.esc.prevent="close">
 <button class="trigger" ref="trigger" :disabled="!current" aria-label="统计会话" :aria-expanded="open" aria-haspopup="listbox" @click="toggle" @keydown.down.prevent="toggle">
  <template v-if="current">
   <b>会话 {{current.serial}}</b><span class="model" :title="current.model">{{current.model}}</span>
   <small :title="date(current.started,true)">{{date(current.started).slice(-5)}} 开始</small>
   <span>命中率 <b>{{pct(current.rate)}}</b></span><span title="最近三个有输出分钟，≈ 表示含估算">TPS <b>{{speed(current)}}</b></span>
   <span :title="num(current.tokens)+' Token · '+current.unknown+' 笔未定价'">估算{{current.unknown?'小计':'成本'}} <b>{{amounts(current.cost)}}</b></span>
   <small>{{current.state}}</small>
  </template>
  <template v-else>暂无会话数据</template><Icon name="down" :size="14"/>
 </button>
 <div v-if="open" ref="panel" role="listbox" aria-label="切换会话" @keydown.down.prevent="move(1)" @keydown.up.prevent="move(-1)">
  <button v-for="s in shown" :key="s.session" role="option" :aria-selected="s.session===selected" tabindex="-1" @click="emit('select',s.session);close()">
   <span class="session-heading"><b>会话 {{s.serial}}</b><span class="name" :title="s.model">{{s.model}}</span>
    <small>{{date(s.started,true)}} 开始</small><small>{{s.state}}</small></span>
   <small class="session-stats"><span>会话命中率 {{pct(s.rate)}}</span><span>平均 TPS {{speed({tps:s.averageTps,basis:s.averageBasis})}}</span>
    <span :title="num(s.tokens)+' Token'">{{millions(s.tokens)}} Token</span>
    <span class="cost" :title="amounts(s.cost)">估算成本 <b>{{amounts(s.cost)}}</b></span><span v-if="s.unknown" class="warning">{{s.unknown}} 笔未定价</span></small>
  </button>
  <button v-if="shown.length<items.length" @click="limit+=50">再显示 50 个会话 · {{shown.length}} / {{items.length}}</button>
 </div>
</div>
</template>
<style scoped>
.picker{position:relative;min-width:0;max-width:100%}
.trigger{flex-wrap:wrap;gap:6px 14px;justify-content:flex-start;font-size:12px;font-weight:400}
.model,.session-heading{font-size:14px}
.model{max-width:175px}
.model,.name,.cost{white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
b{color:var(--accent)}
[role=listbox]{position:absolute;top:calc(100% + 6px);right:0;width:500px;max-width:calc(100vw - 158px);z-index:2;max-height:260px;overflow:auto;background:var(--surface);border:1px solid var(--line);box-shadow:0 12px 36px #0002;border-radius:12px;padding:6px}
[role=option]{display:grid;grid-template-columns:minmax(0,1fr);text-align:left;gap:3px;padding:7px 10px;width:100%;white-space:nowrap;border-color:transparent}
.session-heading,.session-stats{display:flex;align-items:baseline;gap:12px;font-variant-numeric:tabular-nums}
.name,.cost{min-width:0}
.session-heading small,.session-stats span:not(.cost){flex:none}
@media(max-width:900px){.picker{margin-left:auto}.session-heading,.session-stats{gap:9px}}
[aria-selected=true]{background:var(--soft)}
</style>
