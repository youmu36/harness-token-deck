<script setup lang="ts">
import {defineAsyncComponent,ref,computed,watch} from 'vue'
import {selectedAccount,money,date,loginTarget} from './store'
import WalletSummary from './wallet/WalletSummary.vue'
import {label,type LocalEdit,type Movement} from './movements'
import StatementList from './StatementList.vue'
import StatementDate from './StatementDate.vue'
const BalanceChecks=defineAsyncComponent(()=>import('./wallet/BalanceChecks.vue'))
const WalletEdits=defineAsyncComponent(()=>import('./WalletEdits.vue'))
const Remote=defineAsyncComponent(()=>import('./Remote.vue'))
const WalletDiary=defineAsyncComponent(()=>import('./WalletDiary.vue'))
const ActualCharges=defineAsyncComponent(()=>import('./ActualCharges.vue'))
const SupplementList=defineAsyncComponent(()=>import('./wallet/SupplementList.vue'))
const account=computed(()=>selectedAccount.value&&'postedSpend' in selectedAccount.value?selectedAccount.value:undefined)
const provider=computed(()=>account.value!.provider)
const info=computed(()=>account.value!.snapshot)
const picked=ref(''),day=ref(''),section=ref('资金流水'),remoteId=ref('')
const selected=computed(()=>info.value.periods.find(p=>p.id===picked.value)??info.value.periods[0])
const remote=computed(()=>selected.value.mode==='remote')
const frozen=computed(()=>selected.value.end!=null)
const writable=computed(()=>!frozen.value&&provider.value.state==='active')
const pending=computed(()=>(account.value?.available.pending??0)+(account.value?.checks?.length??0))
const panes=computed(()=>['资金流水','日记账本',...(frozen.value||info.value.status==='replica'?[]:remote.value?['差额与实扣','补记记录']:['本地消费校准']),
  ...(writable.value&&pending.value?['待核对']:[])])
const edit=ref<LocalEdit>()
watch(()=>account.value?.snapshot.periodId,()=>{picked.value='';section.value='资金流水'})
watch(loginTarget,id=>{if(id&&id===account.value?.provider.id)picked.value=''})
watch([section,picked],()=>{day.value='';remoteId.value=''})
function closeRemote(){
  remoteId.value=''
  if(section.value==='待核对'&&!pending.value)section.value='资金流水'
}
</script>
<template>
<template v-if="account">
 <WalletSummary :account="account" :frozen="frozen" @current="picked='';section='资金流水'"
   @adjust="edit={kind:'adjust'}" @correct="edit={kind:'correct',field:$event}" @fund="edit={kind:'fund'}"/>
 <div v-if="account.available.smallCount&&writable&&!remote" class="spread wrap review">
  <span>旧版有 {{account.available.smallCount}} 笔低于 1.00 的远程充值，共 {{money(account.available.smallTotal,provider.currency)}}，请复核。</span>
  <button @click="edit={kind:'small'}">复核小额充值</button>
 </div>
 <div class="spread wrap">
  <div class="subnav">
    <button v-for="n in panes" :aria-pressed="section===n" @click="section=n">{{n}}{{n==='待核对'?' · '+pending:''}}</button>
  </div>
  <select v-if="info.periods.length>1" aria-label="账本期间" v-model="picked" @change="section='资金流水'">
    <option v-for="p in info.periods" :value="p.end==null?'':p.id">{{p.end==null?'当前':'截至 '+date(p.end,true)}} · {{p.mode==='local'?'本地':'远程'}}</option>
  </select>
 </div>
 <small v-if="frozen">封存期间 · 只读 · 期末余额 {{money(selected.closingBalance,provider.currency)}}，上方仍为当前钱包。</small>
 <section v-if="section==='资金流水'&&!remote" class="panel stack" :key="selected.id">
  <small>本地消费按分支结算。日记账本按每笔请求的发生日统计。</small>
  <StatementDate v-model="day" :provider="provider.id" :remote="false" :period-id="selected.id"/>
  <!-- @vue-generic {Movement} -->
  <StatementList :provider="provider.id" :period-id="selected.id" :day="day" :remote="false" :label="section" v-slot="{row:m}">
    <div class="spread wrap movement" :key="m.id">
     <div><small>{{m.at?date(m.at,true):m.day}}</small><b>{{label(m)}}</b> <small v-if="m.origin">{{m.origin}} · 在来源设备更正</small> {{m.note}}
       <small v-if="m.before!=null">{{money(m.before,provider.currency)}} → {{money(m.after,provider.currency)}}
       {{m.balanceDelta!==null?' · 本地余额变动 '+money(m.balanceDelta,provider.currency):''}}</small>
     </div>
     <div class="row wrap"><span>{{money(m.amount,provider.currency)}}
       <small v-if="m.unit">支付 {{money(m.paid??m.credit,m.unit)}} {{m.paid==null?'（默认）':''}}</small></span>
       <button v-if="writable&&!m.origin&&m.kind==='入账'" @click="edit={kind:'fund',movement:m}">更正与校准</button>
       <button v-else-if="writable&&m.id.startsWith('remote:')" @click="remoteId=m.id.slice(7)">更正与校准</button>
     </div>
    </div>
  </StatementList>
 </section>
 <WalletDiary v-if="section==='日记账本'" :key="selected.id" :provider="provider" :selected="selected"/>
 <div class="row" v-if="section==='本地消费校准'&&writable"><button @click="edit={kind:'receipts'}">调整充值与赠送</button></div>
 <BalanceChecks v-if="section==='待核对' && account.checks.length" :account="account" :key="selected.id"/>
 <Remote v-if="remoteId||(section==='待核对'&&account.available.pending)||section==='本地消费校准'||(section==='资金流水'&&remote)"
   :key="selected.id+section" :account="account" :period-id="selected.id" :frozen="frozen" :mode="section" :edit-id="remoteId" @close="closeRemote"/>
 <ActualCharges v-if="section==='差额与实扣'" :account="account"/>
 <SupplementList v-if="section==='补记记录'" :account="account"/>
 <WalletEdits v-if="edit&&writable&&!remote" :account="account" :request="edit" @close="edit=undefined"
   @reset="edit=undefined;section=panes[0]" @classify="edit=undefined;remoteId=$event.slice(7)"/>
</template>
</template>
