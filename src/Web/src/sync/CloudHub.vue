<script setup lang="ts">
import { computed, defineAsyncComponent, ref, watch } from 'vue'
import { ask } from '../confirm'
import { call, money, cloudRevision, hidden, wallets } from '../store'
import { useRead } from '../useRead'
import SyncRun from './SyncRun.vue'
import { useCloud, modeName, type CloudWallet, type Link } from './cloud'

const CloudMaintenance=defineAsyncComponent(()=>import('./CloudMaintenance.vue'))
const maintenance=ref(false)
const SupplierBook=defineAsyncComponent(()=>import('./SupplierBook.vue'))
const managing=ref<CloudWallet>()
const PricingTransfer = defineAsyncComponent(() => import('./PricingTransfer.vue'))
const WalletLink = defineAsyncComponent(() => import('./WalletLink.vue'))
const CloudSettings = defineAsyncComponent(() => import('./CloudSettings.vue'))
const ConflictReview = defineAsyncComponent(() => import('./ConflictReview.vue'))
const DevicePolicy = defineAsyncComponent(() => import('./DevicePolicy.vue'))
const { status, loading, busy, saving, command, reload } = useCloud(true)
const mode = ref<'settings' | 'device' | 'conflict'>()
const section = ref('钱包管理')
const restoring = ref('')
const backups = useRead<CloudWallet[]>('syncWallets')
const available = computed(() => backups.data.value?.filter(w => !status.value?.links.some(l => l.walletId===w.walletId)) ?? [])
watch([section,cloudRevision,hidden,()=>status.value?.identity?.space],()=>{
  if (section.value!=='钱包管理' || hidden.value || !status.value?.identity) return backups.cancel()
  void backups.read({provider:''})
},{immediate:true})
const linking = ref('')
const rows = computed(() => wallets.value.map(w => {
  const link = status.value?.links.find(l => l.provider === w.provider.id)
  const totals = link?.modern ? backups.data.value?.find(b => b.walletId === link.walletId)?.totals : undefined
  return { ...w.provider, link, totals }
}).filter(w => w.state === 'active' || w.link).sort((a,b) => Number(!!b.link) - Number(!!a.link)))
watch(() => status.value?.identity?.space, () => { section.value = '钱包管理'; restoring.value = linking.value = ''; managing.value = undefined })
async function migrate(link:Link){
  const data=await call<{revision:number;wallet:{totalCredit:string;totalSpent:string};creditPending:boolean;spendPending:boolean}>('walletSnapshot',{providerId:link.provider})
  const amounts='历史消费 '+money(data.wallet.totalSpent,link.unit)+'，历史充值 '+money(data.wallet.totalCredit,link.unit)+'。'
  const detail=amounts+(data.creditPending||data.spendPending?'旧账有未核对项目。':'')+
    '旧版备份需迁移至独立钱包，才能查看云端日流水和校准历史金额。迁移保留原账，请先确认其他设备已升级。'
  if(await ask(detail,'供应商钱包 · '+link.alias,'确认迁移') &&
    await command('syncMigrate',{provider:link.provider,walletId:link.walletId,revision:data.revision}))
    managing.value={...link,modern:true}
}
async function disable(link: Link) {
  const keepBackup = link.mode==='local' && link.backup
  const detail = link.modern ? '保留本机收支和云端已发布的历史金额与日流水。' : keepBackup ? '云端保留上次完成的备份，其他设备仍可恢复。本机未上传的更改不会写入备份。' : '下次同步撤下当前索引中的关联，历史文件仍保留。'
  if (await ask('本机将停止共享「' + link.alias + '」。'+detail, '关闭钱包同步', '关闭同步'))
    await command('syncDisable', { provider: link.provider, walletId: link.walletId, keepBackup }, '本机已关闭此钱包的同步')
}
</script>
<template>
  <section class="panel stack">
    <div class="spread wrap">
      <h2>OneDrive</h2>
      <div class="row wrap">
        <button v-if="status?.identity" :disabled="busy" @click="maintenance=true">管理云端数据</button>
        <button v-if="status?.devices.length" @click="mode='device'">管理设备</button>
        <button v-if="status?.conflicts.length" class="warning" @click="mode='conflict'">处理冲突（{{ status.conflicts.length }}）</button>
        <button v-if="status" :class="{primary: !status.connected}" @click="mode='settings'">{{ status.connected ? '管理同步' : '连接 OneDrive' }}</button>
        <button v-else-if="!loading" @click="reload">重新读取</button>
      </div>
    </div>
    <p v-if="!status">{{ loading ? '正在读取连接状态…' : '无法读取连接状态' }}</p>
    <SyncRun v-else-if="status.identity" :status="status" :disabled="saving" @run="args=>command('syncStart',args)" @stop="id => command('syncCancel', { jobId: id })" />
    <template v-else>
      <p>在多台电脑间合并钱包收支、按日对照用量，或从另一台设备导入模型和价格组。</p>
      <small>首次连接只拉取。上传范围由本机选择，密钥、登录凭据和会话留在各自设备上。</small>
    </template>
  </section>
  <template v-if="status?.identity">
    <div class="tabs">
      <button v-for="s in ['钱包管理','计价设置']" :key="s" :class="{active:section===s}" @click="section=s">{{s}}</button>
    </div>
    <PricingTransfer v-if="section==='计价设置'" :status="status" @settings="mode='settings'" />
    <section v-else class="panel stack">
      <div class="spread wrap"><h2>已共享 {{ status.links.length }} 个钱包</h2><small>{{ status.devices.length }} 台其他设备</small></div>
      <template v-if="available.length">
        <h2>可恢复的云钱包</h2>
        <div v-for="backup in available" :key="backup.walletId" class="spread wrap review">
          <div><b>{{backup.alias}} · {{backup.unit}}</b><small>{{modeName(backup)}} · {{backup.walletId.slice(0,6)}}</small></div>
          <small v-if="backup.totals">历史消费 {{money(backup.totals.spend.value,backup.unit)}} · 历史充值 {{money(backup.totals.credit.value,backup.unit)}}</small>
          <button v-if="backup.modern" :disabled="busy" @click="managing=backup">管理供应商钱包</button>
          <button :disabled="busy" @click="restoring=backup.walletId">从备份创建钱包</button>
        </div>
        <small>本机已有对应供应商时，请在下方开启钱包同步，选择同一个云钱包。</small>
      </template>
      <small v-if="!rows.length && !available.length">请先在「供应商与钱包」创建本机钱包。</small>
      <small v-else>打开「管理供应商钱包」查看每日收支，或校准云端历史消费和历史充值。</small>
      <div v-for="w in rows" :key="w.id" class="spread wrap sync-wallet">
        <div><b>{{ w.name }} · {{ w.currency }}</b>
          <small v-if="w.link">{{ modeName(w.link) }} → {{ w.link.alias }} · {{ w.link.split?'V6':'旧版' }} · {{ w.link.walletId.slice(0,6) }}{{ !w.link.backup && w.link.mode==='local' ? ' · 旧版日汇总' : '' }}</small>
          <small v-else>仅本机</small>
          <small v-if="w.totals">历史消费 {{money(w.totals.spend.value,w.currency)}} · 历史充值 {{money(w.totals.credit.value,w.currency)}}</small>
          <small v-else-if="w.link?.modern && !backups.loading.value">等待首次合并</small>
        </div>
        <button v-if="w.link" :disabled="busy" @click="w.link.modern ? managing=w.link : migrate(w.link)">管理供应商钱包</button>
        <button v-if="w.link" :disabled="busy" @click="disable(w.link)">关闭钱包同步</button>
        <button v-else :disabled="busy" @click="linking=w.id">开启钱包同步</button>
      </div>
    </section>
    <CloudMaintenance v-if="maintenance" @close="maintenance=false"/>
    <SupplierBook v-if="managing" :wallet="managing" @close="managing=undefined"/>
    <WalletLink v-if="linking || restoring" :provider="linking" :restore="restoring" :status="status" @close="linking=restoring=''" />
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
