<script setup lang="ts">
import {defineAsyncComponent,ref} from 'vue'
import type {Candidate,HistoryChoice} from './commands'
import {call,money} from '../store'
defineProps<{candidate:Candidate;label:string;axis:'credit'|'spend'}>()
const ReceiptImport=defineAsyncComponent(()=>import('./ReceiptImport.vue'))
const reading=ref(false)
const input=defineModel<HistoryChoice>({required:true})
function adopt(id:string,amount:string){
 if(input.value.evidenceSetId)void call('receiptDiscard',{id:input.value.evidenceSetId})
 input.value={choice:'auto',value:input.value.value,collected:amount,evidenceSetId:id}
 reading.value=false
}
</script>
<template>
  <div class="history">
    <label>{{label}} · {{candidate.unit}}
      <select :aria-label="label" v-model="input.choice">
        <option value="skip">从现在开始统计</option>
        <option value="manual">手动填写</option>
        <option v-if="axis==='spend'&&candidate.kind==='New API'&&candidate.used!=null" value="counter">采用站点累计 · 需核对全期</option>
        <option v-else value="auto" :disabled="!input.evidenceSetId">{{input.evidenceSetId?'网页核对 · '+money(input.collected,candidate.unit):'暂无全期证据'}}</option>
      </select>
    </label>
    <label v-if="input.choice==='manual'">截至观测时的金额
      <input v-model.trim="input.value" inputmode="decimal" required maxlength="36" pattern="[0-9]*\.?[0-9]+" placeholder="例如 120.00"/>
    </label>
    <small v-else>{{axis==='credit'?'不把赠送或退款计入充值。':'余额无法直接推算历史消费。'}}</small>
  </div>
  <button v-if="axis==='credit'&&['New API','sub2api 账户'].includes(candidate.kind)" class="link" type="button" @click="reading=true">从网页收集历史充值</button>
  <small v-if="axis==='spend'&&candidate.used!=null">观测时站点累计扣费 {{money(candidate.used,candidate.unit)}} {{candidate.unit}}，若发生过清零或计量变化，请手动填写或跳过。</small>
  <label v-if="input.choice==='counter'" class="check"><input type="checkbox" required/>已核对站点累计覆盖开账前全部消费，币种和口径一致</label>
  <ReceiptImport v-if="reading" :kind="candidate.kind" :provider="candidate.providerId" :candidate-id="candidate.candidateId" :site="candidate.site"
    :unit="candidate.unit" @close="reading=false" @adopt="adopt"/>
</template>
<style scoped>.history{display:grid;grid-template-columns:1fr 1fr;gap:16px;align-items:end}.history small{padding:10px 0}.history select{max-width:none}</style>
