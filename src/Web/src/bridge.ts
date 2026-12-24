import { ref, watch, toRaw } from 'vue'
import { ready, hidden, error } from './state'
let seq = 0
const web = (window as any).chrome?.webview
const pending = new Map<number, { scoped: boolean; resolve: (v: any) => void; reject: (e: Error) => void }>()
const activity = ref(0)
export function firstPaint(mounted: () => boolean) {
  // Wait for async page components, their initial reads and two painted frames.
  const stop = watch(
    [ready, hidden, activity, mounted],
    (_, __, cleanup) => {
      // An early hide cancels the frames. Keep watching until the first visible paint.
      if (hidden.value || !ready.value || !mounted() || pending.size) return
      let frame = 0
      const idle = window.setTimeout(() => {
        frame = requestAnimationFrame(() => {
          frame = requestAnimationFrame(() => {
            if (!hidden.value && !pending.size && ready.value && mounted()) {
              stop()
              void call('painted')
            }
          })
        })
      }, 500)
      cleanup(() => {
        clearTimeout(idle)
        cancelAnimationFrame(frame)
      })
    },
    { flush: 'post' }
  )
}
export function call<T = unknown>(method: string, args: object = {}, scope = ''): Promise<T> {
  const id = ++seq
  const message = JSON.stringify({ id, method, scope, args: toRaw(args) })
  if (message.length > 125000) return Promise.reject(new Error('内容过长，请拆分成较小的批次'))
  if (!web) return Promise.reject(new Error('请从 Harness Token Deck 桌面程序打开'))
  activity.value++
  return new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject, scoped: !!scope })
    try {
      web.postMessage(JSON.parse(message))
    } catch (e) {
      pending.delete(id)
      activity.value++
      reject(e)
    }
  })
}

export function listen(onEvent: (data: any) => void) {
  web?.addEventListener('message', ({ data: d }: any) => {
    if (d.id != null) {
      const job = pending.get(d.id)
      pending.delete(d.id)
      activity.value++
      if (d.cancelled) {
        job?.reject(new DOMException('查询已取消', 'AbortError'))
        return
      }
      if (d.error) {
        if (!job?.scoped) error.value = d.error
        job?.reject(new Error(d.error))
      } else job?.resolve(d.value)
      return
    }
    onEvent(d)
  })
}
