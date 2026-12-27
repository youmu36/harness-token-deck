<script setup lang="ts">
import {computed,ref} from 'vue'
import {type Minute,speed,pct,date,amounts} from './store'
const props=defineProps<{items:(Minute|null)[];end:number}>()
const active=ref(-1)
function label(i:number){return date(props.end-(60-i)*60000).slice(-5)}
function marker(flags:number){
 return flags & 4 ? 'context-compact' : flags & 1 ? 'cache-bust' : flags & 2 ? 'cache-loss' : ''
}
function flags({flags}:Minute){
 const cache=flags&1?' · 缓存击穿':flags&2?' · 缓存大量未命中':''
 return cache+(flags&4?' · 上下文压缩':'')
}
const tips=computed(()=>props.items.map((t,i)=>label(i)+(t?'　命中率 '+pct(t.rate)+' · TPS '+speed(t)+' · 估算成本 '+(t.cost?amounts(t.cost):'—')+flags(t):'　暂无样本')))
</script>
<template><div class="chart" >
 <div class="axis"><span v-for="n in [100,75,50,25,0]">{{n+'%'}}</span></div>
 <div class="plot" @mouseleave="active=-1" @focusout="active=-1">
   <div class="line" v-for="n in [0,25,50,75,100]" :style="{top:n+'%'}"></div>
   <div v-if="!items.some(Boolean)" class="void">暂无完整分钟样本</div>
   <button v-for="(t,i) in items" :key="i" class="bar" :aria-label="tips[i]" @focus="active=i" @mouseenter="active=i" @keydown.left.prevent="(($event.currentTarget as HTMLElement).previousElementSibling as HTMLElement)?.focus()" @keydown.right.prevent="(($event.currentTarget as HTMLElement).nextElementSibling as HTMLElement)?.focus()" :tabindex="active===i||active<0&&i===0?0:-1">
    <i v-if="t?.rate!=null" :style="{height:t.rate+'%'}" :class="{zero:Number(t.rate)===0}"></i>
    <em v-if="t && marker(t.flags)" aria-hidden="true" :class="marker(t.flags)"></em>
    <span v-if="i%Math.ceil(items.length/7)===0">{{label(i).slice(-5)}}</span>
   </button>
   <div v-if="active>=0&&items[active]" class="tip" role="tooltip">{{tips[active]}}</div>
 </div>
</div></template>
