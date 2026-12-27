<script setup lang="ts">
import { computed, defineAsyncComponent, ref, watch } from 'vue'
import { amounts, cloudRevision, date, hidden, money, num, pct, publication, state } from '../store'
import { useRead } from '../useRead'
import { useCloud, type Status } from './cloud'

const SharedBalance = defineAsyncComponent(() => import('./SharedBalance.vue'))
const adjusting = ref(false)
type Summary = {
  recalculated: string; calibrationDay?: string; creditPending: boolean; spendPending: boolean
  tokens: string; requests: string; unknown: string
  hitPercent: string | null; tps: string | null; estimatedSpeed: boolean
  cost: Record<string, string>; paid: Record<string, string>
  balance: string | null; observedAt: number | null; totalCredit: string | null; totalSpent: string | null
  actual: string | null; estimate: string | null; difference: string | null
  refund: string; creditConflict: boolean; spendConflict: boolean; balanceConflict: boolean; estimatedCharge: boolean
  pending: string; postedSpend: string; credit: string; gift: string; partialDays: number; conflicts: number
}
const props = defineProps<{ provider?: string; current?: Status }>()
const own = props.provider ? undefined : useCloud()
const status = computed(() => props.current ?? own?.status.value)
const provider = ref(props.provider ?? ''), device = ref(''), first = ref(''), last = ref('')
const { data, read, cancel, loading } = useRead<Summary>('deviceSummary')
const selected = computed(() => status.value?.links.find(l => l.provider === provider.value))
const peer = computed(() => status.value?.devices.find(d => d.device === device.value))
const unassigned = computed(() => status.value?.identity?.settings.unassigned)
const available = computed(() => !!selected.value || (provider.value === '' && unassigned.value))
const count = (value: string) => BigInt(value).toLocaleString('zh-CN')
const unit = computed(() => selected.value?.unit)
const remote = computed(() => selected.value?.mode === 'remote')
const refresh = ref(0)
watch(status, value => {
  if (!props.provider && value && !selected.value) provider.value = value.links[0]?.provider ?? ''
}, { immediate: true })
watch([provider, device, first, last, available, refresh, cloudRevision, hidden, publication], () => {
  cancel()
  if (hidden.value || !available.value || (last.value && first.value > last.value)) return
  void read({ provider: provider.value, device: device.value || null, first: first.value || null, last: last.value || null })
}, { immediate: true })
</script>
<template>
  <section v-if="status?.identity && (status.links.length || unassigned)" class="stack" :class="{panel: !props.provider}">
    <div class="spread wrap">
      <h2>{{ selected?.alias || '未归属供应商' }} · 按账务日汇总</h2>
      <button :disabled="loading" @click="refresh++">刷新本机视图</button>
    </div>
    <div class="fields">
      <label v-if="!props.provider">共享钱包<select v-model="provider">
        <option v-for="l in status.links" :value="l.provider" :key="l.walletId">{{ l.alias }} · {{ l.unit }}</option>
        <option v-if="unassigned" value="">未归属供应商</option>
      </select></label>
      <label>设备范围<select v-model="device">
        <option value="">全部设备</option>
        <option :value="status.identity.device">本机 · {{ status.identity.settings.alias }}</option>
        <option v-for="d in status.devices" :key="d.lineage" :value="d.device">{{ d.alias }} · {{ d.device.slice(0,6) }}{{ d.retired ? ' · 已接管' : '' }}</option>
      </select></label>
      <label>开始日期<input type="date" v-model="first" :max="last" /></label>
      <label>结束日期<input type="date" v-model="last" :min="first" /></label>
    </div>
    <div class="spread wrap">
      <small>{{ peer ? '该设备发布于 ' + date(peer.uploadedAt,true) : status.identity.lastSuccess ? '本机上次同步 ' + date(status.identity.lastSuccess,true) : '尚未完成同步' }} · {{ status.pending }} 项待同步</small>
      <button v-if="first || last" class="link" @click="first = last = ''">全部日期</button>
    </div>
    <small v-if="first && last && first > last" class="warning">开始日期不能晚于结束日期。</small>
    <p v-else-if="loading" role="status">正在汇总已发布的日数据…</p>
    <template v-else-if="data">
      <div class="fields review readings">
        <div><small>Token</small><strong>{{ count(data.tokens) }}</strong></div>
        <div><small>请求</small><strong>{{ count(data.requests) }}</strong></div>
        <div><small>缓存命中率</small><strong>{{ pct(data.hitPercent) }}</strong></div>
        <div><small>平均 TPS</small><strong>{{ data.estimatedSpeed ? '≈ ' : '' }}{{ num(data.tps, 1) }}</strong></div>
        <div><small>估算成本</small><strong>{{ amounts(data.cost,10) }}</strong></div>
      </div>
      <small v-if="Number(data.unknown)" class="warning">{{ data.unknown }} 笔未定价，估算只含已知价格。</small>
      <div v-if="selected" class="fields readings">
        <template v-if="!first && !last && (!device || remote)">
          <div><small>{{ remote ? data.balanceConflict ? '余额待复核' : '最新有效余额' : '合计余额' }}</small><strong>{{ money(data.balance,unit,10) }}</strong><small v-if="data.observedAt">{{ date(data.observedAt,true) }}</small></div>
          <div v-if="!device"><small>{{ data.creditPending ? '充值总额 · 历史待补' : '含历史充值' }}</small><strong>{{ money(data.totalCredit,unit,10) }}</strong></div>
          <div v-if="!device"><small>{{ data.spendPending ? '消费总额 · 历史待补' : '含历史消费' }}</small><strong>{{ money(data.totalSpent,unit,10) }}</strong></div>
        </template>
        <div><small>期间充值</small><strong>{{ data.creditConflict ? '待复核' : money(data.credit,unit,10) }}</strong></div>
        <div><small>期间赠送</small><strong>{{ data.creditConflict ? '待复核' : money(data.gift,unit,10) }}</strong></div>
        <div><small>实付</small><strong>{{ data.creditConflict ? '待复核' : amounts(data.paid,10) }}</strong></div>
        <template v-if="remote">
          <div><small>已知退款</small><strong>{{ money(data.refund,unit,10) }}</strong></div>
          <div><small>{{ data.estimatedCharge ? '含余额推算' : '站点消费' }}</small><strong>{{ data.spendConflict ? '待复核' : money(data.actual,unit,10) }}</strong></div>
          <div><small>正常用量估算</small><strong>{{ money(data.estimate,unit,10) }}</strong></div>
          <div><small>同范围差额</small><strong>{{ money(data.difference,unit,10) }}</strong></div>
        </template>
        <template v-else>
          <div><small>已记消费</small><strong>{{ money(data.postedSpend,unit,10) }}</strong></div>
          <div><small>待结算 · 已扣款</small><strong>{{ money(data.pending,unit,10) }}</strong></div>
        </template>
      </div>
      <div v-if="selected && !remote && !device && !first && !last" class="spread wrap">
        <small v-if="data.calibrationDay" :class="{warning:Number(data.recalculated)}">
          上次校准截至 {{ data.calibrationDay }}
          <template v-if="Number(data.recalculated)"> · 收到迟到收支，已重算差额 {{ money(data.recalculated,unit,10) }}，请复核</template>
        </small>
        <button :disabled="status.busy" @click="adjusting = true">校准共同余额</button>
        <SharedBalance v-if="adjusting" :link="selected" :minimum="data.calibrationDay ?? undefined" @close="adjusting = false" />
      </div>
      <small v-if="data.conflicts || data.partialDays" class="warning">{{ data.partialDays }} 天覆盖不足 · {{ data.conflicts }} 项冲突。仅列可核对范围，请在同步设置或原账户复核。</small>
      <small>仅使用本机已发布的日数据和其他设备上次完整的快照。跨设备不提供会话与小时下钻。{{ state.hasPending ? '本机有待汇总用量。' : '' }}</small>
    </template>
  </section>
  <div v-else-if="status" class="panel empty">请先在「钱包管理」开启同步，再查看设备汇总。</div>
</template>
<style scoped>
.readings { grid-template-columns:repeat(auto-fit,minmax(165px,1fr)) }
.readings strong { display:block; font-size:18px; margin-top:6px; font-variant-numeric:tabular-nums }
</style>
