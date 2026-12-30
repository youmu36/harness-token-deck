<script setup lang="ts">
import {ref,computed} from 'vue'
import {money,type Wallet} from '../store'
import {useConfirmation} from './commands'
import Sheet from '../Sheet.vue'
const props=defineProps<{account:Wallet}>()
const emit=defineEmits<{close:[]}>()
const {preview,saving,review,commit,back}=useConfirmation(()=>emit('close'))
const down=true,label='切回本地钱包'
const {id:providerId,currency}=props.account.provider
const snapshot=computed(()=>props.account.snapshot)
const target=ref(props.account.available.amount)
function next(){
  return review('previewDowngrade',{providerId,expectedRevision:snapshot.value.revision,opening:target.value||null})
}
</script>
<template>
<Sheet :title="label" :locked="saving" @close="emit('close')">
 <form class="stack" v-if="!preview" @submit.prevent="next">
   <p v-if="down">远程期间将封存为只读，并移除本机余额授权。新请求将按本地报价扣款，可修改新钱包的期初余额。</p>
   <label>{{down?'本地期初余额':'核对总额'}} · {{currency}}
    <input autofocus v-model.trim="target" inputmode="decimal" :required="!down" maxlength="36" :pattern="down?'-?[0-9]*\\.?[0-9]+':'[0-9]*\\.?[0-9]+'"/>
   </label>
   <div class="spread"><button type="button" @click="emit('close')">取消</button><button class="primary" :disabled="saving">预览切换</button></div>
 </form>
 <div class="stack" v-else>
  <div class="spread"><span>{{down?'远程余额':'已记金额'}}</span><b>{{money(preview.before,currency)}}</b></div>
  <div class="spread"><span>{{down?'新期初余额':'核对总额'}}</span><b>{{money(preview.after,currency)}}</b></div>
  <div class="spread"><button @click="back" :disabled="saving">返回修改</button>
    <button v-if="preview.outcome!=='rejected'" class="primary" :disabled="saving" @click="commit('已切回本地记账')">
      确认切回本地
    </button>
  </div>
 </div>
</Sheet>
</template>
