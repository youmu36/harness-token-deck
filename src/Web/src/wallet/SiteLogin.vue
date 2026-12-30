<script setup lang="ts">
import { computed, reactive, ref, watch, onBeforeUnmount } from 'vue'
import { call, loginState, type Wallet } from '../store'
import { discard, type LoginResult, type Candidate } from './commands'

const props = defineProps<{ account: Pick<Wallet,'provider'|'available'>; previous?: Pick<Candidate,'site'|'kind'> }>()
const emit = defineEmits<{ verified: [c: Candidate]; close: [] }>()
const { id: provider, currency } = props.account.provider
const { remote, webSite, previousSite } = props.account.available
const prior = props.previous?.kind || remote?.kind || previousSite?.kind || (webSite ? 'sub2api' : 'New API')
const site = reactive({
  kind: currency === 'CNY' ? 'DeepSeek' : prior.startsWith('sub2api') ? 'sub2api' : prior,
  host: props.previous?.site || remote?.address || previousSite?.address || webSite || '', user: ''
})
const method = ref<'webLogin' | 'bind'>('webLogin')
const profileMode=ref('temporary')
const resumable=!!(remote as {loginProfile?:string}|null)?.loginProfile
const busy = computed(() => loginState.busy)
const deepSeek = computed(() => site.kind === 'DeepSeek')
const ready = computed(() => !busy.value && (deepSeek.value || !!site.host))
let live = true
watch(() => site.kind, (kind, old) => {
  method.value = deepSeek.value ? 'bind' : 'webLogin'
  site.user = ''
  if (old || kind === 'DeepSeek') site.host = ''
  if (!busy.value) loginState.text = ''
}, { immediate: true })
watch(method, () => { if (!busy.value) loginState.text = '' })
onBeforeUnmount(() => { live = false; site.user = '' })
async function login() {
  if (!ready.value) return
  const request = loginState.request + 1
  Object.assign(loginState, { provider, kind: method.value, request, busy: true, status: '', text: '正在打开授权窗口…' })
  try {
    const kind = site.kind === 'sub2api' ? 'sub2api 账户' : site.kind
    const result = await call<LoginResult>(method.value, { provider, kind, host: site.host, user: site.user, request, profileMode:profileMode.value })
    if (!live || request !== loginState.request) { discard(result.candidate?.candidateId); return }
    if(String(result.status)==='current'){emit('close');return}
    Object.assign(loginState, { status: result.status, text: result.message })
    if (result.candidate) {
      loginState.text = ''
      emit('verified', result.candidate)
    }
  } finally {
    if (loginState.request === request) loginState.busy = false
  }
}
</script>
<template>
  <form class="stack" @submit.prevent="login">
    <div class="fields">
      <label>站点类型
        <select v-model="site.kind" aria-label="站点类型" :disabled="busy">
          <template v-if="currency==='USD'"><option>New API</option><option>sub2api</option></template>
          <option>DeepSeek</option>
        </select>
      </label>
      <label v-if="!deepSeek">站点地址
        <input type="url" required autofocus maxlength="500" aria-label="站点地址" v-model.trim="site.host"
          :readonly="busy" placeholder="https://example.com" />
      </label>
      <label v-else>余额接口<input readonly value="https://api.deepseek.com" /></label>
    </div>
    <small v-if="currency!=='USD'">当前钱包使用 CNY。New API 和 sub2api 需要 USD 钱包。</small>
    <template v-if="!deepSeek">
      <div class="subnav" aria-label="登录方式">
        <button type="button" :disabled="busy" :aria-pressed="method==='webLogin'" @click="method='webLogin'">网页登录</button>
        <button type="button" :disabled="busy" :aria-pressed="method==='bind'" @click="method='bind'">访问令牌</button>
      </div>
      <label v-if="method==='bind' && site.kind==='New API'">用户 ID
        <input v-model.trim="site.user" pattern="[0-9]{1,20}" required inputmode="numeric" autocomplete="off"
          aria-label="用户 ID" placeholder="站点个人资料中的数字 ID" />
      </label>
      <label v-if="method==='webLogin'">网页登录方式<select v-model="profileMode">
        <option value="temporary">临时登录</option>
        <option value="keep">在此设备保持网页登录（新档案）</option>
        <option v-if="resumable" value="resume">继续使用当前账户</option>
      </select></label>
      <small v-if="method==='webLogin'">持久档案在本机保留该站点的 Cookie 与站点数据，供同源核对使用。后台授权独立保存。换号请选择新档案，移除授权会清理档案。有效期由站点决定。</small>
      <small v-else>在独立窗口填写账户访问令牌。令牌过期后需要重新授权。</small>
      <small>授权仅保存在本机，供余额、充值核对和分组倍率查询共用。具体权限由站点决定。</small>
    </template>
    <small v-else>DeepSeek 官方接口仅支持余额查询。下一步在独立窗口填写官方 API Key，无法查询充值或倍率。</small>
    <p v-if="loginState.text && loginState.provider===provider" :class="{warning:!busy}" role="status">{{ loginState.text }}</p>
    <div class="spread wrap">
      <button type="button" :disabled="busy" @click="emit('close')">取消</button>
      <button class="primary" :disabled="!ready">{{ busy ? '正在核对…' : deepSeek ? '授权查询余额' : '继续登录' }}</button>
    </div>
  </form>
</template>
<style scoped>.fields{grid-template-columns:auto minmax(220px,1fr)}</style>
