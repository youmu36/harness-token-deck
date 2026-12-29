<script setup lang="ts">
import {date,money} from './store'
import type {Row} from './observations'
const {observation:o,mark:m}=defineProps<Row&{active:boolean;currency:string}>()
const emit=defineEmits<{open:[id:string]}>()
</script>
<template>
   <div class="spread wrap movement" :key="o.id">
    <div><small>{{date(o.at,true)}}</small><b>{{o.kind}}</b> · 余额 {{money(o.balance,currency)}}</div>
    <span v-if="o.kind==='静默汇总'">
      自 {{date(o.from,true)}} · 远程消费 {{money(o.debit ?? o.net?.replace(/^-/,''),currency)}}
      <small v-if="o.debit==null">按扣除到账后的余额净减少推算</small>
      <small v-if="o.suspectedOtherDevice" class="warning">疑似其他设备消费</small>
    </span>
    <template v-if="['远程到账','历史净增加'].includes(o.kind)">
     <span>到账 {{money(o.net,currency)}} · {{m?.kind||'待核对'}}
        <small v-if="o.proof">{{o.proof}} {{o.verifiedAmount?' · 核实金额 '+money(o.verifiedAmount,currency):''}}</small>
        <small v-if="m?.paid!=null">{{o.paymentUnknown?'默认实付':'实付'}} {{money(m.paid,m.unit||currency)}}</small>
        <small v-else-if="o.paymentUnknown&&m&&['充值','混合'].includes(m.kind)">实付未知，暂未计入</small>
        <small v-if="o.original!=null">原到账 {{o.original}}</small>
        <small v-if="o.candidate!=null">余额变动 {{money(o.balanceDelta,currency)}} · {{o.debit!=null?'累计消费差额 '+money(o.debit,currency):o.localEstimate!=null?'同期本地估算 '+money(o.localEstimate,currency):'仅余额推算'}} · 核对前 {{money(o.candidate,currency)}}</small>
       </span>
     <button v-if="active" @click="emit('open',o.id)" >{{m?'更正与校准':'核对到账'}}</button>
    </template>
   </div>
</template>
