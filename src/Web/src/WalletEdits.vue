<script setup lang="ts">
import {ref,reactive,computed} from 'vue'
import {uid,walletId,call,save,date,money,type Wallet} from './store'
import {label,type Movement} from './movements'
import {ask} from './confirm'
import Sheet from './Sheet.vue'
const props=defineProps<{account:Wallet;section:string}>()
const emit=defineEmits<{reset:[];classify:[id:string]}>()
const provider=computed(()=>props.account.provider),w=computed(()=>props.account.wallet)
const action=ref('')
const fields = computed<Record<string, string>>(() => ({
  累计消费: w.value.netSpent,
  历史消费: w.value.pastSpent,
  消费总额: w.value.totalSpent,
  历史充值: w.value.pastCredit
}))
const correction = reactive({ field: '消费总额', target: '', linked: true, note: '' })
const receipts = ref<Movement[]>([]),
  receiptPage = ref(0)
async function chooseReceipt(p = 0) {
  const provider = walletId.value
  const data = await call<Movement[]>('receipts', { provider, page: p })
  if (provider !== walletId.value || props.section !== '本地消费校准') return
  receipts.value = data
  receiptPage.value = p
  action.value = '调整充值与赠送'
}
function editReceipt(m: Movement) {
  action.value = ''
  if (m.kind === '入账') modify(m)
  else emit('classify',m.id)
}
const target=ref('')
function fresh() {
  return {
    id: uid() as string,
    expected: null as number | null,
    credit: '0',
    gift: '0',
    paid: '',
    unit: provider.value.currency,
    note: ''
  }
}
const fund = ref<ReturnType<typeof fresh>>(),
  original = ref('')
async function localType(kind: string) {
  if (!fund.value || !original.value) return
  if (kind === '赠送') {
    fund.value.credit = '0'
    fund.value.gift = original.value
  }
  if (kind === '充值') {
    fund.value.credit = original.value
    fund.value.gift = '0'
  }
}
function modify(m?: Movement) {
  original.value = m?.amount || ''
  fund.value = m
    ? {
        id: m.id,
        expected: m.revision,
        credit: m.credit,
        gift: m.gift,
        paid: m.paid ?? '',
        unit: m.unit || provider.value.currency,
        note: m.note || ''
      }
    : fresh()
  action.value = m ? '更正与校准' : '登记到账'
}
async function record() {
  const f = fund.value!
  if (f.paid && +f.credit === 0 && !(await ask('改为赠送后将移除这笔实际支付，确认？'))) return
  if (await save('fund', { ...f, provider: walletId.value, paid: f.paid === '' ? null : f.paid })) {
    action.value = ''
    emit('reset')
  }
}
function correct(field = '消费总额') {
  Object.assign(correction, {
    field,
    target: field.startsWith('历史') ? fields.value[field] : '',
    linked: !field.startsWith('历史'),
    note: ''
  })
  action.value = '更正账目'
}
async function correctAmount() {
  const provider = walletId.value
  const data = {
    provider,
    ...correction,
    expected: fields.value[correction.field],
    expectedBalance: w.value.balance
  }
  const preview = await call<Movement>('correction', { ...data, confirm: false })
  if (
    provider !== walletId.value ||
    !(await ask(
      data.field +
        ' ' +
        preview.before +
        ' → ' +
        preview.after +
        '，本地余额变动 ' +
        preview.balanceDelta +
        '。保留原用量和每日消费，确认更正？'
    ))
  )
    return
  if (await save('correction', { ...data, confirm: true })) {
    action.value = ''
    emit('reset')
  }
}
async function adjust() {
  if (target.value === '') return
  const providerId = walletId.value
  const { expected, balance, delta } = await call<{ expected: string; balance: string; delta: string }>(
    'adjustment',
    { expected: w.value.balance, balance: target.value }
  )
  if (providerId === walletId.value && (await ask(`本地余额 ${expected} → ${balance}，调整 ${delta}，确认？`)))
    if (await save('adjust', { provider: providerId, expected, balance })) {
      target.value = ''
      action.value = ''
    }
}
const small = ref<Movement[]>([]),
  chosen = ref<string[]>([])
async function reviewSmall() {
  const provider = walletId.value
  const rows = await call<Movement[]>('smallReceipts', { provider })
  if (provider !== walletId.value) return
  small.value = rows
  chosen.value = []
  action.value = '复核旧版小额充值'
}
async function dismissSmall() {
  if (
    !chosen.value.length ||
    !(await ask('将选中的 ' + chosen.value.length + ' 笔删除，并从累计充值和默认实付中剔除？余额保持不变。'))
  )
    return
  if (await save('dismissSmall', { provider: walletId.value, ids: chosen.value }, '已排除所选记录')) {
    action.value = ''
  }
}
function openAdjustment() {
  target.value=''
  action.value='余额校准'
}
defineExpose({openAdjustment,modify,correct,reviewSmall,chooseReceipt})
</script>
<template>
    <Sheet
      v-if="action"
      :title="action === '更正账目' && correction.field.startsWith('历史') ? '调整' + correction.field : action"
      @close="action = ''"
    >
      <template v-if="action === '调整充值与赠送'">
        <div class="ledger-scroll">
          <div v-if="!receipts.length" class="empty">暂无到账记录</div>
          <div v-for="m in receipts" :key="m.id" class="movement spread">
            <div>
              <small>{{ m.day }} · {{ label(m) }}　{{ m.note }}</small
              >充值 {{ money(m.credit, provider.currency) }}　赠送 {{ money(m.gift, provider.currency) }}
            </div>
            <button @click="editReceipt(m)">调整</button>
          </div>
        </div>
        <div v-if="receiptPage || receipts.length === 25" class="row">
          <button :disabled="!receiptPage" @click="chooseReceipt(receiptPage - 1)">上一页</button
          ><button :disabled="receipts.length < 25" @click="chooseReceipt(receiptPage + 1)">下一页</button>
        </div>
      </template>
      <form v-else-if="action === '余额校准'" class="stack" @submit.prevent="adjust">
        <label
          >本地余额 · {{ provider.currency
          }}<input v-model="target" inputmode="decimal" placeholder="目标余额" required /></label
        ><button class="primary">校准本地余额</button>
      </form>
      <form v-else-if="action === '更正账目'" class="stack" @submit.prevent="correctAmount">
        <small v-if="Number(account.pendingSpend)"
          >更正按含待处理消费的金额计算，当前待处理
          {{ money(account.pendingSpend, provider.currency, 10) }}。</small
        >
        <div class="fields">
          <label
            >更正项目<select v-model="correction.field" @change="correction.target = ''">
              <option v-for="(_, k) in fields">{{ k }}</option>
            </select></label
          >
          <label
            >目标金额 · {{ provider.currency
            }}<input
              inputmode="decimal"
              v-model="correction.target"
              :placeholder="'当前 ' + money(fields[correction.field], provider.currency)"
              required
          /></label>
        </div>
        <label class="check"><input type="checkbox" v-model="correction.linked" />同步调整本地余额</label>
        <label>备注<input v-model="correction.note" maxlength="256" /></label>
        <small
          >更正总额时先调整累计消费，低于历史消费的部分同步修正历史消费。原用量、每日消费和远程余额保持不变。</small
        ><button class="primary">预览更正</button>
      </form>
      <template v-else-if="action === '复核旧版小额充值'">
        <p>仅勾选你确认没有真实到账的记录。排除后不再保留该笔分类，无法恢复。</p>
        <label class="check"
          ><input
            type="checkbox"
            :checked="chosen.length === small.length"
            @change="chosen = chosen.length === small.length ? [] : small.map((m) => m.id)"
          />全选 {{ small.length }} 笔</label
        >
        <div class="ledger-scroll">
          <label v-for="m in small" :key="m.id" class="check"
            ><input type="checkbox" :value="m.id" v-model="chosen" />{{ date(m.at, true) }} · {{ m.amount }}
            {{ provider.currency }}</label
          >
        </div>
        <button class="primary" :disabled="!chosen.length" @click="dismissSmall">
          排除记录 · {{ chosen.length }} 笔
        </button>
      </template>
      <template v-else-if="fund"
        ><form class="stack receipt-form" @submit.prevent="record">
          <div class="row wrap" v-if="original">
            <b>原到账 {{ original }} {{ provider.currency }}</b
            ><button type="button" @click="localType('充值')">全部充值</button
            ><button type="button" @click="localType('赠送')">全部赠送</button>
          </div>
          <div class="fields">
            <label
              >充值部分<input v-model="fund.credit" inputmode="decimal" pattern="[0-9]*\.?[0-9]+" required /></label
            ><label
              >赠送部分<input v-model="fund.gift" inputmode="decimal" pattern="[0-9]*\.?[0-9]+" required /></label
            ><label
              >实际支付<input
                v-model="fund.paid"
                inputmode="decimal"
                pattern="[0-9]*\.?[0-9]+"
                placeholder="默认等额同币种" /></label
            ><label
              >支付币种<select v-model="fund.unit">
                <option>USD</option>
                <option>CNY</option>
              </select></label
            ><label class="note">备注<input v-model="fund.note" maxlength="256" /></label>
          </div>
          <small v-if="original"
            >更正后的到账金额为充值与赠送之和。差额同步调整本地余额，原有实付按填写值保留。</small
          >
          <div class="row"><button class="primary">保存到账</button></div>
        </form></template
      >
    </Sheet>
</template>
