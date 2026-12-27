import { computed, watch, shallowRef } from 'vue'
import { current, hidden, now, restoringUsage, state } from '../state'
import type { Report } from '../contracts'
import { useRead } from '../useRead'

export type UsagePreferences = {
  rolling: boolean
  session?: string
  hours: boolean
  sessions?: boolean
  providers: string[]
  balance?: string
}

export function useUsageReport(key: string, p: UsagePreferences) {
  const { data: report, read } = useRead<Report>('usage', true)
  function speeds(items: Report['models']) {
    return Object.fromEntries(Object.entries(items).map(([name, { tps, basis }]) => [name, { tps, basis }]))
  }
  const fixed = shallowRef<{ models: ReturnType<typeof speeds>; hours: ReturnType<typeof speeds> }>()
  let fixedKey = ''
  let loadedRevision: number | undefined
  const minute = computed(() => Math.floor(now.value / 60000))
  watch(
    [() => current.value?.revision, () => state.settings.offset, () => p.rolling, () => p.hours, minute, hidden, restoringUsage],
    ([revision]) => {
      if (hidden.value) {
        if (!report.value) {
          fixed.value = undefined
          fixedKey = ''
        }
        return
      }
      if (restoringUsage.value) return
      const range = [minute.value, p.rolling, p.hours, state.settings.offset].join('|')
      if (report.value && range === fixedKey && revision === loadedRevision && !p.rolling) return
      return read({ source: key, rolling: p.rolling, hours: p.hours, withSpeed: range !== fixedKey }, (data) => {
        if (range !== fixedKey) {
          fixed.value = { models: speeds(data.models), hours: speeds(data.hours) }
          fixedKey = range
        }
        loadedRevision = revision
        return true
      })
    },
    { immediate: true }
  )
  return { report, fixed, minute }
}
