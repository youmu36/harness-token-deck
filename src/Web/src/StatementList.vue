<script setup lang="ts" generic="T">
import {computed,nextTick,ref,watch} from 'vue'
import {hidden,revision,money} from './store'
import {useRead} from './reports'
const props=defineProps<{provider:string;currency?:string;remote:boolean;periodId?:string;day:string;label:string}>()
defineSlots<{default(props:{row:T}):any}>()
const page=ref(0),box=ref<HTMLElement>(),first=ref(0),heights=ref<number[]>([])
const {read,data,loading,cancel}=useRead<{rows:T[];more:boolean;sharedDay?:{income:string;gift:string;refund:string;expense:{amount:string|null;source:string}}}>('statement')
const count=computed(()=>data.value?.rows.length??0)
const rows=computed(()=>data.value?.rows.slice(first.value,first.value+24)||[])
const height=(i:number)=>heights.value[i]||70
function span(start:number,end:number){
 let n=0
 for(let i=start;i<end;i++)n+=height(i)
 return n
}
function scroll(){
 const el=box.value
 if(!el)return
 let i=0,top=el.scrollTop
 while(i<count.value&&top>=height(i)){top-=height(i);i++}
 first.value=Math.min(Math.max(0,i-5),Math.max(0,count.value-24))
}
function measure(){
 const el=box.value
 if(!el)return
 const h=heights.value.slice()
 el.querySelectorAll<HTMLElement>(':scope > .movement').forEach((row,i)=>h[first.value+i]=row.offsetHeight)
 heights.value=h
}
watch([rows,box],()=>nextTick(measure),{flush:'post'})
watch([()=>props.day,()=>props.provider,()=>props.remote],()=>{page.value=0;first.value=0;heights.value=[];cancel()},{flush:'sync'})
watch([()=>props.provider,()=>props.day,()=>props.remote,revision,page,hidden],(_,old)=>{
 if(hidden.value||!props.day)return
 const same=old?.[0]===props.provider&&old[1]===props.day&&old[2]===props.remote&&old[4]===page.value
 if(!same){first.value=0;heights.value=[];box.value?.scrollTo(0,0)}
 cancel(!same)
 void read({provider:props.provider,periodId:props.periodId,remote:props.remote,day:props.day,page:page.value},({rows:items})=>{
  if(!items.length&&page.value>0){page.value--;return false}
  if(first.value>=items.length)first.value=0
  return true
 })
},{immediate:true})
</script>
<template>
<div v-if="data?.sharedDay&&currency" class="row wrap">
 <b>共享日合计</b>
 <span>本金 {{money(data.sharedDay.income,currency)}}</span>
 <span>赠送 {{money(data.sharedDay.gift,currency)}}</span>
 <span>消费 {{money(data.sharedDay.expense.amount,currency)}}</span>
 <span>退款 {{money(data.sharedDay.refund,currency)}}</span>
 <small>{{data.sharedDay.expense.source}} · 本机观测仅供核对</small>
</div>
<div ref="box" class="ledger-scroll" :aria-label="label" :aria-busy="loading" tabindex="0" @scroll="scroll">
 <div v-if="!count" class="empty">{{loading?'正在读取流水…':data?.sharedDay?'当天暂无本机观测':'当天暂无流水'}}</div>
 <div aria-hidden="true" :style="{height:span(0,first)+'px'}"></div>
 <template v-for="(row,i) in rows" :key="page*100+first+i"><slot :row="row"/></template>
 <div aria-hidden="true" :style="{height:span(first+rows.length,count)+'px'}"></div>
</div>
<div v-if="page||data?.more" class="row">
 <button :disabled="!page||loading" @click="page--">上一批</button>
 <small>当天第 {{page+1}} 批 · {{count}} 条</small>
 <button :disabled="!data?.more||loading" @click="page++">加载当天更多流水</button>
</div>
</template>
