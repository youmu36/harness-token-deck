<script setup lang="ts">
import {ref} from 'vue'
import {money,date,save,changing,type Wallet} from '../store'
import Sheet from '../Sheet.vue'
const props=defineProps<{account:Wallet}>()
type Check=Wallet['checks'][number]
const pick=ref<Check>()
const kind=ref('known'), amount=ref(''), owner=ref('')
function open(item:Check){
  pick.value=item
  amount.value=item.entry.gross
  kind.value='known'
  owner.value=''
}
async function confirm(item:Check){
  const post=kind.value==='local'||kind.value==='other'
  if(await save('decideCheck',{provider:props.account.provider.id,period:props.account.snapshot.periodId,
    axis:item.axis,id:item.entry.id,revision:item.entry.revision,expected:item.entry.gross,kind:kind.value,
    owner:kind.value==='other'?owner.value||null:null,amount:post?amount.value:'0'},'已处理核对事项'))pick.value=undefined
}
</script>
<template>
<section class="panel stack">
  <h2>余额变化待核对</h2>
  <small>以下差额尚未计入收支。请先等待本机日志补采和其他设备同步。已解释的部分会自动扣除。</small>
  <div class="spread wrap review" v-for="item in account.checks" :key="item.entry.id">
    <div>
      <b>{{item.entry.kind==='conflict'?'处理结果有分歧':item.axis==='credit'?'疑似充值、赠送或退款':'疑似消费或计价差异'}} · {{money(item.entry.gross,account.provider.currency)}}</b>
      <small v-if="item.entry.from">{{date(item.entry.from,true)}} 至 {{date(item.entry.at,true)}}</small>
      <small v-if="item.entry.reference">{{item.entry.reference}}</small>
    </div>
    <button @click="open(item)">核对差额</button>
  </div>
  <Sheet v-if="pick" title="核对余额变化" :locked="changing" @close="pick=undefined">
    <form class="stack" @submit.prevent="confirm(pick)">
      <strong>未解释金额　{{money(pick.entry.gross,account.provider.currency)}}</strong>
      <label>处理方式<select v-model="kind">
        <option value="known">已在本机或其他设备统计，不再入账</option>
        <option value="local">本机未统计，补记{{pick.axis==='credit'?'充值':'消费'}}</option>
        <option v-if="account.split" value="other">其他设备未统计，补记到共享钱包</option>
        <option v-if="pick.axis==='credit'" value="gift">赠送额度</option>
        <option v-if="pick.axis==='credit'" value="refund">退款</option>
        <option value="adjust">计价差异或余额调整</option>
      </select></label>
      <label v-if="kind==='other'">来源设备（可选）<input v-model.trim="owner" maxlength="48"/></label>
      <template v-if="kind==='local'||kind==='other'">
        <label>补记金额 · {{account.provider.currency}}<input required v-model.trim="amount" inputmode="decimal" pattern="[0-9]+(\.[0-9]+)?"/></label>
        <small>仅补记填写的金额，其余按已解释差额处理。后续同期订单或用量会抵扣补记。</small>
      </template>
      <small v-else>只保存核对结果，不会增加充值或消费。</small>
      <div class="spread"><button type="button" @click="pick=undefined">暂不处理</button><button class="primary" :disabled="changing">确认处理</button></div>
    </form>
  </Sheet>
</section>
</template>
<style scoped>small{display:block;margin-top:5px}.review{overflow-wrap:anywhere}</style>
