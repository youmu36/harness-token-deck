import { call } from './bridge'
import { balanceWarnings, error, type BalanceWarning } from './state'

let serial = 0
// A dismissal covers only this failure streak, including while the renderer is suspended.
const dismissed = new Map<string, string>()
const episode = (w: BalanceWarning) => String(w.lastSuccess) + '/' + w.needsLogin

export function dismissWarning(w: BalanceWarning) {
  dismissed.set(w.provider, episode(w))
  balanceWarnings.value = balanceWarnings.value.filter(x => x.provider !== w.provider)
}

export function showWarning(w: BalanceWarning) {
  serial++
  dismissed.delete(w.provider)
  balanceWarnings.value = [w, ...balanceWarnings.value.filter(x => x.provider !== w.provider)]
}

export async function loadWarnings() {
  const id = ++serial
  try {
    const list = await call<BalanceWarning[]>('balanceWarnings', {}, 'alerts')
    if (id !== serial) return
    for (const [provider, key] of dismissed)
      if (!list.some(w => w.provider === provider && key === episode(w))) dismissed.delete(provider)
    balanceWarnings.value = list.filter(w => !dismissed.has(w.provider))
  } catch (e) {
    if (id === serial && e instanceof Error && e.name !== 'AbortError') error.value = e.message
  }
}
