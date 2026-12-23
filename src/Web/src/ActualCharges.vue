<script setup lang="ts">
import { ask } from './confirm'
import { computed, reactive, ref, watch } from 'vue'
import { type Wallet, hidden, call, save, revision, money, date, state, error } from './store'
import Sheet from './Sheet.vue'
import { useRead } from './useRead'
type Actual = {
  id: string
  refund: string
  from: number
  until: number
  actual: string
  estimate: string | null
  missing: number
}
const props = defineProps<{ account: Wallet }>()
const active = computed(() => props.account.provider.state === 'active')
const { id: provider, currency } = props.account.provider
const batch = ref(''),
  preview = ref<Actual[]>([]),
  show = ref(''),
  refund = ref(''),
  entry = ref<Actual>()
const range = reactive({ from: '', until: '', actual: '' })
const page = ref(0),
  query = useRead<Actual[]>('actuals')
const actuals = computed(() => query.data.value ?? [])
watch(
  [revision, page, hidden],
  () => {
    if (!hidden.value) return query.read({ provider, page: page.value })
  },
  { immediate: true }
)
async function importBatch(confirm = false) {
  const stamp = (v: string) => Date.parse(v.replace(' ', 'T') + 'Z') - state.settings.offset * 60000
  const records = batch.value
    .trim()
    .split(/\r?\n/)
    .map((s) => {
      const [a, b, actual, extra] = s.split(/[,\t]/).map((t) => t.trim())
      return { from: a && stamp(a), until: b && stamp(b), actual: extra === undefined ? actual : '' }
    })
  if (records.some((x) => !x.actual || !Number.isFinite(x.from) || !Number.isFinite(x.until))) {
    error.value = '请检查每行起止时间和金额'
    return
  }
  if (confirm) {
    if (await save('actualBatch', { provider, records, confirm })) {
      show.value = ''
      batch.value = ''
      preview.value = []
      page.value = 0
    }
  } else preview.value = await call<Actual[]>('actualBatch', { provider, records, confirm })
}
async function postRefund() {
  if (
    entry.value &&
    (await save('refund', { id: entry.value.id, expected: entry.value.refund, amount: refund.value }))
  )
    show.value = ''
}
async function reconcile() {
  const stamp = (v: string) => Date.parse(v + 'Z') - state.settings.offset * 60000
  const args = { provider, from: stamp(range.from), until: stamp(range.until), actual: range.actual }
  const p = await call<Actual>('actual', { ...args, confirm: false })
  if (
    (await ask(
      '区间实扣 ' +
        money(p.actual, currency) +
        '，本地估算 ' +
        money(p.estimate, currency) +
        '，缺价 ' +
        (p.missing < 0 ? '未知' : p.missing) +
        ' 笔。确认登记实扣？'
    )) &&
    (await save('actual', { ...args, confirm: true }))
  )
    show.value = ''
}
function editRefund(a:Actual) {
  entry.value=a
  refund.value=a.refund
  show.value='退款核销'
}
</script>
<template>
  <section class="panel stack">
    <div class="spread wrap">
      <h2>实扣区间 · {{ currency }}</h2>
      <div v-if="active" class="row">
        <button @click="show = '批量导入'">批量导入</button
        ><button class="primary" @click="show = '登记实扣'">登记实扣</button>
      </div>
    </div>
    <div class="ledger-scroll" tabindex="0" aria-label="实扣区间" :key="page">
      <div class="empty" v-if="!actuals.length">暂无实扣记录</div>
      <div v-for="a in actuals" :key="a.id" class="spread wrap movement">
        <div>
          {{ date(a.from, true) }} 至 {{ date(a.until, true)
          }}<small
            >导入时估算 {{ money(a.estimate, currency) }} ·
            {{ a.missing < 0 ? '缺少逐笔证据' : '缺价 ' + a.missing + ' 笔' }}</small
          >
        </div>
        <div class="row">
          实扣 {{ money(a.actual, currency) }} · 已退 {{ money(a.refund, currency)
          }}<button
            v-if="active"
            @click="editRefund(a)"
          >
            核销退款
          </button>
        </div>
      </div>
    </div>
    <div class="row" v-if="page || actuals.length === 100">
      <button :disabled="!page" @click="page--">上一页</button><small>第 {{ page + 1 }} 页</small
      ><button :disabled="actuals.length < 100" @click="page++">下一页</button>
    </div>
  </section>
  <Sheet v-if="show" :title="show" @close="show = ''">
    <form v-if="show === '登记实扣'" class="stack" @submit.prevent="reconcile">
      <div class="fields">
        <label>起点<input type="datetime-local" v-model="range.from" required /></label
        ><label>截止（不含）<input type="datetime-local" v-model="range.until" required /></label
        ><label>实扣 · {{ currency }}<input v-model="range.actual" required /></label>
      </div>
      <button class="primary">预览对账</button>
    </form>
    <form v-else-if="show === '批量导入'" class="stack" @submit.prevent="importBatch()">
      <label
        >每行填起点、截止（不含）、实扣 {{ currency }}。使用账务时区，以逗号或制表符分隔。<textarea
          v-model="batch"
          @input="preview = []"
          placeholder="2026-12-01 00:00,2026-12-02 00:00,1.25"
          rows="5"
          required
        />
      </label>
      <div class="row">
        <button>预览</button
        ><button class="primary" v-if="preview.length" type="button" @click="importBatch(true)">
          确认 {{ preview.length }} 条
        </button>
      </div>
      <div v-for="a in preview">
        {{ date(a.from, true) }} → {{ date(a.until, true) }} · 实扣 {{ money(a.actual, currency) }} · 估算
        {{ money(a.estimate, currency) }}
      </div>
    </form>
    <form v-else-if="entry" class="stack" @submit.prevent="postRefund">
      <label>该区间累计退款 · {{ currency }}<input required v-model="refund" /></label
      ><small>只冲减此区间的实扣，余额和本地估算不变。</small><button class="primary">保存核销</button>
    </form>
  </Sheet>
</template>
