import { afterEach, describe, expect, it, vi } from 'vitest'
import { rmfcService } from './rmfcService'
import { getJson, mutateForm, putJson } from '../../../api/httpClient'
vi.mock('../../../api/httpClient', () => ({ getJson: vi.fn(), mutateForm: vi.fn(), putJson: vi.fn() }))
afterEach(() => vi.clearAllMocks())
describe('isolated RMFC service contracts', () => {
  it('uses explicit OP reconciliation routes and sends either the authorized archive or an upload with its version and token', async () => {
    await rmfcService.previewOpReconciliation('report', 3, 'archive-id')
    const first = vi.mocked(mutateForm).mock.calls[0]!
    expect(first[1]).toBe('/commercial/rmfc/report/reconciliation/ops/preview')
    expect(Object.fromEntries(first[2])).toEqual({ sourceId: 'archive-id', version: '3' })
    const file = new File(['synthetic'], 'Consolidado ficticio.xlsx')
    await rmfcService.reconcileOps('report', 3, 'reviewed-token', file)
    const second = vi.mocked(mutateForm).mock.calls[1]!
    expect(second[1]).toBe('/commercial/rmfc/report/reconciliation/ops')
    expect(second[2].get('file')).toBe(file); expect(second[2].has('sourceId')).toBe(false)
    expect(second[2].get('version')).toBe('3'); expect(second[2].get('token')).toBe('reviewed-token')
  })
  it('uses only the RMFC namespace for saved results and preparation', async () => {
    await rmfcService.list(); await rmfcService.get('rmfc-1')
    const file = new File(['synthetic'], 'Remisiones ficticias.xlsx')
    await rmfcService.create(file)
    expect(getJson).toHaveBeenNthCalledWith(1, '/commercial/rmfc')
    expect(getJson).toHaveBeenNthCalledWith(2, '/commercial/rmfc/rmfc-1')
    expect(mutateForm).toHaveBeenCalledWith('POST', '/commercial/rmfc', expect.any(FormData))
    expect(vi.mocked(mutateForm).mock.calls[0]![2].get('file')).toBe(file)
  })
  it('sends one explicit correction with the saved version and preserves input after a failed save', async () => {
    const request = { version: 7, action: 'op' as const, rowId: 'group-a', historyId: 'historical-revision-2' }
    vi.mocked(putJson).mockRejectedValueOnce(new Error('Conflicto'))
    await expect(rmfcService.save('rmfc-1', request)).rejects.toThrow('Conflicto')
    expect(putJson).toHaveBeenCalledWith('/commercial/rmfc/rmfc-1?compact=true', request)
    expect(request).toEqual({ version: 7, action: 'op', rowId: 'group-a', historyId: 'historical-revision-2' })
  })
  it('saves zero, blank and N/A balances explicitly without deriving them from quantities', async () => {
    for (const balance of ['', '0', 'N/A']) await rmfcService.save('report', { version: 2, action: 'balance', rowId: 'row', balance })
    expect(vi.mocked(putJson).mock.calls.map(call => (call[1] as { balance: string }).balance)).toEqual(['', '0', 'N/A'])
  })
  it('does not expose a download operation', () => {
    expect(rmfcService).not.toHaveProperty('export')
  })
  it('pages product candidates within the saved snapshot without transmitting or truncating candidate IDs', async () => {
    const report = { id: 'report-1', version: 7 } as Parameters<typeof rmfcService.historyPage>[0]
    const signal = new AbortController().signal
    await rmfcService.historyPage(report, '00042', 101, 5, signal, undefined, 'row-1')
    const [path, passedSignal] = vi.mocked(getJson).mock.calls[0]!
    const url = new URL(path, 'https://portal.test')
    expect(url.pathname).toBe('/commercial/rmfc/report-1/history/page')
    expect(Object.fromEntries(url.searchParams)).toEqual({ version: '7', search: '00042', page: '101', pageSize: '5', candidateRowId: 'row-1' })
    expect(url.searchParams.has('ids')).toBe(false)
    expect(passedSignal).toBe(signal)
  })
})
