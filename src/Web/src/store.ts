import { watch, nextTick } from 'vue'
import './preferences'
import { call, listen } from './bridge'
import { date } from './format'
import { loadWarnings, showWarning } from './balanceWarnings'
import {
  source,
  tab,
  balanceWarnings,
  cloudEvent,
  cloudRevision,
  loginState,
  walletId,
  page,
  names,
  notice,
  error,
  visible,
  now,
  hidden,
  restoringUsage,
  changing,
  ready,
  state,
  financeReady,
  catalog,
  accounts,
  navigation,
  revision,
  publication,
  overview,
  vendor
} from './state'
import type {
  Scan,
  Summary,
  Catalog,
  State,
  Version,
  PriceGroup,
  Model,
  NavigationAccount,
  AccountRow
} from './contracts'
export * from './state'
export * from './contracts'
export * from './format'
export { call, firstPaint } from './bridge'

let loading = false,
  reading = false,
  localPending = false,
  balancePending = false,
  refreshPending = false
let batchTimer: number | undefined
let update = 0,
  lastHiddenUpdate = 0,
  timer: number | undefined,
  toastTimer: number | undefined
function accept(s: Scan) {
  const old = state.scan
  if (s.round > old.round || (s.round === old.round && (old.busy || !s.busy))) state.scan = s
}
export async function scan() {
  if (state.scan.busy) return
  accept(await call<Scan>('scan'))
}
function tick() {
  clearTimeout(timer)
  now.value = Date.now()
  if (!hidden.value && page.value === names[0]) {
    const period = state.settings.countdown ? 1000 : 60000
    timer = window.setTimeout(tick, period - (now.value % period) + 2)
  }
}
listen((d) => {
  if (d.cloud) {
    cloudEvent.value = d.cloud
    if (!d.cloud.busy) {
      cloudRevision.value++
      if (d.cloud.result?.downloaded && !hidden.value && (page.value === names[2] || page.value === names[0])) {
        balancePending = true
        scheduleReads()
      }
    }
    return
  }
  if (d.balanceWarning) {
    showWarning(d.balanceWarning)
    return
  }
  if (
    d.login &&
    loginState.provider === d.login.provider &&
    loginState.request === d.login.request &&
    loginState.busy
  ) {
    loginState.text = d.login.text
  }
  if (d.cleanup) error.value = d.cleanup
  const reopening = d.hidden === false && hidden.value
  if (d.hidden != null) {
    // Coalesce the minute change and the new source revision into one page read.
    if (d.hidden || reopening) restoringUsage.value = reopening && page.value === names[0]
    hidden.value = d.hidden
    if (d.hidden) {
      lastHiddenUpdate = ++update
      clearTimeout(batchTimer)
      batchTimer = undefined
      clearTimeout(toastTimer)
      notice.value = ''
    }
    tick()
  }
  if (d.scan) {
    accept(d.scan)
    if (d.scan.busy) tick()
  }
  if (hidden.value) return
  if (d.publication) {
    publication.value = d.publication
    state.hasPending = d.publication.pending
    return
  }
  if (d.refresh || (reopening && (refreshPending || loading || !ready.value))) {
    if ((d.authorizationExpired || reopening) && ready.value && !balanceWarnings.value.length) void loadWarnings()
    void refresh()
    return
  }
  if (d.factor?.group) {
    void updateFactor(d.factor.provider, d.factor.group)
    return
  }
  if (reopening || (d.balances && balanceWarnings.value.length)) void loadWarnings()
  if (d.balances) {
    balancePending = true
    state.balanceRevision = (state.balanceRevision || 0) + 1
  }
  if (reopening || d.committed || (d.scan && !d.scan.busy)) localPending = true
  scheduleReads()
})
watch([page, () => state.settings.countdown], tick)
watch(
  () => state.settings.dark,
  (v) => document.documentElement.classList.toggle('dark', v),
  { immediate: true }
)
export function toast(text: string) {
  if (hidden.value) return
  notice.value = text
  clearTimeout(toastTimer)
  toastTimer = window.setTimeout(() => (notice.value = ''), 3500)
}
async function updateFactor(provider: string, group: string) {
  const id = update
  if ((page.value === names[2] && (tab.value === '钱包' || walletId.value !== provider)) || !ready.value) return
  try {
    const data = await call<Catalog>('catalog', { provider, group }, group)
    if (id !== update || hidden.value) return
    if (data.versions[0]) {
      const i = catalog.versions.findIndex((v) => v.groupId === group)
      if (i >= 0) {
        const previous = catalog.versions[i]
        catalog.versions[i] = data.versions[0]
        for (const s of state.sources) if (s.version === previous.id) s.version = data.versions[0].id
      }
    }
    catalog.links = [...catalog.links.filter((l) => l.groupId !== group), ...data.links]
    catalog.candidates = [...catalog.candidates.filter((g) => g !== group), ...data.candidates]
  } catch (e) {
    if (id === update && e instanceof Error && e.name !== 'AbortError') error.value = e.message
  } finally {
    if (id < lastHiddenUpdate) {
      if (hidden.value) refreshPending = true
      else if (!loading) void refresh()
    }
  }
}
async function readWallets(id: number) {
  const w = await call<{ accounts: AccountRow[]; overview: Summary[] }>(
    tab.value === '钱包' ? 'wallets' : 'supplierAccounts',
    { provider: walletId.value || null }
  )
  if (id !== update || hidden.value) return
  accounts.value = w.accounts
  overview.value = w.overview
}
// Merge the first commit and completion of a quick scan. A slow scan can still
// publish the first batch. Never cancel page initialization for a background read.
function scheduleReads() {
  if (loading || reading || hidden.value || !ready.value || batchTimer != null || !(localPending || balancePending))
    return
  if (restoringUsage.value) void readChanges()
  else batchTimer = window.setTimeout(readChanges, 40)
}
async function readChanges() {
  batchTimer = undefined
  if (loading || hidden.value || !ready.value) return
  const id = update,
    local = localPending,
    balance = balancePending
  localPending = balancePending = false
  reading = true
  try {
    let modelsChanged = false,
      usage = false,
      settled = false,
      day = false,
      minute = false
    if (local) {
      const data = await call<State>('state')
      if (id !== update || hidden.value) return
      accept(data.scan)
      day = date(state.now, true).slice(0, 10) !== date(data.now, true).slice(0, 10)
      minute = Math.floor(data.now / 60000) !== Math.floor(state.now / 60000)
      settled = data.settlementRevision !== state.settlementRevision
      modelsChanged = state.catalogRevision !== data.catalogRevision
      state.catalogRevision = data.catalogRevision
      state.hasPending = data.hasPending
      state.now = data.now
      state.settlementRevision = data.settlementRevision
      for (const next of data.sources) {
        const s = state.sources.find((x) => x.name === next.name)
        if (!s) continue
        if (s.revision !== next.revision) usage = true
        Object.assign(s, next)
      }
      restoringUsage.value = false
      // Let the visible ledger issue its reads before the balance cards.
      await nextTick()
      if (id !== update || hidden.value) return
    }
    if (page.value === names[0] && (balance || usage) && navigation.value.length) {
      const cards = await call<{ id: string; amount: string; source: string }[]>('balanceCards')
      if (id !== update || hidden.value) return
      for (const card of cards) {
        const account = vendor(card.id)
        if (account?.available) {
          account.available.amount = card.amount
          account.available.source = card.source
        }
      }
    }
    // A current-day actual charge expires when its last covered minute ends.
    const expiring =
      minute &&
      accounts.value.some((w) => 'today' in w && (w.today.source === '实扣' || w.thisMonth.source === '实扣'))
    if (page.value === names[2] && (usage || settled || day || balance || expiring)) {
      await readWallets(id)
      if (id !== update || hidden.value) return
      revision.value++
    }
    if (((usage || modelsChanged) && page.value === names[1]) || (modelsChanged && page.value === names[3])) {
      const c = await call<Pick<Catalog, 'models' | 'routes'>>('modelChanges', {
        page: page.value === names[3] ? 'analysis' : ''
      })
      if (id !== update || hidden.value) return
      catalog.models = c.models
      catalog.routes = c.routes
    }
  } catch (e) {
      if (id === update && !(e instanceof Error && e.name === 'AbortError')) error.value = String(e)
  } finally {
    if (id === update && local) restoringUsage.value = false
    if (id < lastHiddenUpdate) {
      localPending ||= local
      balancePending ||= balance
    }
    reading = false
    scheduleReads()
  }
}
export async function refresh() {
  if (hidden.value) {
    refreshPending = true
    return
  }
  refreshPending = false
  if (!ready.value || balanceWarnings.value.length) void loadWarnings()
  const id = ++update
  loading = true
  localPending = balancePending = false
  try {
    const data = await call<State>('state')
    if (id !== update || hidden.value) return
    const { scan: s, settings, ...other } = data
    accept(s)
    Object.assign(state.settings, settings)
    Object.assign(state, other)
    restoringUsage.value = false
    if (!visible.value.some((x) => x.name === source.value))
      source.value = (visible.value.find((x) => x.root) || visible.value[0])?.name || ''
    if (!source.value && page.value === names[0]) page.value = names[5]
    if (page.value !== names[2]) {
      const scope =
        page.value === names[1]
          ? 'pricing'
          : page.value === names[3]
            ? 'analysis'
            : page.value === names[5] || page.value === names[4]
              ? 'settings'
              : ''
      const nav = await call<{
        candidates: string[]
        accounts: NavigationAccount[]
        versions: Version[]
        groups: PriceGroup[]
        models: Model[]
        categories: string[]
      }>('navigation', { page: scope })
      if (id !== update || hidden.value) return
      navigation.value = nav.accounts
      accounts.value = []
      overview.value = []
      Object.assign(catalog, {
        candidates: nav.candidates,
        routes: {},
        categories: nav.categories,
        links: [],
        models: nav.models,
        groups: nav.groups,
        versions: nav.versions
      })
    } else {
      if (tab.value === '供应商' && walletId.value) {
        const c = await call<Catalog>('catalog', { provider: walletId.value })
        if (id !== update || hidden.value) return
        Object.assign(catalog, c, { models: [], categories: [] })
      } else
        Object.assign(catalog, {
          models: [],
          categories: [],
          groups: [],
          links: [],
          versions: [],
          routes: {},
          candidates: []
        })
      await readWallets(id)
      if (id !== update || hidden.value) return
    }
    financeReady.value = page.value === names[2]
    revision.value++
    ready.value = true
    tick()
  } catch (e) {
    if (id === update && !(e instanceof Error && e.name === 'AbortError')) error.value = String(e)
  } finally {
    if (id === update) {
      restoringUsage.value = false
      loading = false
      scheduleReads()
    }
  }
}
export async function save(method: string, args: object, message = '已保存') {
  if (changing.value) return false
  changing.value = true
  error.value = ''
  try {
    await call(method, args)
    await refresh()
    toast(message)
    return true
  } catch {
    return false
  } finally {
    changing.value = false
  }
}
export async function locate(name: string) {
  const root = await call<string | null>('locate', { name })
  if (!root)
    error.value =
      name === 'Codex'
        ? '未找到 Codex。请在设置中选择或手填 .codex 完整路径，也可填写本机 CODEX_HOME 下的 sessions 路径。'
        : '未找到 ' + name + ' 的用量来源，请确认已运行过该工具，或在设置中手动选择路径。'
  return root
}
const scroll = new Map<string, number>()
watch(page, async (p, old) => {
  restoringUsage.value = false
  ready.value = false
  update++
  void call('cancelReads')
  const main = document.querySelector('main')
  if (main) scroll.set(old, main.scrollTop)
  error.value = ''
  await nextTick()
  if (main) main.scrollTop = scroll.get(p) || 0
  await refresh()
})

watch([tab, walletId], () => {
  if (page.value !== names[2]) return
  financeReady.value = false
  void refresh()
})
