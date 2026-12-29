<script setup lang="ts">
import {computed,ref,defineAsyncComponent} from 'vue'
import {money,amounts,date,save,type Wallet} from '../store'
import WalletActions from './WalletActions.vue'
import Icon from '../Icon.vue'
const ReceiptImport=defineAsyncComponent(()=>import('./ReceiptImport.vue'))
const SharedBalance=defineAsyncComponent(()=>import('../sync/SharedBalance.vue'))
const PaymentRate=defineAsyncComponent(()=>import('./PaymentRate.vue'))
const reading=ref(false),adjusting=ref(false),settingRate=ref(false)
const props=defineProps<{account:Wallet;frozen:boolean}>()
const emit=defineEmits<{current:[];adjust:[];correct:[field?:string];fund:[]}>()
const info=computed(()=>props.account.snapshot)
const local=computed(()=>info.value.mode==='local')
const editable=computed(()=>props.account.provider.state==='active'&&local.value&&!props.frozen)
const currency=props.account.provider.currency
const rows=computed(()=>{
  const a=props.account,w=a.wallet
  return [
    ['累计充值',a.credit],['历史充值',w.pastCredit],['充值总额',a.totalCredit],
    ['累计消费',a.postedSpend],['历史消费',w.pastSpent],['消费总额',a.postedTotal]
  ]
})
</script>
<template>
<section class="panel stack wallet-summary">
 <header>
  <div>
   <small>{{account.available.source}} · {{currency}} <template v-if="account.wallet.missing"> · {{account.wallet.missing}} 笔未定价</template></small>
   <h1>{{money(account.available.amount,currency)}}</h1>
   <small v-if="info.observedAt" :class="{warning:info.status!=='connected'}">
    {{info.linked?'余额观测于':account.available.remote?.state||'未授权，保留上次读数'}} · {{date(info.observedAt,true)}}
   </small>
  </div>
  <div class="row wrap">
   <button v-if="frozen" @click="emit('current')">返回当前期间</button>
   <WalletActions v-else :account="account"/>
   <template v-if="editable">
    <button v-if="info.linked" @click="adjusting=true">校准共同余额</button>
    <button v-else @click="emit('adjust')">校准余额</button>
    <button @click="emit('correct')">更正账目</button>
    <button class="primary" @click="emit('fund')"><Icon name="plus"/>登记到账</button>
   </template>
   <small v-if="account.provider.state!=='active'">历史账目 · 只读</small>
  </div>
 </header>
 <template v-if="info.linked&&!frozen">
  <small v-if="info.syncPending">本机更改待同步，当前包含最近一次完整接收的账目。</small>
  <small v-if="info.conflicts" class="warning">有 {{info.conflicts}} 处金额或读数冲突，请在云同步或来源设备复核。争议日不计入相应小计。</small>
  <small v-if="info.calibrationDay">上次校准截至 {{info.calibrationDay}}
    <span v-if="Number(info.recalculated)" class="warning"> · 迟到收支使校准差额变化 {{money(info.recalculated,currency)}}，请复核。</span>
  </small>
  <SharedBalance v-if="adjusting&&editable" :link="{provider:account.provider.id,alias:account.provider.name,unit:currency}"
    :minimum="info.calibrationDay??undefined" @close="adjusting=false"/>
 </template>
 <div class="metrics">
  <div v-for="[k,v] in rows" :key="k">
   <button class="link history-edit" v-if="editable&&k.startsWith('历史')" @click="emit('correct',k)" :aria-label="'调整'+k">调整</button>
   <small>{{k}}</small><b>{{!k.startsWith('历史')&&(k.includes('充值')?info.creditConflict:info.spendConflict)?'待复核':money(v,currency)}}</b>
   <small class="warning" v-if="(k==='历史充值'&&info.creditPending)||(k==='历史消费'&&info.spendPending)">自开账日起统计，历史待补</small>
   <small v-if="k==='历史充值'">累计赠送　{{money(account.wallet.gift,currency)}}</small>
   <small class="pending-money" v-if="k==='累计消费'&&local">待处理 {{money(account.pendingSpend,currency)}}</small>
   <small class="pending-money" v-if="k==='累计充值'&&(local||account.available.pending)">待核对 {{money(account.pendingReceipt,currency)}}</small>
  </div>
 </div>
 <small v-if="local&&Object.keys(info.paidByUnit).length">当前期间跨设备实付　{{amounts(info.paidByUnit)}}</small>
 <small v-if="local&&Number(account.pendingSpend)">待处理消费已扣款，分支结算后计入累计消费。</small>
 <div v-if="!local" class="row wrap evidence">
  <span>{{info.linked?'全设备估算':'本机估算'}} <b>{{money(info.estimate,currency)}}</b></span>
  <span>{{info.basis==='仅余额'?'仅余额 · 实扣':info.basis}} <b>{{money(info.actual,currency)}}</b></span>
  <span>同范围差额 <b>{{money(info.difference,currency)}}</b></span>
  <span>实付 <b>{{amounts(info.paidByUnit)}}</b></span>
  <template v-if="!frozen&&info.status!=='replica'&&account.provider.state==='active'">
    <button class="link" @click="settingRate=true">设置充值比例</button>
    <PaymentRate v-if="settingRate" :account="account" @close="settingRate=false"/>
    <small>新到账先记充值。缺少付款凭据时，每 1 {{currency}} 本金按 {{money(info.paymentRate,info.paymentCurrency)}} 实付计入，可在资金流水更正。</small>
  </template>
  <small>站点余额独立更新，估算不扣款。<template v-if="info.partialDays">{{info.partialDays}} 天证据不完整。</template><template v-if="info.difference==null">缺少同范围证据，暂不计算差额。</template></small>
  <div class="row wrap" v-if="!frozen&&account.available.remote&&!account.available.remote.needsLogin&&['New API','sub2api 账户'].includes(account.available.remote.kind)">
    <button class="link" :disabled="info.receipts?.state==='running'" @click="save('reviewRecent',{provider:account.provider.id},'已提交到账核对')">核对近期到账</button>
    <button class="link" @click="reading=true">从网页收集</button>
    <ReceiptImport v-if="reading" :kind="account.available.remote.kind" :provider="account.provider.id" :site="account.available.remote.address" :unit="currency"
      :last-unit="info.paidUnit" @close="reading=false"/>
    <small v-if="info.receipts">{{info.receipts.issue||(info.receipts.state==='applied'?'近期到账已处理':info.receipts.state==='running'?'正在核对订单':'正在等待核对')}}</small>
  </div>
 </div>
</section>
</template>
<style scoped>
.wallet-summary .metrics{display:grid;grid-template-columns:repeat(3,minmax(0,1fr));padding:0;border:0}
.wallet-summary .metrics>div{border:1px solid var(--line);border-radius:12px;padding:14px;background:var(--bg);font-variant-numeric:tabular-nums}
.wallet-summary .metrics b{font-size:clamp(16px,1.55vw,21px);margin:6px 0}
.history-edit{float:right;font-size:12px;padding:0}
.evidence{gap:12px 24px;font-size:13px}.evidence small{flex-basis:100%}
</style>
