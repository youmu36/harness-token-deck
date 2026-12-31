<script setup lang="ts">
import { ref, computed, watch, onUnmounted } from 'vue'
import Sheet from '../Sheet.vue'
import { call, cloudRevision, date, error, hidden, money, refresh, toast, uid, vendor } from '../store'
import { useRead } from '../useRead'
import { modeName, type CloudWallet, type Link, type Status } from './cloud'
type Preview = {
  previewId: string
  initial?: { credit:string; spend:string }
  local:{credit:string;spend:string}
  supplier?:CloudWallet["totals"]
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
const subscribe=ref(true)
const opening=ref({mode:'zero',credit:'',spend:''})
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
      const args = { provider: props.provider, walletId: selected.value || null, alias: alias.value, replica: replica.value,
        opening: {mode:opening.value.mode,credit:opening.value.mode==='manual'?opening.value.credit:'0',spend:opening.value.mode==='manual'?opening.value.spend:'0'} }
      preview.value = props.restore
        ? await call<Preview>('syncPreviewRestore',{walletId:props.restore,name:alias.value})
        : await call<Preview>('syncPreviewLink', args)
      commandId = uid()
      agreed.value = false
    } else if (agreed.value) {
      await call('syncConfirmLink', { previewId: preview.value.previewId, commandId, subscribe:subscribe.value })
      const existing = preview.value.existing
      preview.value = undefined
      cloudRevision.value++
      emit('close')
      toast(existing ? '已恢复云端钱包快照' : '已关联，请在「管理供应商钱包」中合并本机收支')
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
          <option value="">新建云端供应商钱包</option>
          <option v-for="w in wallets" :key="w.walletId" :value="w.walletId">{{ w.matched ? '账户匹配 · ' : '' }}{{ w.alias }} · {{ w.split?'V6':'旧版' }} · {{ modeName(w) }} · {{ w.unit }} · {{ w.walletId.slice(0,6) }}</option>
        </select></label>
        <small>{{ wallets.length ? '在另一台电脑已开启同步时，请核对别名及编号后选择同一个钱包。' : '还没有可关联的云钱包。其他电脑已发布时，请先返回云同步并预览合并。' }}</small>
        <template v-if="!selected">
          <label>云端开账方式<select v-model="opening.mode">
            <option value="zero">从零开始</option><option value="manual">手动填写期初金额</option>

          </select></label>
          <div v-if="opening.mode==='manual'" class="fields">
            <label>期初充值<input v-model.trim="opening.credit" required inputmode="decimal" pattern="[0-9]+(\.[0-9]+)?" /></label>
            <label>期初消费<input v-model.trim="opening.spend" required inputmode="decimal" pattern="[0-9]+(\.[0-9]+)?" /></label>
          </div>
          <small>开账前的本机流水留在本地。其他设备加入时沿用这个钱包的期初金额。</small>
        </template>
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
          <small v-if="!preview.link.modern && preview.link.mode === 'remote' && preview.link.cutoff != null">
            云钱包开账于 {{ date(preview.link.cutoff,true) }}。只合并此后可核实的资金变化，本机原有用量按账务日保留。
          </small>
          <div class="fields">
            <div>本机充值 {{money(preview.local.credit,preview.link.unit)}} · 本机消费 {{money(preview.local.spend,preview.link.unit)}}</div>
            <div v-if="preview.supplier">历史消费 {{money(preview.supplier.spend.value,preview.link.unit)}} · 历史充值 {{money(preview.supplier.credit.value,preview.link.unit)}}</div>
            <div v-if="preview.link.mode==='local' && !preview.link.modern">旧版共同期初 {{ money(preview.opening,preview.link.unit) }}</div>
          </div>
        </div>
        <small v-if="restore">新建本机供应商 · {{alias}}</small>
        <div v-if="preview.initial" class="review">云端初始总额 · 充值 {{money(preview.initial.credit,preview.link.unit)}} · 消费 {{money(preview.initial.spend,preview.link.unit)}}</div>
        <small v-if="preview.link.split">充值、消费和站点余额分别同步。共享订单编号、收支时间、金额、核对结果、请求摘要和设备别名。不会上传会话内容或登录凭据。只计入关联后的新收支。</small>
        <small v-else-if="preview.link.modern">{{preview.existing?'已有本机金额不重复加入，只交换后续变动。':'本机两项金额将作为初始总额。'}}按账务日汇总消费和充值，不上传逐笔流水、报价、订单或登录资料。</small>
        <small v-else>旧版备份包含日用量和收支记录。已有本机账目请先核对重复范围。</small>
        <small v-if="status.identity?.settings.matchAccounts">已授权共享已核实的站点、协议和账号 ID。</small>
        <label v-if="restore">恢复方式<select v-model="subscribe"><option :value="false">恢复到本机 · 未订阅</option><option :value="true">恢复并允许双向同步</option></select></label>
        <label class="check"><input type="checkbox" v-model="agreed" required />我已核对账户、币种和重复日志范围</label>
      </template>
      <div class="spread">
        <button type="button" :disabled="saving" @click="preview ? discard() : emit('close')">{{ preview ? '上一步' : '取消' }}</button>
        <button class="primary" :disabled="saving || loading || !alias || status.busy || (!!preview && !agreed)">
          {{ saving && preview?.existing ? '正在核对并恢复…' : preview ? (subscribe?'确认开启同步':'仅恢复到本机') : '预览关联' }}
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
