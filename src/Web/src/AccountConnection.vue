<script setup lang="ts">
import { ask } from './confirm'
import { computed, reactive, ref, watch } from 'vue'
import {
  loginState,
  updateAuthorization,
  type SupplierAccount,
  catalog,
  call,
  save,
  money,
  date,
  refresh,
  toast
} from './store'
import PriceImport from './PriceImport.vue'
const props = defineProps<{ account: SupplierAccount }>()
const show = ref('')
const active = computed(() => props.account.provider.state === 'active')
const { id: provider, currency } = props.account.provider
const remote = computed(() => props.account.available.remote)
const webSite = computed(() => props.account.available.webSite)
const site = reactive({
  provider,
  kind: remote.value?.kind || (webSite.value ? 'sub2api' : 'New API'),
  host: remote.value?.address || webSite.value || '',
  user: '',
  keyGroup: ''
})
const sub = computed(() => site.kind === 'sub2api' || site.kind === 'sub2api 账户')
const webHost = computed(() => webSite.value || remote.value?.address || site.host)
const keyOnly = computed(() => site.kind === 'sub2api' || site.kind === 'DeepSeek')
const reusable = computed(() =>
  catalog.groups.filter((g) => g.provider === provider && g.state === 'active' && g.mask)
)
watch([() => site.kind, () => site.host, show], () => (site.keyGroup = ''))
const loginBusy = computed(() => loginState.busy)
const ownLogin = computed(() => loginState.provider === provider)
const webProgress = computed(() =>
  loginState.text === '正在打开登录窗口…'
    ? loginState.text
    : loginState.text.includes('正在保存')
      ? '正在保存授权…'
      : loginState.text.includes('正在核对')
        ? '正在核对账户…'
        : loginState.text.includes('正在读取')
          ? '正在读取分组…'
          : '正在网页登录…'
)
async function login(kind: 'webLogin' | 'subLogin' | 'newApiLogin' | 'newApiWebLogin') {
  if (loginBusy.value) return
  const web = kind === 'webLogin',
    request = loginState.request + 1
  Object.assign(loginState, {
    provider,
    kind,
    request,
    busy: true,
    cancellable: false,
    status: '',
    text: kind === 'subLogin' ? '正在打开邮箱登录…' : '正在打开登录窗口…'
  })
  try {
    const result = await call<{ status: string; message: string }>(kind, {
      provider,
      request,
      host: web ? webHost.value : site.host
    })
    if (loginState.request !== request) return
    Object.assign(loginState, {
      text: result.status === 'connected' ? '' : result.message,
      status: result.status,
      cancellable: false
    })
    if (result.status === 'connected') {
      await updateAuthorization(provider)
      toast(result.message)
      if (web) {
        site.kind = 'sub2api'
        site.host = webSite.value || site.host
      }
      site.user = ''
      show.value = ''
    }
  } catch (e) {
    loginState.text =
      loginState.status === 'connected' ? '授权已保存，请重新打开此页更新状态' : '登录未完成，请重试'
  } finally {
    if (loginState.request === request) {
      loginState.busy = false
      loginState.cancellable = false
    }
  }
}
async function webLogout() {
  if (await ask('解除网页授权并清除此登录档案？原倍率保留，相关密钥关联和自动同步将停止。')) {
    await call('webLogout', { provider })
    await updateAuthorization(provider)
    if (ownLogin.value) loginState.text = ''
    toast('已解除网页倍率授权')
  }
}
async function bind() {
  if (loginBusy.value) return
  if (await call<boolean>('bind', site)) {
    site.user = ''
    show.value = ''
    await refresh()
    toast('已绑定，正在查询余额')
  }
}
async function disconnect() {
  if (
    !(await ask(
      webSite.value ? '解除余额查询授权？网页倍率和原有观测保留。' : '解除绑定并移除本机授权？原有观测保留。'
    ))
  )
    return
  if ((await save('unbind', { provider })) && ownLogin.value) loginState.text = ''
}
function cancelBinding() {
  show.value=''
  site.user=''
}
</script>
<template>
  <section class="panel stack">
    <div class="spread wrap">
      <h2>远程账户</h2>
      <div v-if="remote && active" class="row wrap">
        <small
          >{{ remote.state }} {{ remote.last ? date(remote.last.at, true) : '' }} · 余额
          {{ money(remote.last?.balance, currency) }}</small
        >
        <button @click="save('remote', { provider }, '已请求余额')">刷新余额</button
        ><button :disabled="loginBusy" @click="disconnect">解除绑定</button>
      </div>
    </div>
    <small
      v-if="loginBusy ? !ownLogin || loginState.text : ownLogin && loginState.text"
      role="status"
      :class="{ warning: !loginBusy && loginState.status !== 'cancelled' }"
      >{{ ownLogin ? loginState.text : '其他账户正在登录'
      }}{{ loginBusy ? ' · 完成或取消后可更换授权' : '' }}</small
    >
    <button
      class="link"
      v-if="ownLogin && loginState.cancellable"
      @click="call('cancelEmailLogin', { request: loginState.request })"
    >
      {{ loginState.kind === 'newApiLogin' ? '取消账户登录' : '取消邮箱登录' }}
    </button>
    <div v-if="remote" class="stack">
      <div class="row wrap">
        <b>{{ remote.kind }}</b
        ><span>{{ remote.address }}</span
        ><span v-if="remote.user">用户 ID {{ remote.user }}</span>
        <span v-if="remote.keyGroup">复用密钥 · {{ reusable.find((g) => g.id === remote?.keyGroup)?.name }}</span>
      </div>
      <div v-if="!show" class="row wrap">
        <button @click="show = '更换绑定'">更换绑定</button>
        <PriceImport v-if="remote.kind === 'New API' || remote.kind === 'sub2api 账户'" :fixed="provider" />
      </div>
    </div>
    <form v-if="!remote || show" class="stack" @submit.prevent="bind">
      <div class="row wrap">
        <label
          >账户类型<select :disabled="!!webSite || loginBusy" aria-label="站点类型" v-model="site.kind">
            <option>New API</option>
            <option value="sub2api">sub2api · API Key</option>
            <option>sub2api 账户</option>
            <option>DeepSeek</option>
          </select></label
        >
        <label v-if="site.kind !== 'DeepSeek'" class="grow"
          >站点地址<input
            type="url"
            required
            :readonly="!!webSite || loginBusy"
            :placeholder="sub ? 'https://example.com/keys' : 'https://example.com'"
            v-model.trim="site.host"
        /></label>
        <label v-if="site.kind === 'New API'"
          >用户 ID（仅令牌方式）<input
            required
            type="text"
            autocomplete="off"
            inputmode="numeric"
            pattern="[0-9]{1,20}"
            aria-label="用户 ID"
            placeholder="站点个人资料中的数字 ID"
            v-model.trim="site.user"
        /></label>
      </div>
      <label v-if="keyOnly && reusable.length"
        >余额查询授权<select aria-label="余额查询授权" v-model="site.keyGroup">
          <option value="">单独填写 API Key</option>
          <option v-for="g in reusable" :key="g.id" :value="g.id">复用 {{ g.name }} · {{ g.mask }}</option>
        </select></label
      >
      <small v-if="site.keyGroup"
        >仅向你确认的 HTTPS 站点查询余额。换站请重新绑定分组密钥，换钥或停用后授权失效。</small
      >
      <small v-else-if="site.kind !== 'New API'"
        >{{
          site.kind === 'sub2api 账户'
            ? '下一步填写账户访问令牌，可查询余额、密钥别名和分组倍率，也可手动导入模型原价。'
            : '下一步填写 API Key，仅支持查询余额。'
        }}{{ remote ? '更换后重新建立余额基线。' : '' }}</small
      >
      <small v-if="site.kind === 'New API'"
        >账号登录会在站点要求时打开网页验证，也可直接选择网页登录。登录会话保存在本机，站点允许时自动续期。</small
      >
      <small v-if="site.kind === 'sub2api 账户'"
        >也可使用邮箱登录。密码不保存，站点允许时自动续期。需要人机验证时，可单独登录网页同步倍率。</small
      >
      <div class="row wrap">
        <button
          v-if="site.kind === 'New API'"
          type="button"
          class="primary"
          :disabled="!site.host || loginBusy"
          @click="login('newApiLogin')"
        >
          {{ loginBusy && ownLogin && loginState.kind === 'newApiLogin' ? '正在登录…' : '账号登录' }}
        </button>
        <button
          v-if="site.kind === 'New API'"
          type="button"
          :disabled="!site.host || loginBusy"
          @click="login('newApiWebLogin')"
        >
          {{ loginBusy && ownLogin && loginState.kind === 'newApiWebLogin' ? webProgress : '网页登录' }}
        </button>
        <button
          v-if="site.kind === 'sub2api 账户'"
          type="button"
          :disabled="!site.host || loginBusy"
          @click="login('subLogin')"
        >
          {{ loginBusy && ownLogin && loginState.kind === 'subLogin' ? '正在登录…' : '邮箱登录' }}
        </button>
        <button :class="{ primary: site.kind !== 'New API' }" :disabled="loginBusy">
          {{
            site.keyGroup
              ? '下一步，确认授权'
              : site.kind === 'New API' || site.kind === 'sub2api 账户'
                ? '下一步，填写访问令牌'
                : '下一步，填写 API Key'
          }}</button
        ><button
          v-if="remote"
          type="button"
          @click="cancelBinding"
        >
          取消
        </button>
      </div>
    </form>
    <div v-if="webSite || remote?.kind === 'sub2api' || (!remote && sub)" class="stack web-rates">
      <div class="spread wrap">
        <b>sub2api 网页倍率</b><span v-if="webSite" class="badge">已连接 · {{ webSite }}</span>
      </div>
      <small>{{
        webSite
          ? '在价格组中点「同步倍率」核对密钥。登录失效时可重新登录，换站前请先解除网页授权。'
          : remote
            ? '使用上方余额站点，在独立窗口完成验证，无需 Passkey。'
            : '填写站点根地址或 /keys 地址，在独立窗口完成站点验证，无需 Passkey。'
      }}</small>
      <small
        >登录后点「登录后连接」核对账户和分组权限。仅在加载别名时读取密钥列表，日常同步只核对已关联密钥及倍率。登录状态保存在本机，余额查询单独绑定。</small
      >
      <div class="row wrap">
        <button
          type="button"
          :class="{ primary: !webSite }"
          :disabled="!webHost || loginBusy"
          @click="login('webLogin')"
        >
          {{
            loginBusy && ownLogin && loginState.kind === 'webLogin'
              ? webProgress
              : webSite
                ? '重新登录网页'
                : '网页登录同步倍率'
          }}
        </button>
        <button v-if="webSite" :disabled="loginBusy" @click="webLogout">解除网页授权</button>
      </div>
    </div>
  </section>
</template>
<style scoped>
.web-rates {
  border-top: 1px solid var(--line);
  padding-top: 16px;
  overflow-wrap: anywhere;
}
</style>
