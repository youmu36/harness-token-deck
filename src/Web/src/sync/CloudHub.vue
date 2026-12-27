<script setup lang="ts">
import { computed, defineAsyncComponent, ref, watch } from 'vue'
import { ask } from '../confirm'
import { wallets } from '../store'
import SyncRun from './SyncRun.vue'
import { useCloud, modeName, type Link } from './cloud'

const WalletLink = defineAsyncComponent(() => import('./WalletLink.vue'))
const CloudSettings = defineAsyncComponent(() => import('./CloudSettings.vue'))
const DeviceReport = defineAsyncComponent(() => import('./DeviceReport.vue'))
const ConflictReview = defineAsyncComponent(() => import('./ConflictReview.vue'))
const DevicePolicy = defineAsyncComponent(() => import('./DevicePolicy.vue'))
const { status, loading, busy, saving, command, reload } = useCloud(true)
const mode = ref<'settings' | 'device' | 'conflict'>()
const report = ref(false)
const linking = ref('')
const rows = computed(() => wallets.value.map(w => ({
  ...w.provider, link: status.value?.links.find(l => l.provider === w.provider.id)
})).filter(w => w.state === 'active' || w.link).sort((a,b) => Number(!!b.link) - Number(!!a.link)))
watch(() => status.value?.identity?.space, () => { report.value = false; linking.value = '' })
async function disable(link: Link) {
  if (await ask('本机将停止共享「' + link.alias + '」。下次同步撤下当前索引中的关联，已发布的历史文件仍然保留。', '关闭钱包同步', '关闭同步'))
    await command('syncDisable', { provider: link.provider, walletId: link.walletId }, '本机已关闭此钱包的同步')
}
</script>
<template>
  <section class="panel stack">
    <div class="spread wrap">
      <h2>OneDrive</h2>
      <div class="row wrap">
        <button v-if="status?.devices.length" @click="mode='device'">管理设备</button>
        <button v-if="status?.conflicts.length" class="warning" @click="mode='conflict'">处理冲突（{{ status.conflicts.length }}）</button>
        <button v-if="status" :class="{primary: !status.connected}" @click="mode='settings'">{{ status.connected ? '管理同步' : '连接 OneDrive' }}</button>
        <button v-else-if="!loading" @click="reload">重新读取</button>
      </div>
    </div>
    <p v-if="!status">{{ loading ? '正在读取连接状态…' : '无法读取连接状态' }}</p>
    <SyncRun v-else-if="status.identity" :status="status" :disabled="saving" @run="command('syncStart')" @stop="id => command('syncCancel', { jobId: id })" />
    <template v-else>
      <p>将多台电脑的用量、费用和钱包收支按日合并。连接后先查找云钱包，再逐个确认共享范围。</p>
      <small>本机账目默认不共享。会话、逐笔流水和登录凭据留在各自设备上。</small>
    </template>
  </section>
  <template v-if="status?.identity">
    <div class="tabs">
      <button :class="{active:!report}" @click="report=false">钱包管理</button>
      <button :class="{active:report}" @click="report=true">设备汇总</button>
    </div>
    <DeviceReport v-if="report" />
    <section v-else class="panel stack">
      <div class="spread wrap"><h2>已共享 {{ status.links.length }} 个钱包</h2><small>{{ status.devices.length }} 台其他设备</small></div>
      <small v-if="!rows.length">请先在「供应商与钱包」创建本机钱包。</small>
      <small v-else>首次共享可新建云钱包，其他设备请选择同一个云钱包。变更在下次同步时发布。</small>
      <div v-for="w in rows" :key="w.id" class="spread wrap sync-wallet">
        <div><b>{{ w.name }} · {{ w.currency }}</b>
          <small v-if="w.link">{{ modeName(w.link) }} → {{ w.link.alias }} · {{ w.link.walletId.slice(0,6) }}</small>
          <small v-else>仅本机</small>
        </div>
        <button v-if="w.link" :disabled="busy" @click="disable(w.link)">关闭钱包同步</button>
        <button v-else :disabled="busy" @click="linking=w.id">开启钱包同步</button>
      </div>
    </section>
    <WalletLink v-if="linking" :provider="linking" :status="status" @close="linking=''" />
    <ConflictReview v-if="mode==='conflict'" :status="status" :busy="busy" @close="mode=undefined" @resolve="args => command('syncResolve',args)" />
    <DevicePolicy v-if="mode==='device'" :status="status" :busy="busy" @close="mode=undefined" @apply="(method,args) => command(method,args)" />
  </template>
  <CloudSettings v-if="mode==='settings'" @close="mode=undefined" />
</template>
<style scoped>
.sync-wallet{padding-top:14px;border-top:1px solid var(--line);overflow-wrap:anywhere}
.sync-wallet>div{min-width:0;flex:1 1 200px}
.sync-wallet small{margin-top:5px}
</style>
