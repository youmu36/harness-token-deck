<script setup lang="ts">
import { reactive, ref } from 'vue'
import { changing, save, uid } from '../store'
import Sheet from '../Sheet.vue'

const emit = defineEmits<{ close: []; created: [id: string, connect: boolean] }>()
const id = uid()
const opening = reactive({ name: '', currency: 'USD', credit: '', spent: '', amount: '' })
const connect = ref(false)
async function create() {
  if (changing.value || !opening.name) return
  const { name, currency, credit, spent, amount } = opening
  if (await save('create', {
    provider: { id, name, currency }, opening: amount || null, credit: credit || '0', spent: spent || '0'
  }, '供应商与主钱包已开立')) emit('created', id, connect.value)
}
</script>
<template>
  <Sheet title="创建供应商" :locked="changing" @close="emit('close')">
    <form class="stack" @submit.prevent="create">
      <div class="fields">
        <label>供应商名称<input v-model.trim="opening.name" required maxlength="256" autofocus placeholder="例如 工作账户" /></label>
        <label>账户币种<select v-model="opening.currency">
          <option>USD</option><option>CNY</option>
        </select></label>
      </div>
      <details>
        <summary>已有余额和历史金额（选填）</summary>
        <div class="fields">
          <label>历史充值<input v-model.trim="opening.credit" inputmode="decimal" pattern="[0-9]*\.?[0-9]+" maxlength="36" placeholder="默认 0" /></label>
          <label>历史消费<input v-model.trim="opening.spent" inputmode="decimal" pattern="[0-9]*\.?[0-9]+" maxlength="36" placeholder="默认 0" /></label>
          <label>当前余额<input v-model.trim="opening.amount" inputmode="decimal" pattern="-?[0-9]*\.?[0-9]+" maxlength="36" placeholder="历史充值减历史消费" /></label>
        </div>
        <small>只影响本地期初。余额留空时按历史充值减历史消费计算，开账后仍可更正。</small>
      </details>
      <div class="review stack">
        <label class="check"><input type="checkbox" v-model="connect" />开账后继续绑定远程账户</label>
        <small v-if="connect">下一步核对站点余额和历史。取消绑定会保留本地钱包。</small>
        <small v-else>先用本地钱包记账，之后可在供应商或钱包详情绑定远程账户。</small>
      </div>
      <div class="spread">
        <button type="button" :disabled="changing" @click="emit('close')">取消</button>
        <button class="primary" :disabled="changing || !opening.name">{{ connect ? '开账并继续绑定' : '创建并开账' }}</button>
      </div>
    </form>
  </Sheet>
</template>
<style scoped>
details[open] .fields { margin: 14px 0 }
</style>
