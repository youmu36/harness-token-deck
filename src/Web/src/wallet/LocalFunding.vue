<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { ask } from '../confirm'
import { changing, money, save, uid, type Wallet } from '../store'
import { label, type Movement } from '../movements'

const props = defineProps<{ provider: Wallet['provider']; movement?: Movement }>()
const emit = defineEmits<{ saved: []; close: [] }>()
const original = props.movement
const clean = (value = '') => value.includes('.') ? value.replace(/0+$/, '').replace(/\.$/, '') : value
const currency = props.provider.currency
const mode = ref(original ? label(original) : '充值')
const item = reactive({
  id: original?.id ?? uid(),
  credit: clean(original?.credit), gift: clean(original?.gift),
  paid: original?.paid ?? '', unit: original?.unit ?? currency, note: original?.note ?? ''
})
watch(() => item.paid, value => { if (!value) item.unit = currency })
const paid = computed(() => mode.value !== '赠送')
const bonus = computed(() => mode.value !== '充值')
const valid = computed(() => (!paid.value || /[1-9]/.test(item.credit)) && (!bonus.value || /[1-9]/.test(item.gift)))
function pick(kind: string) {
  if (mode.value === kind) return
  mode.value = kind
  if (original && kind === '赠送') item.gift = original.amount
  if (original && kind === '充值') item.credit = original.amount
  if (original && kind === '充值与赠送') {
    item.credit = clean(original.credit)
    item.gift = clean(original.gift)
  }
}
async function record() {
  if (changing.value || !valid.value) return
  if (item.paid && !paid.value && !(await ask('改为赠送后将移除这笔实际支付，确认？'))) return
  const request = {
    ...item, provider: props.provider.id, expected: original?.revision ?? null,
    credit: paid.value ? item.credit : '0', gift: bonus.value ? item.gift : '0',
    paid: paid.value && item.paid ? item.paid : null
  }
  if (await save('fund', request, original ? '已更正到账' : '到账已登记')) emit('saved')
}
</script>
<template>
  <form class="stack receipt-form" @submit.prevent="record">
    <div class="spread wrap">
      <b>{{ provider.name }} · {{ currency }}</b>
      <span v-if="original">{{ original.day }} · 原到账 {{ money(original.amount, currency, 10) }}</span>
    </div>
    <div class="subnav" role="group" aria-label="到账类型">
      <button v-for="type in ['充值','赠送','充值与赠送']" :key="type" type="button"
        :aria-pressed="mode===type" @click="pick(type)">{{ type }}</button>
    </div>
    <div class="fields">
      <label v-if="paid">充值部分 · {{ currency }}
        <input aria-label="充值部分" v-model.trim="item.credit" inputmode="decimal" pattern="[0-9]*\.?[0-9]+" maxlength="36" autofocus required />
      </label>
      <label v-if="bonus">赠送部分 · {{ currency }}
        <input aria-label="赠送部分" v-model.trim="item.gift" inputmode="decimal" pattern="[0-9]*\.?[0-9]+" maxlength="36" required />
      </label>
      <template v-if="paid">
        <label>实际支付<input aria-label="实际支付" v-model.trim="item.paid" inputmode="decimal" pattern="[0-9]*\.?[0-9]+" maxlength="36" placeholder="默认等额同币种" /></label>
        <label>支付币种<select v-model="item.unit" :disabled="!item.paid" aria-label="支付币种">
          <option>USD</option><option>CNY</option>
        </select></label>
      </template>
      <label class="note">备注<input v-model.trim="item.note" maxlength="256" placeholder="选填" /></label>
    </div>
    <small>{{ paid ? '未填写实际支付时，按充值部分等额同币种记录。' : '赠送只增加余额，不计入充值和实际支付。' }}
      {{ original ? '更正差额将同步调整本地余额。' : '本次到账将计入今天的本地账目。' }}</small>
    <div class="spread"><button type="button" :disabled="changing" @click="emit('close')">取消</button>
      <button class="primary" :disabled="changing || !valid">保存到账</button></div>
  </form>
</template>
