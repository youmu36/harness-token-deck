<script lang="ts">
import { ref, reactive, computed, watch } from 'vue'
import {
  financeReady,
  tab,
  walletId,
  accounts,
  selectedAccount,
  selectedSupplier,
  overview,
  uid,
  money,
  save,
  loginState,
  type OverviewRow
} from './store'
const creating = ref(false),
  opening = reactive({ id: uid(), name: '', currency: 'USD', credit: '0', spent: '0', amount: '' })
</script>
<script setup lang="ts">
import { defineAsyncComponent } from 'vue'
import Icon from './Icon.vue'
import Sheet from './Sheet.vue'
const Supplier = defineAsyncComponent(() => import('./Supplier.vue'))
const WalletDetail = defineAsyncComponent(() => import('./WalletDetail.vue'))
const list = ref('active')
watch(tab, () => {
  list.value = 'active'
})
const account = selectedAccount,
  provider = computed(() => account.value!.provider)
const filtered = computed(() =>
  accounts.value.filter((x): x is OverviewRow => !('smallCount' in x.available) && x.provider.state === list.value)
)
async function create() {
  const x = opening
  if (
    await save(
      'create',
      {
        provider: { id: x.id, name: x.name, currency: x.currency },
        opening: x.amount === '' ? null : x.amount,
        credit: x.credit,
        spent: x.spent
      },
      '供应商与主钱包已开立'
    )
  ) {
    creating.value = false
    walletId.value = x.id
    Object.assign(x, { id: uid(), name: '', amount: '', credit: '0', spent: '0' })
  }
}
</script>
<template>
  <p v-if="!financeReady">正在读取账户…</p>
  <template v-else-if="!account">
    <div class="spread wrap">
      <h2>{{ tab === '供应商' ? '本地供应商' : '钱包总览' }}</h2>
      <div class="row wrap">
        <select v-if="accounts.some((x) => x.provider.state !== 'active')" v-model="list" aria-label="显示范围">
          <option value="active">使用中</option>
          <option value="archived">已归档</option>
          <option value="deleted" v-if="tab === '钱包'">已删除 · 历史账目</option>
        </select>
        <button class="primary" v-if="tab === '供应商' || !accounts.length" @click="creating = true">
          <Icon name="plus" />创建供应商
        </button>
      </div>
    </div>
    <Sheet v-if="creating" title="创建供应商" @close="creating = false"
      ><form class="stack" @submit.prevent="create">
        <div class="fields">
          <label>供应商名称<input v-model.trim="opening.name" required /></label
          ><label
            >账户币种<select v-model="opening.currency">
              <option>USD</option>
              <option>CNY</option>
            </select></label
          ><label
            >历史充值<input
              inputmode="decimal"
              pattern="[0-9]*\.?[0-9]+"
              v-model="opening.credit"
              required /></label
          ><label
            >历史消费<input inputmode="decimal" pattern="[0-9]*\.?[0-9]+" v-model="opening.spent" required /></label
          ><label
            >当前余额<input inputmode="decimal" placeholder="历史充值减历史消费" v-model="opening.amount"
          /></label>
        </div>
        <button class="primary">创建并开账</button>
      </form></Sheet
    >
    <template v-if="tab === '钱包' && list === 'active'">
      <section class="panel fields" v-for="b in overview" :key="b.currency">
        <div v-for="(v, k) in { 可用余额: b.balance, 今日消费: b.day, 本月消费: b.month, 本月实际支付: b.paid }">
          <small
            >{{ k }} · {{ b.currency }}
            {{ k === '今日消费' ? b.daySource : k === '本月消费' ? b.monthSource : '' }}</small
          >
          <h2>{{ money(v, b.currency) }}</h2>
        </div>
        <small v-if="b.monthMissing"
          >今日 {{ b.dayMissing }} 笔、本月 {{ b.monthMissing }} 笔未计价，仅列已知小计</small
        >
      </section>
    </template>
    <div v-if="filtered.length" class="grid">
      <button
        class="card account stack"
        v-for="a in filtered"
        :key="a.provider.id"
        @click="walletId = a.provider.id"
      >
        <div class="spread">
          <h2>{{ a.provider.name }}</h2>
          <Icon name="arrow" />
        </div>
        <strong>{{ money(a.available.amount, a.provider.currency) }}</strong>
        <small
          >{{ a.available.source }} · {{ a.provider.currency }}
          {{ a.wallet.missing ? '· 存在未计价用量' : '' }}</small
        >
        <span v-if="'groupCount' in a"
          >{{ a.groupCount }} 个价格组 ·
          {{ a.available.remote?.state || (a.available.webSite ? '已连接网页倍率' : '未连接') }}</span
        >
        <span v-else
          >今日 {{ money(a.today.amount, a.provider.currency) }} · 本月
          {{ money(a.thisMonth.amount, a.provider.currency)
          }}<small>{{ a.today.source }} / {{ a.thisMonth.source }}</small></span
        >
        <small v-if="tab === '供应商' && loginState.busy && loginState.provider === a.provider.id" role="status">{{
          loginState.text
        }}</small>
        <span class="warning" v-if="a.available.pending">{{ a.available.pending }} 笔待核对</span>
      </button>
    </div>
    <div v-else class="empty panel">
      {{ accounts.length ? '此范围内没有账户' : '暂无供应商，创建后将同步开立本地主钱包。' }}
    </div>
  </template>
  <template v-else>
    <div class="spread wrap">
      <button class="link" @click="walletId = ''">← 返回总览</button>
      <h2>{{ provider.name }} · {{ provider.currency }}</h2>
      <button v-if="provider.state !== 'deleted'" @click="tab = tab === '钱包' ? '供应商' : '钱包'">
        {{ tab === '钱包' ? '配置供应商' : '查看钱包' }}
      </button>
    </div>
    <Supplier v-if="selectedSupplier" :key="provider.id" :account="selectedSupplier" />
    <WalletDetail v-else :key="provider.id" />
  </template>
</template>
