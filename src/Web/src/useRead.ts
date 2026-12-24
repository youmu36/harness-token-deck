import { onUnmounted, ref, shallowRef, watch } from 'vue'
import { call } from './bridge'
import { hidden, error } from './state'
let nextScope = 0
// Each mounted consumer owns a cancellation lane. Only its latest request may publish a result or error.
export function useRead<T>(method: string, keepOnHide = false) {
  const scope = method + '-' + ++nextScope,
    data = shallowRef<T>(),
    loading = ref(false)
  let serial = 0
  function cancel(release = true) {
    serial++
    if (loading.value) void call('cancelRead', { method, scope })
    loading.value = false
    if (release) data.value = undefined
  }
  watch(
    hidden,
    (v) => {
      if (v) {
        // Keep only a small result already used by the current page.
        const retain = keepOnHide && data.value != null && JSON.stringify(data.value).length <= 128 * 1024
        cancel(!retain)
      }
    },
    { flush: 'sync' }
  )
  onUnmounted(() => cancel())
  async function read(args: object, accept: (r: T) => boolean = () => true) {
    const n = ++serial
    loading.value = true
    try {
      const result = await call<T>(method, args, scope)
      if (n === serial && !hidden.value && accept(result)) data.value = result
    } catch (e) {
      if (n === serial && !hidden.value && e instanceof Error && e.name !== 'AbortError') error.value = e.message
    } finally {
      if (n === serial) loading.value = false
    }
  }
  return { data, loading, cancel, read }
}
