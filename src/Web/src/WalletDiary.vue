<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { type Charge, type PeriodOption, type Wallet, hidden, revision, walletId, money, date } from './store'
import { useRead } from './useRead'
import StatementDate from './StatementDate.vue'
const props = defineProps<{ provider: Wallet['provider']; selected:PeriodOption }>()
const section = '日记账本',
  period = ref('')
type Entry = {
  suspectedOtherDevice: string
  other: string
  pending: string
  day: string
  local: string | null
  expense: Charge
  estimate: string | null
  income: string
  gift: string
  change: string
  refund: string
  missing: number
}
const diaryRemote = computed(()=>props.selected.mode==='remote')
const query = useRead<Entry[]>('diary'),
  readingDiary = query.loading
const diary = computed(() => query.data.value ?? [])
watch(
  diaryRemote,
  () => {
    period.value = ''
    query.cancel()
  },
  { flush: 'sync' }
)
watch(period, () => query.cancel(), { flush: 'sync' })
watch(
  [revision, period, hidden],
  () => {
    if (!period.value || hidden.value) {
      query.cancel()
      return
    }
    return query.read({ provider: props.provider.id, month: period.value, periodId:props.selected.id, remote: diaryRemote.value })
  },
  { immediate: true }
)
</script>
<template>
  <section class="panel stack">
    <div class="spread wrap">
      <div><h2>{{diaryRemote?'远程日账':'本地日账'}}</h2>
        <small v-if="selected.start>=0">{{date(selected.start,true)}} 之后 · {{selected.end?date(selected.end,true)+' 截止':'当前期间'}}</small>
      </div>
      <StatementDate
        :key="walletId + diaryRemote"
        :period-id="selected.id"
        v-model="period"
        :provider="walletId"
        :remote="diaryRemote"
        monthly
      />
    </div>
    <small>{{
      diaryRemote
        ? '优先显示已核实的实扣。区间跨日时请在流水中查看起止时间，余额推算仅供参考。'
        : '按请求发生日汇总，保留本地更正和校准记录。'
    }}</small>
    <div class="ledger-scroll" :key="section + period + diaryRemote" tabindex="0" :aria-label="section">
      <div class="table" v-if="diary.length">
        <table>
          <thead>
            <tr>
              <th>账务日</th>
              <th>充值</th>
              <th>赠送</th>
              <th>消费</th>
              <template v-if="diaryRemote"
                ><th>退款</th>
                <th>其他</th>
                <th>待核对</th></template
              >
              <template v-else
                ><th>原始估算</th>
                <th>余额调整</th></template
              >
            </tr>
          </thead>
          <tbody>
            <tr v-for="d in diary" :key="d.day">
              <th>{{ d.day }}</th>
              <td>{{ money(d.income, provider.currency) }}</td>
              <td>{{ money(d.gift, provider.currency) }}</td>
              <td>
                {{ money(d.expense.amount, provider.currency)
                }}<small v-if="diaryRemote"
                  >{{ d.expense.source }} {{ d.expense.through ? date(d.expense.through).slice(-5) : '' }}</small
                ><small v-else-if="d.missing">{{ d.missing }} 笔未计价</small>
                <small v-if="diaryRemote && +d.suspectedOtherDevice > 0" class="warning">
                  疑似其他设备消费 {{ money(d.suspectedOtherDevice, provider.currency, 10) }}
                </small>
              </td>
              <template v-if="diaryRemote"
                ><td>{{ money(d.refund, provider.currency) }}</td>
                <td>{{ money(d.other, provider.currency) }}</td>
                <td>{{ money(d.pending, provider.currency) }}</td></template
              >
              <template v-else
                ><td>{{ money(d.estimate, provider.currency) }}</td>
                <td>{{ money(d.change, provider.currency) }}</td></template
              >
            </tr>
          </tbody>
        </table>
      </div>
      <div v-else class="empty">{{ readingDiary ? '正在读取账目…' : '本期没有账目' }}</div>
    </div>
  </section>
</template>
