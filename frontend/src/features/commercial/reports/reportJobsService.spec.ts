import { afterEach, describe, expect, it, vi } from 'vitest'
import { getBlob, getJson, mutateForm, postJson } from '../../../api/httpClient'
import { reportJobsService } from './reportJobsService'
vi.mock('../../../api/httpClient', () => ({ getBlob: vi.fn(), getJson: vi.fn(), mutateForm: vi.fn(), postJson: vi.fn() }))
afterEach(() => vi.clearAllMocks())
describe('report jobs API contract', () => {
  it('uploads one file with its kind and stable request identifier', async () => {
    const file = new File(['ficticio'], 'Histórico ficticio.xlsx')
    await reportJobsService.file('ops-import', file, 'request-1')
    const call = vi.mocked(mutateForm).mock.calls[0]!
    expect(call.slice(0, 2)).toEqual(['POST', '/commercial/report-jobs'])
    expect([...call[2].keys()]).toEqual(['kind', 'file', 'requestKey'])
    expect(call[2].get('requestKey')).toBe('request-1')
    expect(call[2].get('file')).toBe(file)
  })
  it('requests final, draft and historical exports through protected job results', async () => {
    await reportJobsService.export('sales-export', 'request-1', 'report-1', 7)
    await reportJobsService.export('sales-export-draft', 'request-2', 'report-1', 8)
    await reportJobsService.export('ops-export', 'request-3')
    expect(vi.mocked(postJson).mock.calls.map(call => call[1])).toEqual([
      { kind: 'sales-export', requestKey: 'request-1', reportId: 'report-1', version: 7 },
      { kind: 'sales-export-draft', requestKey: 'request-2', reportId: 'report-1', version: 8 },
      { kind: 'ops-export', requestKey: 'request-3' },
    ])
    await reportJobsService.result('job-1')
    expect(getBlob).toHaveBeenCalledWith('/commercial/report-jobs/job-1/result', undefined)
  })
  it('looks up an interrupted acceptance and cancellation separately from observation', async () => {
    const signal = new AbortController().signal
    await reportJobsService.byRequest('request-1', signal)
    await reportJobsService.get('job-1', signal)
    await reportJobsService.cancel('job-1')
    expect(getJson).toHaveBeenCalledWith('/commercial/report-jobs/by-request/request-1', signal)
    expect(getJson).toHaveBeenCalledWith('/commercial/report-jobs/job-1', signal)
    expect(postJson).toHaveBeenCalledWith('/commercial/report-jobs/job-1/cancel')
  })
})
