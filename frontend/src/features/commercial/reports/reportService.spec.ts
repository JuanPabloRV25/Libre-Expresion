import { afterEach, describe, expect, it, vi } from 'vitest'
import { inputMoney, money, reportService } from './reportService'
import { getJson, postBlob, postJson, putJson } from '../../../api/httpClient'
import type { SalesReport } from './types'
vi.mock('../../../api/httpClient', () => ({ API_BASE_URL: '/api', getJson: vi.fn(), mutateForm: vi.fn(), postBlob: vi.fn(), postJson: vi.fn(), putJson: vi.fn() }))
afterEach(() => { vi.restoreAllMocks(); vi.clearAllMocks() })
describe('report money fields', () => {
  it('keeps a blank different from a confirmed zero and accepts credits', () => {
    const event = (value: string) => ({ target: { value } }) as unknown as Event
    expect(inputMoney(event(''))).toBeNull()
    expect(inputMoney(event('0'))).toBe(0)
    expect(inputMoney(event('-594000'))).toBe(-594000)
    expect(inputMoney(event('4.000.000,50'))).toBe(4000000.5)
    expect(inputMoney(event('4.000.000'))).toBe(4000000)
    expect(inputMoney(event('dato inválido'))).toBeNaN()
    expect(money(null)).toBe('Sin completar')
    expect(money(0)).not.toBe('Sin completar')
    expect(money(4000000.5)).toBe('4.000.000,5')
  })
})
describe('review request contracts', () => {
  const report = { id: 'report', name: 'Reporte', version: 7 } as SalesReport
  it('previews and saves an explicit per-source sale correction without altering its OP identities or zero value', async () => {
    const correction = { key: 'row', reason: 'OP y valor verificados', parts: [
      { detailIds: ['source-1'], historyId: 'history-1', amount: 3000000 },
      { detailIds: ['source-2'], historyId: 'history-2', amount: 0 },
    ] }
    const body = { version: 7, rowEdits: [], saleCorrections: [correction] }
    await reportService.previewSaleCorrection(report, correction)
    expect(postJson).toHaveBeenCalledWith('/commercial/reports/report/prepared/preview?compact=true', body)
    expect(putJson).not.toHaveBeenCalled()
    vi.mocked(putJson).mockRejectedValueOnce(new Error('Versión desactualizada'))
    await expect(reportService.saveSaleCorrection(report, correction)).rejects.toThrow('Versión desactualizada')
    expect(putJson).toHaveBeenCalledWith('/commercial/reports/report/prepared?compact=true', body)
    expect(correction.parts[1]?.amount).toBe(0)
  })
  it('adds a remission using only the existing ten table fields and the saved report version', async () => {
    const row = { op: '00123', factura: 'REM-001', number: '00042', date: '2026-10-16', client: 'Cliente ficticio', term: '30',
      amount: 0, detail: 'Detalle ficticio', line: 'Línea ficticia', seller: 'Asesor ficticio' }
    vi.mocked(postJson).mockRejectedValueOnce(new Error('Versión desactualizada'))
    await expect(reportService.addRemission(report, row)).rejects.toThrow('Versión desactualizada')
    expect(postJson).toHaveBeenCalledWith('/commercial/reports/report/remissions?compact=true', { version: 7, ...row })
    expect(row.amount).toBe(0)
    expect(row.op).toBe('00123')
    expect(putJson).not.toHaveBeenCalled()
  })
  it('pages the immutable report history with the saved version and preserves explicit identity filters', async () => {
    const signal = new AbortController().signal
    await reportService.historyPage(report, '00042', 3, 5, signal, ['identity-a', 'identity-b'])
    const [path, passedSignal] = vi.mocked(getJson).mock.calls[0]!
    const url = new URL(path, 'https://portal.test')
    expect(url.pathname).toBe('/commercial/reports/report/history/page')
    expect(Object.fromEntries(url.searchParams)).toEqual({ version: '7', search: '00042', page: '3', pageSize: '5', ids: 'identity-a,identity-b' })
    expect(passedSignal).toBe(signal)
    await reportService.historyPage(report, '', 1, 5, signal, [])
    expect(String(vi.mocked(getJson).mock.calls[1]![0])).toContain('ids=')
  })
  it('sends an explicit unchanged N/A decision and an independent FACTURA patch atomically', async () => {
    const decision = { caseId: 'case', findingIds: ['op'], action: 'keep_na' as const }
    const factura = { key: 'row', factura: '000123' }
    await reportService.savePrepared(report, [factura], [decision])
    expect(putJson).toHaveBeenCalledWith('/commercial/reports/report/prepared?compact=true', { version: 7, name: 'Reporte', rowEdits: [factura], decisions: [decision] })
    expect(decision).toEqual({ caseId: 'case', findingIds: ['op'], action: 'keep_na' })
  })
  it('uses preview separately from save and preserves the request after an error', async () => {
    const edits = [{ key: 'row', factura: 'Local' }]
    vi.mocked(postJson).mockRejectedValueOnce(new Error('Versión desactualizada'))
    await expect(reportService.previewPrepared(report, edits)).rejects.toThrow('Versión desactualizada')
    expect(postJson).toHaveBeenCalledWith('/commercial/reports/report/prepared/preview?compact=true', { version: 7, name: 'Reporte', rowEdits: edits, decisions: [] })
    expect(putJson).not.toHaveBeenCalled()
    expect(edits).toEqual([{ key: 'row', factura: 'Local' }])
  })
  it('downloads draft and final through different contracts using the saved version', async () => {
    await reportService.exportDraft(report)
    await reportService.export(report)
    expect(postBlob).toHaveBeenNthCalledWith(1, '/commercial/reports/report/export/draft', { version: 7 })
    expect(postBlob).toHaveBeenNthCalledWith(2, '/commercial/reports/report/export', { version: 7 })
  })
  it('approval is an explicit request with the saved version', async () => {
    await reportService.approve(report)
    expect(postJson).toHaveBeenCalledWith('/commercial/reports/report/approve?compact=true', { version: 7 })
    expect(putJson).not.toHaveBeenCalled()
  })
})
