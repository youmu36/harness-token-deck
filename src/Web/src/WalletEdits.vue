<script setup lang="ts">
import {ref,reactive,computed,defineAsyncComponent,onMounted} from 'vue'
import {changing,walletId,call,save,date,money,type Wallet} from './store'
import {label,type Movement,type LocalEdit} from './movements'
import {ask} from './confirm'
import Sheet from './Sheet.vue'
const LocalFunding=defineAsyncComponent(()=>import('./wallet/LocalFunding.vue'))
const props=defineProps<{account:Wallet;request:LocalEdit}>()
const emit=defineEmits<{reset:[];classify:[id:string];close:[]}>()
const provider=computed(()=>props.account.provider),w=computed(()=>props.account.wallet)
const action=ref({adjust:'余额校准',correct:'更正账目',small:'复核旧版小额充值',receipts:'调整充值与赠送',fund:'登记到账'}[props.request.kind])
const movement=ref<Movement>()
const loading=ref(false)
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
  if (loading.value) return
  loading.value = true
  try {
    const data = await call<Movement[]>('receipts', { provider, page: p })
    if (provider !== walletId.value) return
    receipts.value = data
    receiptPage.value = p
  } finally { loading.value = false }
}
function editReceipt(m: Movement) {
  if (m.kind === '入账') modify(m)
  else emit('classify',m.id)
}
const target=ref('')
function modify(m?: Movement) {
  movement.value = m
  action.value = m ? '更正与校准' : '登记到账'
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
        money(preview.before, props.account.provider.currency) +
        ' → ' +
        money(preview.after, props.account.provider.currency) +
        '，本地余额变动 ' +
        money(preview.balanceDelta, props.account.provider.currency) +
        '。保留原用量和每日消费，确认更正？'
    ))
  )
    return
  if (await save('correction', { ...data, confirm: true })) {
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
  if (providerId === walletId.value && (await ask(`本地余额 ${money(expected, provider.value.currency)} → ${money(balance, provider.value.currency)}，调整 ${money(delta, provider.value.currency)}，确认？`)))
    if (await save('adjust', { provider: providerId, expected, balance })) {
      emit('close')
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
}
async function dismissSmall() {
  if (
    !chosen.value.length ||
    !(await ask('将选中的 ' + chosen.value.length + ' 笔删除，并从累计充值和默认实付中剔除？余额保持不变。'))
  )
    return
  if (await save('dismissSmall', { provider: walletId.value, ids: chosen.value }, '已排除所选记录')) {
    emit('close')
  }
}
const request=props.request
if (request.kind==='correct') correct(request.field)
if (request.kind==='fund') modify(request.movement)
onMounted(() => {
  if (request.kind==='small') return reviewSmall()
  if (request.kind==='receipts') return chooseReceipt()
})
</script>
<template>
    <Sheet
      :locked="changing"
      :title="action === '更正账目' && correction.field.startsWith('历史') ? '调整' + correction.field : action"
      @close="emit('close')"
    >
      <template v-if="action === '调整充值与赠送'">
        <div class="ledger-scroll">
          <div v-if="!receipts.length" class="empty">{{loading?'正在读取到账记录…':'暂无到账记录'}}</div>
          <div v-for="m in receipts" :key="m.id" class="movement spread">
            <div>
              <small>{{ m.day }} · {{ label(m) }}　{{ m.note }}</small
              >充值 {{ money(m.credit, provider.currency) }}　赠送 {{ money(m.gift, provider.currency) }}
            </div>
            <button @click="editReceipt(m)">调整</button>
          </div>
        </div>
        <div v-if="receiptPage || receipts.length === 25" class="row">
          <button :disabled="loading || !receiptPage" @click="chooseReceipt(receiptPage - 1)">上一页</button
          ><button :disabled="loading || receipts.length < 25" @click="chooseReceipt(receiptPage + 1)">下一页</button>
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
          {{ money(account.pendingSpend, provider.currency) }}。</small
        >
        <div class="fields">
          <label
            >更正项目<select v-model="correction.field" @change="correct(correction.field)">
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
            ><input type="checkbox" :value="m.id" v-model="chosen" />{{ date(m.at, true) }} · {{ money(m.amount, provider.currency) }}
            {{ provider.currency }}</label
          >
        </div>
        <button class="primary" :disabled="!chosen.length" @click="dismissSmall">
          排除记录 · {{ chosen.length }} 笔
        </button>
      </template>
      <LocalFunding v-else :provider="provider" :movement="movement" @saved="emit('reset')" @close="emit('close')" />
    </Sheet>
</template>
