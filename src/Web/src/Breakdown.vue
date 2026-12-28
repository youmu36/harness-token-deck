<script setup lang="ts">
import {computed} from 'vue'
import {type Totals,amounts,pct,num,speed} from './store'
const props=defineProps<{rows:Record<string,Totals>;ordered?:string[];title:string;combined?:boolean;remote?:boolean;fixed?:Record<string,Pick<Totals,'basis'|'tps'>>}>()
const entries=computed(()=>(props.ordered??Object.keys(props.rows)).map(k=>[k,props.rows[k]] as const))
const populated=computed(()=>entries.value.some(([,t])=>t.count))
</script>
<template><div class="table"><table v-if="populated"><thead><tr><th>{{title}}</th><th>新增输入</th><th>缓存命中</th><th>输出</th><th v-if="!combined">命中率</th><th>总 Token</th><th v-if="!combined">吞吐 TPS</th><th>{{combined?'合计估算':remote?'设备估算':'本地估算'}}</th></tr></thead>
<tbody><tr v-for="[k,t] in entries" :key="k"><th :title="String(k)">{{k}}</th><td>{{num(t.fresh)}}</td><td>{{t.cacheSamples?num(t.read):'—'}}</td><td>{{num(t.count?t.output:null)}}</td><td v-if="!combined">{{pct(t.rate)}}</td><td>{{num(t.count?t.total:null)}}</td><td v-if="!combined">{{fixed?(fixed[k]?speed(fixed[k]):'—'):speed(t)}}</td><td>{{amounts(t.cost)}}<small v-if="t.unknown">{{t.unknown}} 笔未计价</small></td></tr></tbody></table><div class="empty" v-if="!populated">该时段暂无记录</div></div></template>

<style scoped>
.table{max-height:420px;overflow:auto;overscroll-behavior:contain}
thead th{position:sticky;top:0;z-index:1;background:var(--surface)}
</style>
