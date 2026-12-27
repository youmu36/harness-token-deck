<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { money } from '../store'
import Sheet from '../Sheet.vue'
import type { Status } from './cloud'
const props = defineProps<{ status: Status; busy: boolean }>()
const emit = defineEmits<{ close: []; resolve: [object] }>()
const current = computed(() => props.status.conflicts[0])
const link = computed(() => props.status.links.find(w => w.walletId === current.value?.walletId))
const target = ref('')
const names: Record<string, string> = {
  opening: '期初余额', pastCredit: '历史充值', pastSpent: '历史消费', adjustment: '余额调整', correction: '消费更正'
}
watch(current, () => { target.value = '' })
function resolve() {
  const { walletId, field, options } = current.value
  emit('resolve', { walletId, field, parents: options.map(o => o.id), target: target.value })
}
</script>
<template>
  <Sheet title="处理共享金额冲突" :locked="busy" @close="emit('close')">
    <form v-if="current && link" class="stack" @submit.prevent="resolve">
      <h2>{{ link.alias }} · {{ names[current.field] }} · {{ link.unit }}</h2>
      <p>两台设备离线时修改了同一个金额。当前沿用共同值 {{ money(current.common, link.unit, 8) }}。</p>
      <div class="row wrap">
        <button v-for="option in current.options" :key="option.id" type="button" @click="target = option.amount">{{ money(option.amount, link.unit, 8) }}</button>
      </div>
      <label>确认目标值<input v-model.trim="target" required inputmode="decimal" pattern="-?[0-9]*\.?[0-9]+" /></label>
      <small>确认会生成引用双方的共享版本，下次同步后其他设备可见。{{ link.mode === 'remote' ? '远程历史只能增加。' : '' }}</small>
      <div class="spread"><small>剩余 {{ status.conflicts.length }} 项</small><button class="primary" :disabled="busy || !target">确认合并</button></div>
    </form>
    <p v-else>所有冲突已处理，请同步新的共同值。</p>
  </Sheet>
</template>
