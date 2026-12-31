<script setup lang="ts">
import { ref, computed } from 'vue'
import { money, save, changing, type Wallet } from '../store'
import Sheet from '../Sheet.vue'
const props=defineProps<{ account: Wallet }>()
const unit=computed(()=>props.account.provider.currency)
const edit=ref<'history'|'credit'|'spend'>()
const values=ref({credit:'',spend:''})
const amount=ref(''), order=ref('')
const context=ref({provider:'',period:'',revision:0})
function open(mode:'history'|'credit'|'spend'){
  const a=props.account
  context.value={provider:a.provider.id,period:a.snapshot.periodId,revision:a.snapshot.revision}
  values.value={...a.history}
  amount.value=order.value=''
  edit.value=mode
}
async function submit(){
  const ok=edit.value==='history'
    ? await save('editLocalHistory',{...context.value,values:values.value},'已更新本机历史金额')
    : await save('addLocalEntry',{...context.value,axis:edit.value,amount:amount.value,orderNumber:order.value||null},'已登记')
  if(ok)edit.value=undefined
}
</script>
<template>
  <section class="stack">
    <div class="spread wrap">
      <h2>本机钱包</h2>
      <div class="row wrap" v-if="account.provider.state==='active' && account.snapshot.status!=='replica'">
        <button class="link" @click="open('history')">编辑历史金额</button>
        <button class="link" @click="open('spend')">补记消费</button>
        <button class="link" v-if="account.snapshot.mode==='remote'" @click="open('credit')">登记充值订单</button>
      </div>
    </div>
    <div class="metrics">
      <div>
        <small>本机消费</small>
        <b>{{ money(account.local.spend,unit) }}</b>
        <small class="pending-money">待处理 {{ money(account.pendingSpend,unit) }}</small>
        <small>历史消费　{{money(account.history.spend,unit)}}</small>
        <strong>总消费　{{money(account.localTotals.spend,unit)}}</strong>
      </div>
      <div>
        <small>本机充值</small>
        <b>{{ money(account.local.credit,unit) }}</b>
        <small class="pending-money">待核对 {{ money(account.pendingReceipt,unit) }}</small>
        <small>历史充值　{{money(account.history.credit,unit)}}</small>
        <strong>总充值　{{money(account.localTotals.credit,unit)}}</strong>
      </div>
    </div>
    <Sheet v-if="edit" :locked="changing" :title="edit==='history'?'编辑本机历史金额':edit==='credit'?'登记充值订单':'补记消费'" @close="edit=undefined">
      <form class="stack" @submit.prevent="submit">
        <template v-if="edit==='history'">
          <small>历史金额只参与本机总计。修改后余额、原有流水和已关联的云端期初保持不变。</small>
          <div class="fields">
            <label>历史充值 · {{unit}}<input v-model.trim="values.credit" required pattern="[0-9]+(\.[0-9]+)?" inputmode="decimal" /></label>
            <label>历史消费 · {{unit}}<input v-model.trim="values.spend" required pattern="[0-9]+(\.[0-9]+)?" inputmode="decimal" /></label>
          </div>
        </template>
        <template v-else>
          <small>记入当日总额，不修改站点余额。已有待核对事项请在对应记录上处理。</small>
          <label v-if="edit==='credit'">站点订单编号<input v-model.trim="order" required maxlength="128" /></label>
          <label>{{edit==='credit'?'充值本金':'消费金额'}} · {{unit}}<input v-model.trim="amount" required pattern="[0-9]+(\.[0-9]+)?" inputmode="decimal" /></label>
        </template>
        <div class="spread"><button type="button" @click="edit=undefined">取消</button><button class="primary" :disabled="changing">保存</button></div>
      </form>
    </Sheet>
  </section>
</template>
<style scoped>
.metrics{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));padding:0;border:0}
.metrics>div{border:1px solid var(--line);border-radius:12px;padding:14px;background:var(--bg);font-variant-numeric:tabular-nums;overflow-wrap:anywhere}
.metrics small,.metrics strong{display:block;margin-top:5px}
.metrics strong{border-top:1px solid var(--line);padding-top:9px;margin-top:10px}
</style>
