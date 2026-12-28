<script setup lang="ts">
import {ref,computed,defineAsyncComponent} from 'vue'
import {money,date,type Wallet} from '../store'
import {useConfirmation} from './commands'
import Sheet from '../Sheet.vue'
const ReceiptImport=defineAsyncComponent(()=>import('./ReceiptImport.vue'))
const reading=ref(false)
const props=defineProps<{account:Wallet;action:'credit'|'spend'|'downgrade'}>()
const emit=defineEmits<{close:[]}>()
const {preview,saving,review,commit,back}=useConfirmation(()=>emit('close'))
const down=props.action==='downgrade'
const label=down?'切回本地钱包':props.action==='credit'?'补记历史充值':'补记历史消费'
const {id:providerId,currency}=props.account.provider
const snapshot=computed(()=>props.account.snapshot)
const target=ref(down?props.account.available.amount:''),past=ref(true)
const through=computed(()=>past.value?snapshot.value.cutoff:props.account.available.remote?.last?.at??snapshot.value.observedAt)
function next(){
  const {revision:expectedRevision,periodId}=snapshot.value
  if(down)return review('previewDowngrade',{providerId,expectedRevision,opening:target.value||null})
  return review('previewSupplement',{providerId,periodId,expectedRevision,axis:props.action,
    coveredThrough:through.value,targetTotal:target.value})
}
</script>
<template>
<Sheet :title="label" :locked="saving" @close="emit('close')">
 <form class="stack" v-if="!preview" @submit.prevent="next">
   <p v-if="down">远程期间将封存为只读，并移除本机余额授权。新请求将按本地报价扣款，可修改新钱包的期初余额。</p>
   <template v-else>
    <label>核对范围<select v-model="past" @change="target=''">
     <option :value="true">仅开账前的历史</option><option :value="false">截至最新余额观测的总额</option>
    </select></label>
    <small>截至 {{date(through!,true)}}，请填写核对到的{{action==='credit'?'充值本金':'消费'}}总额。系统会扣除已记金额，余额和当日收支保持不变。</small>
   </template>
   <button v-if="action==='credit'&&account.available.remote&&!account.available.remote.needsLogin&&['New API','sub2api 账户'].includes(account.available.remote.kind)"
     class="link" type="button" @click="reading=true">从网页收集历史充值</button>
   <ReceiptImport v-if="reading&&account.available.remote" :kind="account.available.remote.kind" :provider="providerId" :site="account.available.remote.address" :unit="currency"
      :last-unit="snapshot.paidUnit" history-only @committed="emit('close')" @close="reading=false"/>
   <label>{{down?'本地期初余额':'核对总额'}} · {{currency}}
    <input autofocus v-model.trim="target" inputmode="decimal" :required="!down" maxlength="36" :pattern="down?'-?[0-9]*\\.?[0-9]+':'[0-9]*\\.?[0-9]+'"/>
   </label>
   <div class="spread"><button type="button" @click="emit('close')">取消</button><button class="primary" :disabled="saving">{{down?'预览切换':'预览补记'}}</button></div>
 </form>
 <div class="stack" v-else>
  <div class="spread"><span>{{down?'远程余额':'已记金额'}}</span><b>{{money(preview.before,currency)}}</b></div>
  <div class="spread"><span>{{down?'新期初余额':'核对总额'}}</span><b>{{money(preview.after,currency)}}</b></div>
  <template v-if="!down">
   <div class="spread"><span>差额</span><strong>{{money(preview.delta,currency)}}</strong></div>
   <p class="warning" v-if="preview.outcome==='rejected'">低于已记金额，请复核范围。历史只能补增，原值保留。</p>
   <p v-else-if="preview.outcome==='aligned'">金额已对齐。确认后标记此项已核对，不会生成补记金额。</p>
   <p v-else>确认后不可调低。站点余额仍为 {{money(account.available.amount,currency)}}。</p>
  </template>
  <div class="spread"><button @click="back" :disabled="saving">返回修改</button>
    <button v-if="preview.outcome!=='rejected'" class="primary" :disabled="saving" @click="commit(down?'已切回本地记账':'历史已核对')">
      {{down?'确认切回本地':preview.outcome==='aligned'?'确认已核对':'确认补记'}}
    </button>
  </div>
 </div>
</Sheet>
</template>
