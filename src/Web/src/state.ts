import { computed, ref, reactive } from 'vue'
import type { State, Summary, Catalog, AccountRow, NavigationAccount, SupplierAccount, Version } from './contracts'
export interface BalanceWarning {
  provider: string
  name: string
  reason: string
  needsLogin: boolean
  canRetry: boolean
  lastSuccess: number | null
}
export const balanceWarnings = ref<BalanceWarning[]>([])
export const loginTarget = ref('')
export const overview = ref<Summary[]>([])
export const error = ref(''),
  notice = ref(''),
  hidden = ref(false),
  restoringUsage = ref(false),
  now = ref(Date.now()),
  ready = ref(false),
  changing = ref(false)
export const page = ref('用量账本'),
  source = ref(''),
  tab = ref('供应商'),
  walletId = ref(''),
  priceTab = ref('模型池'),
  statTab = ref('用量与成本')
export type CloudEvent = {
  jobId: string
  busy: boolean
  result?: { uploaded: number; downloaded: number; skipped: number; pending: number; conflicts: number }
  issue?: string
}
export const cloudEvent = ref<CloudEvent>()
export const cloudRevision = ref(0)
export const state = reactive<State>({
  cloudConnected: false,
  canUninstall: false,
  customHome: false,
  catalogRevision: 0,
  hasPending: false,
  sources: [],
  settings: { dark: false, offset: 480, tray: true, startup: false, countdown: true, interval: 2 },
  scan: { round: 0, deadline: 0, busy: false, status: '' },
  now: 0,
  home: '',
  settlementRevision: 0
})
export const catalog = reactive<Catalog>({
    candidates: [],
    routes: {},
    groups: [],
    links: [],
    categories: [],
    models: [],
    versions: []
  }),
  accounts = ref<AccountRow[]>([]),
  navigation = ref<NavigationAccount[]>([]),
  revision = ref(0)
export const publication = ref<{ revision: number; days: string[]; official: boolean; pending: boolean }>()
export const current = computed(() => state.sources.find((x) => x.name === source.value)),
  visible = computed(() => state.sources.filter((x) => x.visible))
export const names = ['用量账本', '价格与模型', '供应商与钱包', '数据统计与分析', '云同步', '设置']
export const loginState = reactive({
  provider: '',
  kind: '',
  request: 0,
  busy: false,
  text: '',
  status: ''
})
export const financeReady = ref(false)
export const wallets = computed<NavigationAccount[]>(() =>
  page.value === names[2]
    ? accounts.value.map((a) => ({
        provider: a.provider,
        available:
          'remote' in a.available && a.available.remote && 'kind' in a.available.remote
            ? { remote: a.available.remote }
            : undefined
      }))
    : navigation.value
)
export const selectedAccount = computed(() => accounts.value.find((a) => a.provider.id === walletId.value))
function isSupplierAccount(a: AccountRow): a is SupplierAccount {
  return 'groupCount' in a && 'smallCount' in a.available
}
export const selectedSupplier = computed(() => {
  const a = selectedAccount.value
  return a && isSupplierAccount(a) ? a : undefined
})
export function vendor(id?: string | null) {
  return wallets.value.find((x) => x.provider.id === id)
}
export function version(id?: string | null) {
  return catalog.versions.find((x) => x.id === id)
}
export const activeVersions = computed(() =>
  catalog.versions.filter(
    (v) =>
      vendor(v.provider)?.provider.state === 'active' &&
      catalog.groups.some((g) => g.id === v.groupId && g.state === 'active')
  )
)
export function groupPrice(id: string) {
  return catalog.versions.find((v) => v.groupId === id)
}
export function label(v?: Version) {
  if (!v) return '未选价格组'
  const p = vendor(v.provider)?.provider,
    g = catalog.groups.find((g) => g.id === v.groupId)
  const status =
    p?.state === 'deleted' || g?.state === 'deleted'
      ? '（已删除）'
      : p?.state === 'archived' || g?.state === 'archived'
        ? '（已归档）'
        : ''
  return (p?.name || '未知供应商') + ' · ' + (g?.name || v.group) + status
}
export function wallet(id: string) {
  walletId.value = id
  tab.value = '钱包'
  page.value = names[2]
}
