import { computed, ref, watch } from 'vue'
import { call, cloudEvent, cloudRevision, error, hidden, state, toast } from '../store'
import { useRead } from '../useRead'

export type CloudSettings = {
  alias: string
  matchAccounts: boolean
  models: boolean
  dailyUsage: boolean
  reportGroups: boolean
  pricing: boolean
  unassigned: boolean
  startup: boolean
  periodic: boolean
  intervalHours: 4 | 8 | 24
  remind: boolean
  transport: 'folder' | 'graph'
  environment: 'test' | 'production'
}
export type CloudWallet = {
  alias: string
  modern?: boolean
  split?: boolean
  totals?: {credit:{value:string|null};spend:{value:string|null}}
  matched?: boolean
  mode: 'local' | 'remote'
  walletId: string
  unit: string
  offset: number
}
export type Link = CloudWallet & { backup: boolean; provider: string; cutoff: number | null }
export type Device = {
  device: string
  lineage: string
  alias: string
  uploadedAt: number
  retired: boolean
  through?: string
}
export type Conflict = {
  field: string
  walletId: string
  common: string | null
  options: { amount: string; id: string }[]
}
export type Exclusion = Pick<Device, 'device' | 'lineage'> & { source: string; first: string; last: string }
export type Status = {
  connected: boolean
  identity?: { device: string; space: string; settings: CloudSettings; lastSuccess: number }
  pending: number
  links: Link[]
  devices: Device[]
  conflicts: Conflict[]
  exclusions: Exclusion[]
  busy: boolean
  issue?: string
  jobId?: string
  folder: boolean
  registered: boolean
}
export const modeName = (wallet: CloudWallet) => wallet.mode === 'local' ? '本地钱包' : '远程钱包'

export function useCloud(checkDisconnected = false) {
  const { data: status, read, loading, cancel } = useRead<Status>('syncStatus')
  const saving = ref(false)
  const busy = computed(() => saving.value || (cloudEvent.value?.busy ?? status.value?.busy ?? false))
  function reload() {
    if (hidden.value) return
    if (!checkDisconnected && !state.cloudConnected) return cancel()
    return read({}, value => {
      state.cloudConnected = value.connected
      if (cloudEvent.value?.jobId !== value.jobId || cloudEvent.value?.busy !== value.busy)
        cloudEvent.value = value.jobId ? { jobId: value.jobId, busy: value.busy, issue: value.issue } : undefined
      return true
    })
  }
  watch([cloudRevision, hidden], reload, { immediate: true })

  async function command(method: string, args: object = {}, message = '') {
    if (saving.value) return false
    saving.value = true
    error.value = ''
    try {
      await call(method, args)
      if (method !== 'syncStart' && method !== 'syncCancel') {
        if (method === 'syncDisconnect' || method === 'syncConnect') {
          state.cloudConnected = method === 'syncConnect'
          cloudEvent.value = undefined
        }
        cloudRevision.value++
      }
      if (message) toast(message)
      return true
    } catch {
      return false
    } finally {
      saving.value = false
    }
  }
  return { status, loading, command, busy, saving, reload }
}
