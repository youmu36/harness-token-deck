<script setup lang="ts">
import {computed,ref} from 'vue'
import {type Totals,num,pct,date,amounts} from './store'
const props=defineProps<{items:Totals[];labels:string[];combined?:boolean}>()
const active=ref(-1),max=computed(()=>Math.max(1,...props.items.map(x=>x.total)))
function label(i:number){return props.labels[i]}
function info(i:number){const t=props.items[i];return `${label(i)}  `+(t.count?`${props.combined?num(t.count)+' 笔请求':'命中率 '+pct(t.rate)} · 新增 ${num(t.fresh)} · 命中 ${t.cacheSamples?num(t.read):'—'} · 输出 ${num(t.output)} · 总计 ${num(t.total)}${props.combined?'':' · TPS '+num(t.tps,1)} · ${amounts(t.cost)}${t.compact?' · 上下文压缩':''}`:'暂无样本')}
</script>
<template><div class="chart history">
 <div class="axis"><span v-for="n in [100,75,50,25,0]">{{num(Math.round(max*n/100))}}</span></div>
 <div class="plot" @mouseleave="active=-1" @focusout="active=-1">
   <div class="line" v-for="n in [0,25,50,75,100]" :style="{top:n+'%'}"></div>
   <div v-if="items.every(t=>!t.count)" class="void">该时段暂无记录</div>
   <button v-for="(t,i) in items" :key="i" class="bar" :aria-label="info(i)" @focus="active=i" @mouseenter="active=i" @keydown.left.prevent="(($event.currentTarget as HTMLElement).previousElementSibling as HTMLElement)?.focus()" @keydown.right.prevent="(($event.currentTarget as HTMLElement).nextElementSibling as HTMLElement)?.focus()" :tabindex="active===i||active<0&&i===0?0:-1">
    <i :style="{height:(t.input-t.read)*100/max+'%'}"></i><i class="read" :style="{height:t.read*100/max+'%'}"></i><i class="out" :style="{height:t.output*100/max+'%'}"></i>
    <span v-if="i%Math.ceil(items.length/7)===0">{{label(i).slice(-5)}}</span>
   </button>
   <div v-if="active>=0&&items[active]" class="tip" role="tooltip">{{info(active)}}</div>
 </div>
</div></template>
