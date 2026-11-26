import { afterEach, describe, expect, it, vi } from 'vitest'
import { getJson, putJson, postJson } from '../../../api/httpClient'
import { reportJobsService } from '../reports/reportJobsService'
import { traficoService } from './traficoService'
vi.mock('../../../api/httpClient', () => ({ getJson: vi.fn(), putJson: vi.fn(), postJson: vi.fn(), getBlob: vi.fn(), mutateForm: vi.fn() }))
afterEach(() => vi.clearAllMocks())
describe('Tráfico contracts', () => {
  it('sends filters and server pagination without introducing empty dates or a mandatory calendar', async () => {
    await traficoService.page({ search: '00123 & cliente', statusGroup: 'produccion', status: 'PROGRAMADO PARA IMPRESIÓN', from: '', to: '' }, 2, 20)
    const url = vi.mocked(getJson).mock.calls[0]![0] as string
    const query = new URL(url, 'http://fictitious.invalid').searchParams
    expect(query.get('search')).toBe('00123 & cliente'); expect(query.get('page')).toBe('2')
    expect(query.get('status')).toBe('PROGRAMADO PARA IMPRESIÓN'); expect(query.has('from')).toBe(false)
    expect(query.get('statusGroup')).toBe('produccion')
  })
  it('saves only manual fields with the displayed version and submits application through a durable command', async () => {
    const value = { version: 4, ingressDate: '2026-10-19', status: 'ENTREGADO', observation: 'Nota ficticia' }
    await traficoService.save('op-id', value)
    expect(putJson).toHaveBeenCalledWith('/commercial/trafico/op-id', value)
    await reportJobsService.applyTrafico('batch-id', 2, 'stable-key')
    expect(postJson).toHaveBeenCalledWith('/commercial/trafico/batches/batch-id/apply', { version: 2, requestKey: 'stable-key' })
  })
})
