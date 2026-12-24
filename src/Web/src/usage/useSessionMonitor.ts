import { computed, watch, type Ref } from 'vue'
import type { UsagePreferences } from './useUsageReport'
import type { Monitor } from '../contracts'
import { hidden, current, restoringUsage } from '../state'
import { useRead } from '../useRead'

export function useSessionMonitor(key: string, p: UsagePreferences, minute: Ref<number>) {
  const { data: monitor, read } = useRead<Monitor>('monitor', true)
  function readMinute(session?: string) {
    if (hidden.value) return
    return read({ source: key, session }, (data) => {
      const old = monitor.value
      if (
        old &&
        old.selected === data.selected &&
        old.end === data.end &&
        JSON.stringify(old.minutes) === JSON.stringify(data.minutes)
      )
        data.minutes = old.minutes
      p.session = data.selected ?? undefined
      return true
    })
  }
  watch(
    [minute, hidden, () => current.value?.revision, restoringUsage],
    () => {
      if (!hidden.value && !restoringUsage.value) return readMinute(p.session)
    },
    { immediate: true }
  )
  const recent = computed(() => monitor.value?.sessions.find((r) => r.session === monitor.value?.selected))
  return { monitor, readMinute, recent }
}
