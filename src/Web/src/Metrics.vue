<script setup lang="ts">
import {computed} from 'vue'
import {type Totals,amounts,pct,num,short} from './store'
import Icon from './Icon.vue'
const props=defineProps<{t:Totals;ledger?:boolean;combined?:boolean;remote?:boolean}>()
const cards=computed(()=>{
 const t=props.t, partial=t.count>t.cacheSamples, unknown=t.unknown>0
 const token=(name:string,icon:string,value:number|null,hint='')=>({
  name,icon,title:value==null?'—':num(value)+' Token',
  value:props.ledger&&value!=null?num(value/10000,value<10000?4:2):short(value),
  hint:hint||(props.ledger?'':'Token'),unit:props.ledger?'万':''
 })
 return [
  token('新增输入','down',t.fresh,partial?'拆分不完整':''),
  token('缓存命中','cache',t.cacheSamples?t.read:null,partial?'已知部分':''),
  token('输出','up',t.count?t.output:null),
  props.combined?{name:'请求数',icon:'sum',value:num(t.count),hint:'笔'}:{name:'缓存命中率',icon:'rate',value:pct(t.rate),hint:num(t.cacheSamples)+' 笔可确认'},
  token('总 Token','sum',t.count?t.total:null,num(t.count)+' 笔请求'),
  {name:props.combined?'合计估算':props.remote?'设备估算':'本地估算',icon:'coin',value:amounts(t.cost),hint:unknown?num(t.unknown)+' 笔未定价':'按币种'}
 ]
})
</script>
<template>
<div class="metrics">
 <div class="card metric" v-for="c in cards" :key="c.name">
  <div class="row"><Icon :name="c.icon"/>{{c.name}}</div>
  <strong :title="'title' in c?c.title:c.value" :class="{smaller:c.value.length>9}">{{c.value}}</strong>
  <small class="unit-line">{{c.hint}}<span v-if="'unit' in c&&c.unit">{{c.unit}}</span></small>
 </div>
</div>
</template>
