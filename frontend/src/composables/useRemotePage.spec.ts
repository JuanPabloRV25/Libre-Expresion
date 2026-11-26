import { afterEach, describe, expect, it, vi } from 'vitest'
import { effectScope, ref } from 'vue'
import { useRemotePage, type RemotePage } from './useRemotePage'

const scopes: ReturnType<typeof effectScope>[] = []
afterEach(() => { scopes.splice(0).forEach(scope => scope.stop()); vi.useRealTimers() })
function deferred<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>(accept => { resolve = accept })
  return { promise, resolve }
}
const response = (item: string, page: number): RemotePage<string> => ({ items: [item], page, pageSize: 5, totalCount: 600, totalPages: 120 })

describe('server pagination response ordering', () => {
  it('retains the newer reverse-page response even when an aborted transport replies later', async () => {
    const calls: Array<{ page: number; signal: AbortSignal; request: ReturnType<typeof deferred<RemotePage<string>>> }> = []
    const scope = effectScope(); scopes.push(scope)
    const state = scope.run(() => useRemotePage<string>({ load: (page, _, signal) => {
      const request = deferred<RemotePage<string>>(); calls.push({ page, signal, request }); return request.promise
    } }))!
    calls[0]!.request.resolve(response('first', 1)); await Promise.resolve()
    state.page.value = 120
    state.page.value = 1
    expect(calls[1]!.signal.aborted).toBe(true)
    calls[2]!.request.resolve(response('latest first page', 1)); await Promise.resolve()
    calls[1]!.request.resolve(response('stale last page', 120)); await Promise.resolve()
    expect(state.items.value).toEqual(['latest first page'])
    expect(state.page.value).toBe(1)
    expect(state.total.value).toBe(600)
    expect(state.loading.value).toBe(false)
  })
  it('invalidates the old filter immediately, resets the page and cancels on disposal', async () => {
    vi.useFakeTimers()
    const query = ref('old'), old = deferred<RemotePage<string>>(), next = deferred<RemotePage<string>>()
    const load = vi.fn<(page: number, size: number, signal: AbortSignal) => Promise<RemotePage<string>>>().mockReturnValueOnce(old.promise).mockReturnValue(next.promise)
    const scope = effectScope(); scopes.push(scope)
    const state = scope.run(() => useRemotePage({ query: () => query.value, load, initialPage: 3 }))!
    const previousSignal = load.mock.calls[0]![2]
    query.value = 'new'
    expect(previousSignal.aborted).toBe(true)
    expect(state.page.value).toBe(1)
    old.resolve(response('obsolete filter', 3)); await Promise.resolve()
    expect(state.items.value).toEqual([])
    expect(state.loading.value).toBe(true)
    await vi.advanceTimersByTimeAsync(250)
    expect(load.mock.calls[1]![0]).toBe(1)
    scope.stop()
    expect(load.mock.calls[1]![2].aborted).toBe(true)
  })
})
