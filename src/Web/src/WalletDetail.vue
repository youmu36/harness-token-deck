<script setup lang="ts">
import { defineAsyncComponent } from 'vue'
import { ref, computed, watch } from 'vue'
import { walletId, selectedAccount, money, date } from './store'
import WalletEdits from './WalletEdits.vue'
import {label,type Movement} from './movements'
import Icon from './Icon.vue'
import StatementList from './StatementList.vue'
import StatementDate from './StatementDate.vue'
const Remote = defineAsyncComponent(() => import('./Remote.vue'))
const WalletDiary = defineAsyncComponent(() => import('./WalletDiary.vue'))
const local = ref(false),
  section = ref('本地资金流水')
const period = ref('')
const flowNames = ['本地资金流水', '远程观测流水']
const hiddenFlow = ref(localStorage.getItem('hiddenFlow') || '')
const panes = computed(() => [
  ...flowNames.filter((n) => n !== hiddenFlow.value),
  '日记账本',
  '本地消费校准',
  ...(account.value?.available.pending ? ['待核对'] : [])
])
function toggleFlow(n: string) {
  hiddenFlow.value = hiddenFlow.value === n ? '' : n
  localStorage.setItem('hiddenFlow', hiddenFlow.value)
  if (section.value === hiddenFlow.value) section.value = panes.value[0]
}
const account = computed(() =>
    selectedAccount.value && 'postedSpend' in selectedAccount.value ? selectedAccount.value : undefined
  ),
  provider = computed(() => account.value!.provider),
  w = computed(() => account.value!.wallet)
section.value = panes.value[0]
const edits=ref<InstanceType<typeof WalletEdits>>()
const remoteId=ref('')
watch(section,()=>{period.value='';remoteId.value=''})
function classify(id: string) {
  remoteId.value = id.slice(7)
}
function closeRemote() {
  remoteId.value=''
  if(section.value==='待核对' && !account.value?.available.pending)section.value=panes.value[0]
}
</script>
<template>
  <template v-if="account">
    <section class="panel stack wallet-summary">
      <header>
        <div>
          <div class="row wrap">
            <small>{{ local ? '本地余额' : account.available.source }}</small
            ><button class="link" v-if="account.available.remote" @click="local = !local">
              {{ local ? '查看默认余额' : '查看本地余额' }}</button
            ><small v-if="w.missing">{{ w.missing }} 笔未定价</small>
          </div>
          <h1>{{ money(local ? w.balance : account.available.amount, provider.currency) }}</h1>
        </div>
        <div class="row wrap" v-if="provider.state === 'active'">
          <button @click="edits?.openAdjustment()">校准余额</button
          ><button @click="edits?.correct()">更正账目</button
          ><button class="primary" @click="edits?.modify()"><Icon name="plus" />登记到账</button>
        </div>
        <small v-else>历史账目 · 只读</small>
      </header>
      <div class="metrics">
        <div
          v-for="(v, k) in {
            累计充值: account.credit,
            历史充值: w.pastCredit,
            充值总额: account.totalCredit,
            累计消费: account.postedSpend,
            历史消费: w.pastSpent,
            消费总额: account.postedTotal
          }"
        >
          <button
            class="link history-edit"
            v-if="provider.state === 'active' && k.startsWith('历史')"
            @click="edits?.correct(k)"
            :aria-label="'调整' + k"
          >
            调整</button
          ><small>{{ k }}{{ k === '累计消费' && account.available.remote ? ' · 本地' : '' }}</small
          ><b>{{ money(v, provider.currency) }}</b
          ><small v-if="k === '历史充值'">累计赠送　{{ money(w.gift, provider.currency) }}</small>
          <small class="pending-money" v-if="k === '累计消费'" title="已计入本地余额，分支结算后转入累计消费"
            >待处理 {{ money(account.pendingSpend, provider.currency, 10) }}</small
          >
          <small class="pending-money" v-if="k === '累计充值'" title="待核对的远程到账，可能与本地登记重复"
            >待核对 {{ money(account.pendingReceipt, provider.currency, 10) }}</small
          >
        </div>
      </div>
      <small v-if="Number(account.pendingSpend) || Number(account.pendingRemote)"
        >本地消费已从余额扣除，生成流水后计入累计和总额。<template v-if="Number(account.pendingRemote)"
          >远程待结算{{ account.available.remote?.period?.debit == null ? '净减少' : '消费' }}
          {{ money(account.pendingRemote, provider.currency, 10) }}，仅供对照。</template
        ></small
      >
    </section>
    <div v-if="account.available.smallCount && provider.state === 'active'" class="spread wrap review">
      <span
        >旧版有 {{ account.available.smallCount }} 笔低于 1.00 的远程充值，共
        {{ money(account.available.smallTotal, provider.currency, 10) }}。余额波动可能被误记为充值。</span
      >
      <button @click="edits?.reviewSmall()">复核小额充值</button>
    </div>
    <div class="spread wrap">
      <div class="subnav">
        <button v-for="n in panes" :aria-pressed="section === n" @click="section = n">
          {{ n }}{{ n === '待核对' ? ' · ' + account.available.pending : '' }}
        </button>
      </div>
      <details class="flow-settings">
        <summary>流水显示</summary>
        <label v-for="n in flowNames" class="check"
          ><input type="checkbox" :checked="hiddenFlow !== n" @change="toggleFlow(n)" />{{ n }}</label
        >
      </details>
    </div>
    <section v-if="section === '本地资金流水'" class="panel stack">
      <small
        >本地消费按分支结算，远程消费按整个账户汇总。两者用于对照，不重复扣款。</small
      >
      <StatementDate
        :key="walletId"
        v-model="period"
        :provider="walletId"
        :remote="false"
      />
      <!-- @vue-generic {Movement} -->
      <StatementList
        :provider="walletId"
        :day="period"
        :remote="false"
        :label="section"
        v-slot="{ row: m }"
      >
        <div class="spread wrap movement" :key="m.id">
          <div>
            <small>{{ m.at ? date(m.at, true) : m.day }}</small
            ><b>{{ label(m) }}</b> {{ m.note
            }}<small v-if="m.before != null"
              >{{ money(m.before, provider.currency) }} → {{ money(m.after, provider.currency) }}
              {{
                m.balanceDelta !== null ? ' · 本地余额变动 ' + money(m.balanceDelta, provider.currency) : ''
              }}</small
            >
          </div>
          <div class="row wrap">
            <span
              >{{ money(m.amount, provider.currency) }}
              <small v-if="m.unit"
                >支付 {{ money(m.paid ?? m.credit, m.unit) }} {{ m.paid == null ? '（默认）' : '' }}</small
              ><small v-else-if="m.id.startsWith('remote:') && +m.credit > 0">实付未知</small></span
            >
            <template v-if="provider.state === 'active'"
              ><button v-if="m.kind === '入账'" @click="edits?.modify(m)">更正与校准</button
              ><button v-else-if="m.id.startsWith('remote:')" @click="classify(m.id)">更正与校准</button></template
            >
          </div>
        </div>
      </StatementList>
    </section>
    <WalletDiary v-if="section === '日记账本'" :provider="provider" />
    <div class="row" v-if="section === '本地消费校准' && provider.state === 'active'">
      <button @click="edits?.chooseReceipt()">调整充值与赠送</button>
    </div>
    <Remote
      v-if="remoteId || !['本地资金流水', '日记账本'].includes(section)"
      :key="provider.id + section"
      :account="account"
      :mode="section"
      :edit-id="remoteId"
      @close="closeRemote"
    />
    <WalletEdits ref="edits" :account="account" :section="section" @reset="section=panes[0]" @classify="classify"/>
  </template>
</template>
<style scoped>
.wallet-summary .metrics {
  grid-template-columns: repeat(3, minmax(0, 1fr));
  padding: 0;
  border: 0;
}
.wallet-summary .metrics > div {
  border: 1px solid var(--line);
  border-radius: 12px;
  padding: 14px;
  background: var(--bg);
  font-variant-numeric: tabular-nums;
}
.wallet-summary .metrics b {
  font-size: clamp(16px, 1.55vw, 21px);
  margin: 6px 0;
}
.history-edit {
  float: right;
  font-size: 12px;
  padding: 0;
}
.flow-settings {
  font-size: 13px;
  cursor: pointer;
}
.flow-settings label {
  padding: 6px;
}
</style>
