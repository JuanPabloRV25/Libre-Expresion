import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { effectScope } from 'vue'
import { ApiError } from '../../../api/httpClient'
import { reportJobsService, type ReportJob } from './reportJobsService'
import { useReportJob } from './useReportJob'

vi.mock('./reportJobsService', async importOriginal => {
  const original = await importOriginal<typeof import('./reportJobsService')>()
  return { ...original, reportJobsService: { file: vi.fn(), export: vi.fn(), applyTrafico: vi.fn(), prepareControl: vi.fn(), applyControl: vi.fn(), get: vi.fn(), byRequest: vi.fn(), cancel: vi.fn(), result: vi.fn() } }
})
const scopes: ReturnType<typeof effectScope>[] = []
const result = (status: ReportJob['status']): ReportJob => ({ id: 'job-1', kind: 'sales-prepare', status, progress: status === 'Completed' ? 100 : 0, resultReportId: status === 'Completed' ? 'report-1' : null, createdAt: '', updatedAt: '' })
function setup(flow = 'sales') {
  const scope = effectScope(); scopes.push(scope)
  return { scope, tasks: scope.run(() => useReportJob(flow))! }
}
beforeEach(() => {
  const values = new Map<string, string>()
  vi.stubGlobal('sessionStorage', { getItem: (key: string) => values.get(key) ?? null, setItem: (key: string, value: string) => values.set(key, value), removeItem: (key: string) => values.delete(key) })
})
afterEach(() => { scopes.splice(0).forEach(scope => scope.stop()); vi.clearAllMocks(); vi.unstubAllGlobals(); vi.useRealTimers() })

describe('durable report job observation', () => {
  it('recovers a lost control preview acceptance without preparing a second preview', async () => {
    vi.mocked(reportJobsService.byRequest).mockRejectedValueOnce(new ApiError(404)).mockResolvedValueOnce({ ...result('Completed'), kind: 'control-prepare' })
    vi.mocked(reportJobsService.prepareControl).mockRejectedValueOnce(new Error('Conexión interrumpida'))
    const { tasks } = setup('control-update'), selection = { rmfcIds: ['rmfc-1'], monthlyIds: ['month-1'] }
    await expect(tasks.prepareControl(selection)).rejects.toThrow('Conexión interrumpida')
    const key = vi.mocked(reportJobsService.prepareControl).mock.calls[0]![1]
    expect((await tasks.prepareControl(selection))?.status).toBe('Completed')
    expect(reportJobsService.byRequest).toHaveBeenNthCalledWith(2, key, expect.any(AbortSignal))
    expect(reportJobsService.prepareControl).toHaveBeenCalledTimes(1)
  })
  it('recovers a lost control confirmation without applying twice', async () => {
    vi.mocked(reportJobsService.byRequest).mockRejectedValueOnce(new ApiError(404)).mockResolvedValueOnce({ ...result('Completed'), kind: 'control-apply' })
    vi.mocked(reportJobsService.applyControl).mockRejectedValueOnce(new Error('Conexión interrumpida'))
    const { tasks } = setup('control-update')
    await expect(tasks.applyControl('preview-1', 2)).rejects.toThrow('Conexión interrumpida')
    expect((await tasks.applyControl('preview-1', 2))?.status).toBe('Completed')
    expect(reportJobsService.applyControl).toHaveBeenCalledTimes(1)
  })
  it('recovers a lost Tráfico confirmation response without accepting a second application', async () => {
    vi.mocked(reportJobsService.byRequest).mockRejectedValueOnce(new ApiError(404)).mockResolvedValueOnce({ ...result('Completed'), kind: 'trafico-apply' })
    vi.mocked(reportJobsService.applyTrafico).mockRejectedValueOnce(new Error('Conexión interrumpida'))
    const { tasks } = setup('trafico-update')
    await expect(tasks.applyTrafico('batch-1', 3)).rejects.toThrow('Conexión interrumpida')
    const key = vi.mocked(reportJobsService.applyTrafico).mock.calls[0]![2]
    expect((await tasks.applyTrafico('batch-1', 3))?.status).toBe('Completed')
    expect(reportJobsService.byRequest).toHaveBeenNthCalledWith(2, key, expect.any(AbortSignal))
    expect(reportJobsService.applyTrafico).toHaveBeenCalledTimes(1)
  })
  it('recovers a lost acceptance response by the same request key without uploading again', async () => {
    vi.mocked(reportJobsService.byRequest).mockRejectedValueOnce(new ApiError(404)).mockResolvedValueOnce(result('Completed'))
    vi.mocked(reportJobsService.file).mockRejectedValueOnce(new Error('Conexión interrumpida'))
    const { tasks } = setup(), file = new File(['ficticio'], 'Manager ficticio.xlsx', { lastModified: 12 })
    await expect(tasks.runFile('sales-prepare', file)).rejects.toThrow('Conexión interrumpida')
    const key = vi.mocked(reportJobsService.file).mock.calls[0]![2]
    expect(key).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/)
    const completed = await tasks.runFile('sales-prepare', file)
    expect(completed?.resultReportId).toBe('report-1')
    expect(reportJobsService.byRequest).toHaveBeenNthCalledWith(2, key, expect.any(AbortSignal))
    expect(reportJobsService.file).toHaveBeenCalledTimes(1)
    expect(tasks.busy.value).toBe(false)
  })
  it('leaving stops polling but preserves the accepted identifier and never cancels the server job', async () => {
    vi.useFakeTimers()
    vi.mocked(reportJobsService.byRequest).mockRejectedValueOnce(new ApiError(404))
    vi.mocked(reportJobsService.file).mockResolvedValueOnce(result('Pending'))
    const { scope, tasks } = setup(), file = new File(['ficticio'], 'Manager.xlsx')
    const operation = tasks.runFile('sales-prepare', file)
    await vi.advanceTimersByTimeAsync(0)
    expect(tasks.job.value?.status).toBe('Pending')
    scope.stop()
    await expect(operation).rejects.toMatchObject({ name: 'AbortError' })
    expect(reportJobsService.cancel).not.toHaveBeenCalled()
    vi.mocked(reportJobsService.get).mockResolvedValueOnce(result('Completed'))
    const reopened = setup()
    expect((await reopened.tasks.resume())?.resultReportId).toBe('report-1')
    expect(reportJobsService.get).toHaveBeenCalledWith('job-1', expect.any(AbortSignal))
    expect(reportJobsService.file).toHaveBeenCalledTimes(1)
  })
  it('uses distinct export keys for versions and never silently changes the submitted version', async () => {
    vi.mocked(reportJobsService.byRequest).mockRejectedValue(new ApiError(404))
    vi.mocked(reportJobsService.export).mockResolvedValue({ ...result('Completed'), kind: 'sales-export' })
    const { tasks } = setup('export:report')
    await tasks.runExport('sales-export', 'report-1', 7)
    await tasks.runExport('sales-export', 'report-1', 8)
    const calls = vi.mocked(reportJobsService.export).mock.calls
    expect(calls[0]![1]).not.toBe(calls[1]![1])
    expect(calls.map(call => [call[2], call[3]])).toEqual([['report-1', 7], ['report-1', 8]])
  })
})
