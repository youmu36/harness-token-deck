import { computed, watch, type Ref } from 'vue'
import type { UsagePreferences } from './useUsageReport'
import type { Monitor, Version, BalanceCard } from '../contracts'
import { current, catalog, activeVersions, version, vendor } from '../state'

export function useDisplayedGroups(key: string, p: UsagePreferences, monitor: Ref<Monitor | undefined>) {
  const autoReason = computed(() => {
    const s = current.value
    if (key === 'WorkBuddy') return '仅支持手动选组'
    if (!s?.root) return '请先启用来源'
    if (!s.reviewed) return '请先在设置中复核来源'
    if (s.paused) return '请先恢复采集'
    return catalog.candidates.length ? '' : '需关联远程密钥'
  })
  const sessions = computed(() =>
    (monitor.value?.sessions ?? []).slice().sort((a, b) => a.started - b.started || a.serial - b.serial)
  )
  const active = computed(() => sessions.value.filter((s) => s.state === '活跃'))
  const used = computed(() => [...new Set(active.value.map((s) => s.groupId))])
  const manual = computed(() => current.value?.manualGroups ?? [])
  const displayGroups = computed(() => {
    const byId = new Map(activeVersions.value.map((v) => [v.groupId, v]))
    if (!current.value?.autoGroup) return manual.value.map((id) => byId.get(id)).filter((v): v is Version => !!v)
    const recognized = active.value.length
      ? used.value
      : [version(current.value.version)?.groupId ?? sessions.value.find((s) => s.groupId)?.groupId]
    return recognized
      .filter((id) => id && catalog.candidates.includes(id))
      .map((id) => byId.get(id!))
      .filter((v): v is Version => !!v)
  })
  const pinned = computed(() => displayGroups.value[0])
  const unknown = computed(
    () => active.value.filter((s) => !s.groupId || !catalog.candidates.includes(s.groupId)).length
  )
  // Keep arrival order and the displayed wallet independent of the billing group's position.
  const accountIds = computed(() => [...new Set(displayGroups.value.map((v) => v.provider))])
  watch(
    accountIds,
    (ids) => {
      if (current.value?.name !== key || (current.value.autoGroup && !monitor.value)) return
      const kept = p.providers.filter((id) => ids.includes(id))
      p.providers = [...kept, ...ids.filter((id) => !kept.includes(id))]
      if (!p.balance || !ids.includes(p.balance)) p.balance = p.providers[0]
    },
    { immediate: true }
  )
  const accounts = computed<BalanceCard[]>(() =>
    p.providers
      .filter((id) => accountIds.value.includes(id))
      .flatMap((id) => {
        const a = vendor(id)
        if (a?.provider.state !== 'active' || a.available?.amount == null || !a.available.source) return []
        return [{ provider: a.provider, available: { amount: a.available.amount, source: a.available.source } }]
      })
  )
  return { autoReason, sessions, displayGroups, pinned, unknown, accounts }
}
