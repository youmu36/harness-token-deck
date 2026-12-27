<script setup lang="ts">
import { ask } from './confirm'
import { reactive, ref, watch, nextTick } from 'vue'
import { type Wallet, call, save, money, date, error } from './store'
import Sheet from './Sheet.vue'
type Movement = { id: string; amount: string; kind: string; day: string; note: string | null }
import type { Mark, Row } from './observations'
const props = defineProps<{ account: Wallet; editId: string }>()
const moves = ref<Movement[]>([]),
  selected = ref<Row>(),
  gift = ref('')
const emit = defineEmits<{ close: [] }>()
const currency = props.account.provider.currency
const blank = (): Mark => ({ kind: '充值', credit: '0', paid: null, unit: props.account.snapshot.paidUnit||currency, link: null, note: null })
const mark = reactive(blank()),
  amount = ref('')
watch(
  () => props.editId,
  (id) => {
    if (id) void open(id)
  },
  { immediate: true }
)
async function open(id: string) {
  const data = await call<Row & { candidates: Movement[] }>('markDetail', { id })
  moves.value = data.candidates
  edit(data)
}
function close() {
  selected.value = undefined
  emit('close')
}
let splitId = 0
async function split(editGift: boolean) {
  await nextTick()
  const seq = ++splitId
  const part = editGift ? gift.value : mark.credit
  if (!part || !selected.value || !amount.value || mark.kind !== '混合' || +part > +amount.value) return
  const rest = await call<string>('split', { total: amount.value, part })
  if (seq === splitId) {
    if (editGift) mark.credit = rest
    else gift.value = rest
  }
}
function edit(row: Row) {
  selected.value = row
  amount.value = row.observation.net ?? ''
  Object.assign(mark, blank(), row.mark || {})
  mark.unit ||= props.account.snapshot.paidUnit||currency
  gift.value = ''
  void split(false)
}
async function annotate() {
  if (!selected.value) return
  if (
    selected.value.mark?.paid &&
    !['充值', '混合'].includes(mark.kind) &&
    !(await ask('更改类型后，此笔远程到账的实际支付将不再计入实付。确认？'))
  )
    return
  if (mark.kind === '混合') {
    const rest = await call<string>('split', { total: amount.value, part: mark.credit })
    const normalized = (v: string) =>
      v
        .replace(/^0+(?=\d)/, '')
        .replace(/(\.\d*?)0+$/, '$1')
        .replace(/\.$/, '')
    if (!gift.value || !/^\d+(\.\d+)?$/.test(gift.value) || normalized(rest) !== normalized(gift.value)) {
      error.value = '请核对赠送金额'
      return
    }
  }
  const o = selected.value.observation
  if (
    amount.value !== o.net &&
    !(await ask(
      '到账金额 ' +
        money(o.net,currency) +
        ' → ' +
        money(amount.value,currency) +
        ' ' +
        currency +
        '。将更新到账分类，保留原观测。确认更正？'
    ))
  )
    return
  if (
    await save('annotate', {
      id: o.id,
      expected: o.revision,
      amount: amount.value,
      mark: { ...mark, paid: mark.paid || null }
    })
  )
    close()
}
</script>
<template>
  <Sheet v-if="selected" title="更正与校准" @close="close">
    <form class="stack receipt-form" @submit.prevent="annotate">
      <div class="spread wrap">
        <b>{{ account.provider.name }} · {{ date(selected.observation.at, true) }}</b
        ><span>原到账 {{ money(selected.observation.original ?? selected.observation.net,currency) }} {{ currency }}</span>
      </div>
      <small v-if="selected.observation.proof"
        >{{ selected.observation.proof }} {{ selected.observation.verifiedAmount==null?'':money(selected.observation.verifiedAmount,currency) }}</small
      >
      <div class="fields">
        <label
          >资金类型<select v-model="mark.kind" aria-label="资金类型" @change="split(false)">
            <option v-for="k in ['充值', '赠送', '混合', '退款', '其他', ...(account.snapshot.mode==='local'?['关联']:[])]">{{ k }}</option>
          </select></label
        >
        <label
          >到账金额 · {{ currency
          }}<input
            v-model="amount"
            aria-label="到账金额"
            required
            pattern="[0-9]*\.?[0-9]+"
            inputmode="decimal"
            :readonly="selected.mark?.kind === '关联'"
            @input="split(false)"
        /></label>
        <template v-if="mark.kind === '混合'"
          ><label>充值部分<input v-model="mark.credit" inputmode="decimal" @input="split(false)" required /></label
          ><label>赠送部分<input v-model="gift" inputmode="decimal" @input="split(true)" required /></label
        ></template>
        <label v-if="mark.kind === '关联'" class="note"
          >关联手工到账<select v-model="mark.link" required aria-label="关联手工到账">
            <option :value="null">选择同期手工到账</option>
            <option v-for="m in moves" :value="m.id">
              {{ m.day }} · {{ money(m.amount, currency) }} · {{ m.note }}
            </option>
          </select></label
        >
        <template v-if="['充值', '混合'].includes(mark.kind)"
          ><label
            >实际支付<input
              v-model="mark.paid"
              inputmode="decimal"
              :placeholder="account.snapshot.mode==='remote'||selected.observation.paymentUnknown ? '留空不计入实付' : '默认等额同币种'" /></label
          ><label
            >支付币种<select aria-label="支付币种" v-model="mark.unit">
              <option>USD</option>
              <option>CNY</option>
            </select></label
          ></template
        >
        <label class="note">备注<input v-model="mark.note" maxlength="256" placeholder="可填写核对依据" /></label>
      </div>
      <small>{{
        selected.mark?.kind === '关联'
          ? '已关联手工到账，金额锁定。'
          : account.snapshot.mode==='remote'?'按核对结果更新分类和实付，保留站点余额和原始观测。':'充值和赠送按差额更新本地余额，保留原始远程余额与消费。'
      }}</small>
      <div class="row">
        <button class="primary">保存更正</button><button type="button" @click="close">取消</button>
      </div>
    </form>
  </Sheet>
</template>
