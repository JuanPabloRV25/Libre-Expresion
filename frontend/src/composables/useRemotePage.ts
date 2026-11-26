import { onScopeDispose, ref, shallowRef, watch } from 'vue'

export interface RemotePage<T> {
  items: T[]
  page: number
  pageSize: number
  totalCount: number
  totalPages: number
}

/** Cancels obsolete requests and also rejects late responses from transports
 * which have already completed (or do not honour AbortSignal). */
export function useRemotePage<T>(options: {
  load: (page: number, pageSize: number, signal: AbortSignal) => Promise<RemotePage<T>>
  query?: () => unknown
  pageSize?: number
  initialPage?: number
  delay?: number
}) {
  const items = shallowRef<T[]>([]), total = ref(0)
  const initialPage = options.initialPage ?? 1
  const page = ref(Number.isFinite(initialPage) ? Math.max(1, Math.floor(initialPage)) : 1), pageSize = options.pageSize ?? 5
  const loading = ref(true), error = ref('')
  let sequence = 0, controller: AbortController | undefined
  let timer: ReturnType<typeof setTimeout> | undefined
  let settingPage = false

  function invalidate() {
    sequence++; controller?.abort(); clearTimeout(timer)
  }
  async function refresh() {
    invalidate()
    const ticket = sequence
    controller = new AbortController()
    loading.value = true; error.value = ''; items.value = []
    try {
      const result = await options.load(page.value, pageSize, controller.signal)
      if (ticket !== sequence) return
      const lastPage = Math.max(1, result.totalPages)
      if (page.value > lastPage && result.page > lastPage) { page.value = lastPage; return }
      settingPage = true; page.value = result.page; settingPage = false
      items.value = result.items; total.value = result.totalCount
    } catch (cause) {
      if (ticket !== sequence) return
      error.value = cause instanceof Error ? cause.message : 'No fue posible consultar los registros. Intenta de nuevo.'
    } finally { if (ticket === sequence) loading.value = false }
  }
  watch(page, () => { if (!settingPage) void refresh() }, { flush: 'sync' })
  if (options.query) watch(options.query, () => {
    invalidate(); settingPage = true; page.value = 1; settingPage = false
    loading.value = true; error.value = ''; items.value = []; total.value = 0
    timer = setTimeout(() => { void refresh() }, options.delay ?? 250)
  }, { deep: true, flush: 'sync' })
  onScopeDispose(invalidate)
  void refresh()
  return { items, total, page, pageSize, loading, error, refresh }
}
