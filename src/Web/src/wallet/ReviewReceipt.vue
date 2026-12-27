<script setup lang="ts">
import { ref } from 'vue'
import { date, money } from '../store'
import Sheet from '../Sheet.vue'
import type { ReviewItem, ReceiptDecision } from './receipts'

const props = defineProps<{ item: ReviewItem; unit: string; defaultUnit: string; pending: boolean }>()
const emit = defineEmits<{ close: []; decide: [row: ReceiptDecision] }>()
const item = props.item
const kind = ref(item.blocked ? 'excluded' : ['gift','mixed'].includes(item.kind) ? item.kind : 'credit')
const gift = ref(item.gift)
const currency = ref(item.unit || props.defaultUnit)
function submit() {
  if (props.pending) return
  emit('decide', { index: item.index, kind: kind.value, gift: kind.value === 'mixed' ? gift.value : '0',
    unit: currency.value || null })
}
</script>
<template>
  <Sheet title="核对到账性质" :locked="pending" @close="emit('close')">
    <form class="stack" @submit.stop.prevent="submit">
      <p>{{ date(item.at,true) }} · 额度 {{ money(item.amount,unit,10) }}，实付 {{ money(item.paid,item.unit||'',10) }}</p>
      <small v-if="item.issue" class="warning">{{ item.issue }}</small>
      <label>分类<select v-model="kind">
        <template v-if="item.amount && !item.blocked">
          <option value="credit">充值</option><option value="gift">赠送</option><option value="mixed">充值含赠送</option>
        </template>
        <option value="excluded">排除此项</option>
      </select></label>
      <label v-if="kind==='mixed'">赠送部分<input v-model.trim="gift" inputmode="decimal" required /></label>
      <label v-if="item.paid!=null && (kind==='credit'||kind==='mixed')">本笔实付币种
        <select v-model="currency" required aria-label="本笔实付币种">
          <option disabled value="">请选择</option><option>CNY</option><option>USD</option>
        </select>
        <small>仅影响本笔实付的币种，不换算金额。</small>
      </label>
      <div class="spread">
        <button type="button" :disabled="pending" @click="emit('close')">取消</button>
        <button class="primary" :disabled="pending">更新预览</button>
      </div>
    </form>
  </Sheet>
</template>
