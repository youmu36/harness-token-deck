<script setup lang="ts">
import { computed, ref, watch, defineAsyncComponent } from 'vue'
import { type Wallet, revision, hidden, money, date, save } from './store'
import { useRead } from './useRead'
import StatementList from './StatementList.vue'
import StatementDate from './StatementDate.vue'
import Calibration from './Calibration.vue'
import type { Row } from './observations'
import ObservationRow from './ObservationRow.vue'
const props = defineProps<{ account: Wallet; mode?: string; editId?: string }>()
const emit = defineEmits<{ close: [] }>()
const manual = ref(false)
const active = computed(() => props.account.provider.state === 'active')
const { id: provider, currency } = props.account.provider
const remote = computed(() => props.account.available.remote)
const period = ref('')
const ReceiptEditor = defineAsyncComponent(() => import('./ReceiptEditor.vue'))
const ActualCharges = defineAsyncComponent(() => import('./ActualCharges.vue'))
const selected = ref(''),
  page = ref(0)
const editing = computed(() => selected.value || props.editId)
const query = useRead<Row[]>(props.mode === '待核对' ? 'pendingFunds' : 'observations')
const rows = computed(() => query.data.value ?? [])
function open(id: string) {
  selected.value = id
}
function close() {
  selected.value = ''
  emit('close')
}
watch(
  [revision, page, hidden, () => props.editId],
  () => {
    if (hidden.value || props.editId || props.mode === '本地消费校准' || props.mode === '远程观测流水') {
      query.cancel()
      return
    }
    return query.read({ provider, page: page.value })
  },
  { immediate: true }
)
</script>
<template>
  <template v-if="mode === '本地消费校准'">
    <Calibration :account="account" />
    <details class="panel">
      <summary @click="manual = !manual">手工实扣登记与退款</summary>
      <ActualCharges v-if="manual" :account="account" />
    </details>
  </template>
  <section v-else-if="!editId" class="panel stack">
    <div class="spread wrap">
      <h2>{{ mode === '待核对' ? '核对重复到账' : '远程观测流水' }}</h2>
      <div v-if="remote && active" class="row wrap">
        <small
          >{{ remote.state }} {{ remote.last ? date(remote.last.at, true) : '' }} · 余额
          {{ money(remote.last?.balance, currency) }}</small
        >
        <button @click="save('remote', { provider }, '已请求余额')">刷新余额</button>
      </div>
    </div>
    <small v-if="mode === '待核对'"
      >请先核对同期到账和订单依据。待核对记录不增加本地余额、充值和实付，重复记录可关联手工到账或标为其他。</small
    >
    <small v-else
      >余额随查询更新。全部关联分支结束、采集追平且余额与扣费不再变化后，按账户汇总。同期没有本机用量的远程消费会单独标注，不扣本地余额。到账推算按 1.00
      {{ currency }} 门槛向上取整。</small
    >
    <small v-if="remote?.period && mode !== '待核对'"
      >自 {{ date(remote.period.from, true) }} 起的变动等待汇总。</small
    >
    <StatementDate v-if="mode === '远程观测流水'" :provider="provider" remote v-model="period" />
    <!-- @vue-generic {Row} -->
    <StatementList
      v-if="mode === '远程观测流水'"
      :provider="provider"
      :day="period"
      :remote="true"
      :label="mode"
      v-slot="{ row: { observation: o, mark: m } }"
    >
      <ObservationRow :observation="o" :mark="m" :active="active" :currency="currency" @open="open" />
    </StatementList>
    <div v-else class="ledger-scroll" :key="page" tabindex="0" :aria-label="mode">
      <small v-if="!rows.length">{{ mode === '待核对' ? '暂无待核对到账' : '暂无远程观测' }}</small>
      <ObservationRow
        v-for="{ observation: o, mark: m } in rows"
        :key="o.id"
        :observation="o"
        :mark="m"
        :active="active"
        :currency="currency"
        @open="open"
      />
    </div>
    <div v-if="mode === '待核对' && (page || rows.length === 100)" class="row">
      <button :disabled="!page" @click="page--">上一页</button><small>第 {{ page + 1 }} 页</small
      ><button :disabled="rows.length < 100" @click="page++">下一页</button>
    </div>
  </section>
  <ReceiptEditor v-if="editing" :key="editing" :account="account" :edit-id="editing" @close="close" />
</template>
