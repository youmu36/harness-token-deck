<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { call, error, money, toast } from '../store'
import Sheet from '../Sheet.vue'
import type { CloudWallet } from './cloud'

type Field = { value: string | null; conflict: boolean; held: number }
type Totals = { credit: Field; spend: Field }
type Day = { day: string; spend: string; credit: string }
type Details = { totals: Totals; days: Day[]; pending: number; pendingCredit:boolean; pendingSpend:boolean; creditDifference:string|null; spendDifference:string|null }
type Preview = { id: string; before: Totals; after: Totals }

const props = defineProps<{ wallet: CloudWallet }>()
const emit = defineEmits<{ close: [] }>()
const { walletId, unit } = props.wallet
const info = ref<Details | null>()
const busy = ref(false), editing = ref(false)
const plan = ref<{ id: string }>(), draft = ref<Preview>()
const values = ref({ spend: '', credit: '' })
const axes = ['spend', 'credit'] as const
const labels = { spend: '历史消费', credit: '历史充值' }

const blocked=computed(()=>!!((values.value.credit && info.value?.pendingCredit) || (values.value.spend && info.value?.pendingSpend)))
function discard() {
  if (draft.value) void call('discardSyncPreview', { previewId: draft.value.id })
  draft.value = undefined
}
onUnmounted(discard)

async function load() {
  busy.value = true
  error.value = ''
  try { info.value = await call<Details | null>('syncReadBook', { walletId }) }
  catch { /* Sheet displays the bridge error alongside the retry action. */ }
  finally { busy.value = false }
}
onMounted(load)

async function merge() {
  busy.value = true
  error.value = ''
  try {
    if (!plan.value) {
      plan.value = await call('syncPlan', { scope: walletId })
    } else {
      const previewId = plan.value.id
      plan.value = undefined
      info.value = await call('syncStart', { scope: walletId, previewId, wait: true })
    }
  } catch { plan.value = undefined }
  finally { busy.value = false }
}

async function submit() {
  if (busy.value || blocked.value) return
  busy.value = true
  error.value = ''
  try {
    if (!draft.value) {
      draft.value = await call<Preview>('previewSupplier', {
        walletId, spend: values.value.spend || null, credit: values.value.credit || null
      })
    } else {
      await call('syncManage', { previewId: draft.value.id })
      info.value = await call<Details>('syncReadBook',{walletId})
      discard()
      editing.value = false
      values.value = { spend: '', credit: '' }
      toast('已校准云端历史金额')
    }
  } catch {
    // A new local charge or a newer cloud version can invalidate the preview while the form is open.
    discard()
    editing.value = false
    info.value = undefined
  } finally { busy.value = false }
}
</script>
<template>
  <Sheet :title="'云端供应商钱包 · ' + wallet.alias" :locked="busy" @close="emit('close')">
    <div v-if="info === undefined">
      <small v-if="busy">正在读取云端钱包…</small>
      <button v-else @click="load">重新读取</button>
    </div>
    <div v-else class="stack">
      <div v-if="info" class="fields">
        <div v-for="axis in axes" :key="axis" class="review">
          <small>{{ labels[axis] }}</small>
          <strong>{{ money(info.totals[axis].value, unit) }}</strong>
          <small v-if="axis==='credit'?info.pendingCredit:info.pendingSpend">本机有待合并记录</small>
          <small v-if="info.totals[axis].conflict || info.totals[axis].held" class="warning">金额待核对，请校准</small>
        </div>
      </div>
      <template v-if="!info || info.pending">
        <small>{{ info ? '有待同步的收支或余额。已同步的项目可单独校准。' : '首次合并后即可查看每日收支和校准历史金额。' }}</small>
        <div v-if="plan" class="review stack">
          <span>只合并「{{ wallet.alias }}」的收支、核对记录和已授权的余额。</span>
          <div class="spread">
            <button :disabled="busy" @click="plan=undefined">取消</button>
            <button class="primary" :disabled="busy" @click="merge">确认合并此钱包</button>
          </div>
        </div>
        <button v-else class="primary" :disabled="busy" @click="merge">预览合并此钱包</button>
      </template>
      <button v-if="info && !editing" class="primary" :disabled="busy" @click="editing=true">校准历史金额</button>
      <form v-if="info && editing" class="stack" @submit.prevent="submit">
        <template v-if="!draft">
          <small>填写校准后的云端历史金额。留空保持原值，填 0 清零。本机金额、余额和日流水保持不变。</small>
          <div class="fields">
            <label v-for="axis in axes" :key="axis">{{ labels[axis] }}校准值
              <input v-model.trim="values[axis]" :name="axis" inputmode="decimal" maxlength="36"
                pattern="[0-9]*\.?[0-9]+" placeholder="留空不改" :disabled="busy" />
            </label>
          </div>
          <div class="spread">
            <button type="button" :disabled="busy" @click="editing=false; values={spend:'',credit:''}">取消</button>
            <button class="primary" :disabled="busy || blocked || (!values.credit && !values.spend)">预览校准</button>
          </div>
        </template>
        <template v-else>
          <div class="review stack">
            <template v-for="axis in axes" :key="axis">
              <span v-if="values[axis]">{{ labels[axis] }}　{{ money(draft.before[axis].value,unit) }} → {{ money(draft.after[axis].value,unit) }}</span>
            </template>
          </div>
          <div class="spread">
            <button type="button" :disabled="busy" @click="discard">返回修改</button>
            <button class="primary" :disabled="busy">确认校准</button>
          </div>
        </template>
      </form>
      <template v-if="info">
        <small v-if="info.creditDifference!==null && info.spendDifference!==null">
          期初和校准差额 · 充值 {{money(info.creditDifference,unit)}} · 消费 {{money(info.spendDifference,unit)}}
        </small>
        <h2>每日收支</h2>
        <div v-if="info.days.length" class="table">
          <table aria-label="云端每日收支">
            <thead><tr><th>账务日</th><th>消费</th><th>充值</th></tr></thead>
            <tbody>
              <tr v-for="row in info.days" :key="row.day">
                <th scope="row">{{ row.day }}</th>
                <td>{{ money(row.spend,unit) }}</td>
                <td>{{ money(row.credit,unit) }}</td>
              </tr>
            </tbody>
          </table>
        </div>
        <small v-else>暂无日流水</small>
      </template>
    </div>
  </Sheet>
</template>
<style scoped>
strong { display:block; margin-top:6px; font-size:21px }
.review, .fields label { overflow-wrap:anywhere; min-width:0 }
.table, strong { font-variant-numeric:tabular-nums }
</style>
