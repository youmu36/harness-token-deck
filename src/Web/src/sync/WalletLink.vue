<script setup lang="ts">
import { ref, computed, watch, onUnmounted } from 'vue'
import Sheet from '../Sheet.vue'
import { call, cloudRevision, date, error, hidden, money, refresh, toast, uid, vendor } from '../store'
import { useRead } from '../useRead'
import { modeName, type CloudWallet, type Link, type Status } from './cloud'
type Preview = {
  previewId: string
  link: Link
  days: number
  first: string | null
  last: string | null
  opening: string
  pastCredit: string
  pastSpent: string
  creditPending: boolean
  spendPending: boolean
  replica: boolean
  existing: boolean
  matched: boolean
  replacing: boolean
}
const props = defineProps<{ provider: string; restore: string; status: Status }>()
const emit = defineEmits<{ close: [] }>()
const { data, read, loading } = useRead<CloudWallet[]>('syncWallets')
const selected = ref(props.restore), alias = ref(''), replica = ref(false), agreed = ref(false), saving = ref(false)
const wallets = computed(() => data.value?.filter(w => !props.status.links.some(l => l.walletId === w.walletId)) ?? [])
const cloud = computed(() => wallets.value.find(w => w.walletId === selected.value))
const preview = ref<Preview>()
let commandId = ''
watch([cloudRevision, hidden], () => {
  if (!hidden.value) void read({ provider: props.provider })
}, { immediate: true })
watch(cloud, () => {
  if (preview.value) return
  alias.value = cloud.value?.alias ?? ''
  replica.value = false
})
function discard() {
  if (preview.value) void call('discardSyncPreview', { previewId: preview.value.previewId })
  preview.value = undefined
}
onUnmounted(discard)
async function submit() {
  if (saving.value || !alias.value || props.status.busy) return
  saving.value = true
  error.value = ''
  try {
    if (!preview.value) {
      const args = { provider: props.provider, walletId: selected.value || null, alias: alias.value, replica: replica.value }
      preview.value = props.restore
        ? await call<Preview>('syncPreviewRestore',{walletId:props.restore,name:alias.value})
        : await call<Preview>('syncPreviewLink', args)
      commandId = uid()
      agreed.value = false
    } else if (agreed.value) {
      await call('syncConfirmLink', { previewId: preview.value.previewId, commandId })
      const existing = preview.value.existing
      preview.value = undefined
      cloudRevision.value++
      emit('close')
      toast(existing ? '已关联并恢复云端钱包历史' : '已关联，点「立即同步」创建云端备份')
      await refresh()
    }
  } finally { saving.value = false }
}
</script>
<template>
  <Sheet :title="preview ? '确认共享范围' : '选择云钱包'" :locked="saving" @close="emit('close')">
    <form class="stack" @submit.prevent="submit">
      <small v-if="!restore">本机 · {{ vendor(provider)?.provider.name }} · {{ vendor(provider)?.provider.currency }}</small>
      <template v-if="!preview && restore">
        <b>{{cloud?.alias}} · {{cloud?.unit}} · {{restore.slice(0,6)}}</b>
        <label>新建本机供应商<input v-model.trim="alias" maxlength="48" required /></label>
        <small>确认后新建本机钱包并拉取云端历史。本地钱包可继续记账，远程钱包创建只读副本。</small>
      </template>
      <template v-else-if="!preview">
        <label>关联方式<select v-model="selected" :disabled="loading">
          <option value="">新建云钱包备份</option>
          <option v-for="w in wallets" :key="w.walletId" :value="w.walletId">{{ w.matched ? '账户匹配 · ' : '' }}{{ w.alias }} · {{ modeName(w) }} · {{ w.unit }} · {{ w.walletId.slice(0,6) }}</option>
        </select></label>
        <small>{{ wallets.length ? '在另一台电脑已开启同步时，请核对别名及编号后选择同一个钱包。' : '还没有可关联的云钱包。其他电脑已发布时，请先返回云同步并立即同步。' }}</small>
        <label>共享别名<input v-model.trim="alias" maxlength="48" placeholder="在另一台电脑上识别此钱包" required /></label>
        <label v-if="cloud?.mode === 'remote'" class="check">
          <input type="checkbox" v-model="replica" />本机没有该账户的授权，用空白钱包建立只读副本
        </label>
        <small>{{ cloud?.matched ? '站点和账户 ID 一致，请再次核对资金期间。' : '相似的名称、网站和余额不能证明是同一账户，请自行核对。' }}</small>
      </template>
      <template v-else>
        <div class="review stack totals">
          <strong>{{ preview.link.alias }} · {{ modeName(preview.link) }} · {{ preview.link.unit }} · {{ preview.link.walletId.slice(0,6) }}</strong>
          <small>{{ preview.existing ? '关联现有钱包，共同期初和历史只取一次' : '建立独立钱包' }} · UTC {{ preview.link.offset >= 0 ? '+' : '' }}{{ preview.link.offset / 60 }}</small>
          <small v-if="preview.link.mode === 'remote' && preview.link.cutoff != null">
            云钱包开账于 {{ date(preview.link.cutoff,true) }}。只合并此后可核实的资金变化，本机原有用量按账务日保留。
          </small>
          <div class="fields">
            <div v-if="preview.link.mode === 'local'"><small>共同期初</small><strong>{{ money(preview.opening, preview.link.unit) }}</strong></div>
            <div><small>历史充值</small><strong>{{ preview.creditPending ? '待补' : money(preview.pastCredit, preview.link.unit) }}</strong></div>
            <div><small>历史消费</small><strong>{{ preview.spendPending ? '待补' : money(preview.pastSpent, preview.link.unit) }}</strong></div>
          </div>
        </div>
        <small v-if="restore">新建本机供应商 · {{alias}}</small>
        <span v-else>{{ preview.days }} 个账务日{{ preview.first ? ' · ' + preview.first + ' 至 ' + preview.last : '' }} · {{ status.identity?.settings.models ? '包含模型名' : '不含模型名' }}</span>
        <small>本地钱包备份包含当前期间的逐笔充值和校准、按日汇总的消费。远程钱包按日核对。日用量随钱包共享，不上传备注、密钥或会话。{{ status.identity?.settings.matchAccounts && preview.link.mode==='remote' ? '已允许共享已验证的站点和账户 ID。' : '不传站点和账户 ID。' }}请勿重复登记同一笔充值或导入另一台电脑已经扣款的日志。</small>
        <small v-if="preview.existing && !restore && preview.link.mode==='local'" class="warning">共同期初、历史充值和历史消费以云端为准。本机原有的当期收支会参与合并。</small>
        <small v-if="preview.existing && !preview.replica && preview.link.mode==='remote'">已确认的共同历史保留。待补项目会在日账下载完整后，按本机已核对的历史扣除重叠金额补齐。余额采用最新站点读数。</small>
        <small v-if="preview.replacing" class="warning">这会替换本机上次导入的其他设备收支。只有本机原始收支会加入新备份。若要保留原合计，请返回并选择原云钱包。</small>
        <small v-if="preview.replica" class="warning">确认后本机进入远程只读期间，只贡献用量与估算，不会登录供应商。</small>
        <label class="check"><input type="checkbox" v-model="agreed" required />我已核对账户、币种和重复日志范围</label>
      </template>
      <div class="spread">
        <button type="button" :disabled="saving" @click="preview ? discard() : emit('close')">{{ preview ? '上一步' : '取消' }}</button>
        <button class="primary" :disabled="saving || loading || !alias || status.busy || (!!preview && !agreed)">
          {{ saving && preview?.existing ? '正在核对并恢复…' : preview ? '确认开启同步' : '预览关联' }}
        </button>
      </div>
    </form>
  </Sheet>
</template>
<style scoped>
.totals strong {font-size: 16px; overflow-wrap: anywhere}
.totals .fields {display:flex;flex-direction:column;gap:8px}
.totals .fields div {display:flex;flex-wrap:wrap;align-items:baseline;justify-content:space-between;gap:6px}
</style>
