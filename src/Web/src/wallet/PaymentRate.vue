<script setup lang="ts">
import {ref} from 'vue'
import {save,type Wallet} from '../store'
import Sheet from '../Sheet.vue'
const props=defineProps<{account:Wallet}>()
const emit=defineEmits<{close:[]}>()
const {provider,snapshot}=props.account
const rate=ref(snapshot.paymentRate),currency=ref(snapshot.paymentCurrency),busy=ref(false)
async function submit(){
 if(busy.value)return
 busy.value=true
 try{
  if(await save('paymentRate',{provider:provider.id,period:snapshot.periodId,revision:snapshot.revision,
     rate:rate.value,currency:currency.value},'已保存充值比例'))emit('close')
 }finally{busy.value=false}
}
</script>
<template>
 <Sheet title="设置充值比例" :locked="busy" @close="emit('close')">
  <form class="stack" @submit.prevent="submit">
   <p>{{provider.name}} · 只用于本机当前钱包期间的新到账。已有流水保持原值，订单明确的实付金额和人工更正优先。</p>
   <div class="row wrap">
    <label>每充值 1 {{provider.currency}} 本金，实付
     <input v-model.trim="rate" aria-label="每单位实付" inputmode="decimal" maxlength="36" pattern="[0-9]*\.?[0-9]+" required/>
    </label>
    <label>实付币种<select v-model="currency" aria-label="实付币种"><option>USD</option><option>CNY</option></select></label>
   </div>
   <small>例如到账 10 {{provider.currency}}，实际支付 68 元，填写 6.8 并选择 CNY。赠送部分不计实付。</small>
   <div class="spread"><button type="button" :disabled="busy" @click="rate='1';currency=provider.currency">恢复等额同币种</button>
    <button class="primary" :disabled="busy">保存比例</button></div>
  </form>
 </Sheet>
</template>
