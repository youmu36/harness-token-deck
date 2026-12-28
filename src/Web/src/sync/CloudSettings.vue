<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { ask } from '../confirm'
import Sheet from '../Sheet.vue'
import { useCloud, type CloudSettings } from './cloud'

const emit = defineEmits<{ close: [] }>()
const { status, loading, busy, saving, command } = useCloud(true)
const settings = ref<CloudSettings>({
  alias: '', transport: 'folder', environment: 'test', dailyUsage: false, reportGroups: false, pricing: false, models: false, unassigned: false, matchAccounts: false,
  startup: false, periodic: false, intervalHours: 8, remind: false
})
const scope = computed(() => status.value?.identity?.space)
const supported = computed(() => settings.value.transport === 'folder' ? status.value?.folder : status.value?.registered)
let initialized = false
watch(status, (value, previous) => {
  if (!value) return
  if (value.identity && previous?.identity?.space !== value.identity.space) settings.value = { ...value.identity.settings }
  if (!value.identity && (!initialized || previous?.connected)) {
    settings.value.transport = value.folder || !value.registered ? 'folder' : 'graph'
    settings.value.intervalHours = 8
    settings.value.reportGroups = settings.value.dailyUsage = settings.value.pricing = settings.value.matchAccounts = settings.value.models = settings.value.unassigned = settings.value.startup = settings.value.periodic = settings.value.remind = false
  }
  initialized = true
})
async function submit() {
  if (!settings.value.alias || busy.value) return
  if (scope.value) {
    if (await command('syncSettings', settings.value, '同步偏好已保存')) emit('close')
  } else if (supported.value) {
    const { alias, environment, transport } = settings.value
    if (await command('syncConnect', { alias, environment, transport })) {
      await command('syncStart', { pullOnly: true })
      emit('close')
    }
  }
}
async function disconnect() {
  if (!await ask('停止本机同步，关闭所有钱包关联并移除本机微软授权缓存。本地账目和已写入的云端历史保留。', '断开 OneDrive', '断开连接')) return
  if (await command('syncDisconnect', {}, '已断开 OneDrive')) emit('close')
}
</script>
<template>
  <Sheet title="OneDrive 云同步" :locked="saving" @close="emit('close')">
    <p v-if="!status">{{ loading ? '正在检查可用的连接方式…' : '无法读取连接状态' }}</p>
    <template v-else>
      <form class="stack" @submit.prevent="submit">
        <div class="fields">
          <label>这台设备的别名<input v-model.trim="settings.alias" maxlength="48" placeholder="例如 办公电脑" required /></label>
          <template v-if="!status.connected">
            <label>同步方式<select v-model="settings.transport">
              <option value="folder">OneDrive 个人客户端目录</option>
              <option value="graph">微软个人账户 · Graph</option>
            </select></label>
            <label>数据空间<select v-model="settings.environment">
              <option value="test">测试空间</option><option value="production">正式空间</option>
            </select></label>
          </template>
        </div>
        <template v-if="!status.connected">
          <small v-if="!supported" class="warning">{{ settings.transport === 'folder' ? '未找到个人目录，请先登录本机 OneDrive 个人账户。' : '当前未配置微软桌面应用的公开客户端 ID，暂无法使用 Graph。' }}</small>
          <small v-else-if="settings.transport === 'folder'">通过本机个人目录交换文件，客户端负责上传和下载。两台电脑请选择相同的账户、方式和空间。</small>
          <small v-else>将打开系统浏览器，仅申请读写本应用的 OneDrive 文件夹。两台电脑需选择相同的账户、方式和空间。</small>
          <div class="review">连接后先读取可用的云钱包。每个钱包都需要单独确认，默认不上传本机账目。</div>
        </template>
        <template v-else>
          <h2>本机上传范围</h2>
          <label class="check"><input type="checkbox" v-model="settings.dailyUsage" />所有供应商的日用量与估算成本，包括未绑定云钱包的供应商</label>
          <div class="row wrap">
            <label class="check"><input type="checkbox" v-model="settings.models" />按模型拆分并共享模型名</label>
            <label class="check"><input type="checkbox" v-model="settings.unassigned" />未归属供应商的用量和估算</label>
          </div>
          <label v-if="settings.dailyUsage" class="check"><input type="checkbox" v-model="settings.reportGroups" />日用量按供应商和价格组拆分并共享名称</label>
          <small>独立日用量压缩后上传，包含分币种费用、已计价 Token 和每日速度。小时、会话和分支明细留在本机。</small>
          <label class="check"><input type="checkbox" v-model="settings.matchAccounts" />共享已核实的站点地址、类型与数字账户 ID，帮助其他设备配对</label>
          <small v-if="settings.matchAccounts">云文件中可读到这些配对信息。不会自动合并钱包，关闭后已发布的历史文件仍会保留。</small>
          <small>已关联的钱包会随账目上传各自的日用量。其他设备可在「用量与成本」和「数据分析」切换数据源，无需开启本机上传。</small>
          <label class="check"><input type="checkbox" v-model="settings.pricing" />模型池、分类、报价和所有启用供应商的价格组</label>
          <small v-if="settings.pricing">会上传模型名、供应商名、分组名、组内价格和上传时的倍率。其他设备预览后才能导入。</small>
          <h2>同步时机</h2>
          <div class="row wrap">
            <label class="check"><input type="checkbox" v-model="settings.startup" />启动时仅拉取</label>
            <label class="check"><input type="checkbox" v-model="settings.periodic" aria-label="定时同步" />定时同步</label>
            <select v-if="settings.periodic" aria-label="定时同步间隔" v-model="settings.intervalHours">
              <option v-for="hours in [4,8,24]" :key="hours" :value="hours">每 {{ hours }} 小时</option>
            </select>
            <label class="check"><input type="checkbox" v-model="settings.remind" aria-label="退出提醒" />退出时有变化再提醒</label>
          </div>
          <small>定时同步到点后，等待分支冻结、采集追平并结算后再同步。全部关闭时仅手动同步。关闭到托盘不会触发退出提醒。取消共享后，云端历史文件仍保留。</small>
        </template>
        <small>云文件未经加密，可包含本地钱包流水的日期、时间、类型和金额。密钥、登录状态、流水备注和会话留在本机。</small>
        <div class="spread wrap">
          <button type="button" v-if="status.connected" :disabled="saving" @click="disconnect">断开 OneDrive</button>
          <button type="button" v-else :disabled="saving" @click="emit('close')">取消</button>
          <button class="primary" :disabled="!settings.alias || busy || (!scope && !supported)">
            {{ saving ? '正在处理…' : scope ? '保存同步偏好' : '连接并查找云钱包' }}
          </button>
        </div>
      </form>
    </template>
  </Sheet>
</template>
