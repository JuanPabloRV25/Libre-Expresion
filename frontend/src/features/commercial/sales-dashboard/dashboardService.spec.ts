import { afterEach, describe, expect, it, vi } from 'vitest'
import { getJson, putJson } from '../../../api/httpClient'
import { dashboardService } from './dashboardService'

vi.mock('../../../api/httpClient', () => ({ getJson: vi.fn(), putJson: vi.fn() }))
afterEach(() => vi.clearAllMocks())

describe('dashboard read and settings contracts', () => {
  it('binds detail pages to the displayed calculation and encodes optional sales filters', async () => {
    await dashboardService.sales('2026-10', 'snapshot & version', 'Asesor ficticio & uno', 'Línea ficticia', 3, 10)
    const query = new URL(vi.mocked(getJson).mock.calls[0]![0], 'http://synthetic.invalid').searchParams
    expect(query.get('month')).toBe('2026-10')
    expect(query.get('automatic')).toBe('true')
    expect(query.get('fingerprint')).toBe('snapshot & version')
    expect(query.get('seller')).toBe('Asesor ficticio & uno')
    expect(query.get('line')).toBe('Línea ficticia')
    expect(query.get('page')).toBe('3')
    await dashboardService.control('2026-10', 'fingerprint', 2)
    expect(vi.mocked(getJson).mock.calls[1]![0]).toBe('/commercial/sales-dashboard/control?month=2026-10&fingerprint=fingerprint&page=2&pageSize=10&automatic=true')
  })
  it('reads without mutations and saves only the explicit per-period configuration', async () => {
    await dashboardService.get('2026-10')
    expect(putJson).not.toHaveBeenCalled()
    const value = { version: 3, monthlyIds: ['saved-fictitious-report'], target: null, sellerTargets: [], excludedLines: [] }
    await dashboardService.save('2026-11', value)
    expect(putJson).toHaveBeenCalledWith('/commercial/sales-dashboard/settings?month=2026-11', value)
  })
})
