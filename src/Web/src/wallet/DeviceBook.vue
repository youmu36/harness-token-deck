<script setup lang="ts">
import { money, type Wallet } from '../store'
defineProps<{ account: Wallet }>()
</script>
<template>
  <section class="stack">
    <h2>本机钱包</h2>
    <div class="metrics">
      <div>
        <small>本机消费</small>
        <b>{{ money(account.local.spend, account.provider.currency) }}</b>
        <small class="pending-money">待处理 {{ money(account.pendingSpend, account.provider.currency) }}</small>
      </div>
      <div>
        <small>本机充值</small>
        <b>{{ money(account.local.credit, account.provider.currency) }}</b>
        <small class="pending-money">待核对 {{ money(account.pendingReceipt, account.provider.currency) }}</small>
      </div>
    </div>
  </section>
</template>
<style scoped>
.metrics{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));padding:0;border:0}
.metrics>div{border:1px solid var(--line);border-radius:12px;padding:14px;background:var(--bg);font-variant-numeric:tabular-nums}
.metrics b{font-size:clamp(16px,1.55vw,21px);margin:6px 0;overflow-wrap:anywhere}
</style>
