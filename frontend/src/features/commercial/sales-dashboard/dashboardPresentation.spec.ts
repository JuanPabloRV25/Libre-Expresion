import { describe, expect, it } from 'vitest'
import { dashboardBar, dashboardMonth, dashboardNumber, dashboardPercent, validDashboardMonth, validateDashboardDraft, type DashboardDraft } from './dashboardPresentation'

const draft = (): DashboardDraft => ({ version: 0, monthlyIds: ['monthly-fictitious'], target: null, sellerTargets: [], excludedLines: [] })

describe('commercial dashboard presentation and configuration', () => {
  it('keeps unknown, zero and signed values distinct and treats percentages as ratios', () => {
    expect(dashboardNumber(null)).toBe('Sin determinar')
    expect(dashboardNumber(0)).toBe('0')
    expect(dashboardNumber(-1200)).toBe('-1.200')
    expect(dashboardPercent(0)).toBe('0 %')
    expect(dashboardPercent(1.125)).toBe('112,5 %')
    expect(dashboardPercent(null)).toBe('Sin determinar')
    expect(dashboardBar(-25, 100)).toBe('25%')
    expect(dashboardBar(null, 100)).toBe('0%')
  })
  it('uses the Bogota calendar around midnight and rejects incomplete or out-of-range periods', () => {
    expect(dashboardMonth(new Date('2026-11-01T03:00:00Z'))).toBe('2026-10')
    expect(validDashboardMonth('2026-13')).toBe(false)
    expect(validDashboardMonth('2026-1')).toBe(false)
    expect(validDashboardMonth('1999-12')).toBe(false)
    expect(validDashboardMonth('2100-12')).toBe(true)
  })
  it('allows removing every source while requiring valid targets and unambiguous configuration', () => {
    expect(validateDashboardDraft(draft())).toBeNull()
    expect(validateDashboardDraft({ ...draft(), target: 0 })).toBeNull()
    expect(validateDashboardDraft({ ...draft(), monthlyIds: [] })).toBeNull()
    expect(validateDashboardDraft({ ...draft(), monthlyIds: ['same-fictitious-id', 'same-fictitious-id'] })).toContain('sin repetir')
    expect(validateDashboardDraft({ ...draft(), target: Number.NaN })).toContain('meta general')
    expect(validateDashboardDraft({ ...draft(), sellerTargets: [{ seller: 'Asesor ficticio', target: null }] })).toBeNull()
    expect(validateDashboardDraft({ ...draft(), sellerTargets: [{ seller: 'Asesor ficticio', target: -1 }] })).toContain('Completa')
    expect(validateDashboardDraft({ ...draft(), excludedLines: ['SERVICIOS', 'servicios'] })).toContain('repetidas')
    expect(validateDashboardDraft({ ...draft(), excludedLines: ['x'.repeat(161)] })).toContain('160')
    expect(validateDashboardDraft({ ...draft(), sellerTargets: [{ seller: ' Asesor ', target: 0 }, { seller: 'asesor', target: 10 }] })).toContain('repetidos')
  })
})
