import { describe, expect, it } from 'vitest'
import { monthlyReportDate, monthlyReportTitle } from './monthlyReportIdentity'
import type { ReportSummary } from './types'

const report: ReportSummary = {
  id: '01234567-abcd-4000-8000-012345678901', name: 'Ventas.xlsx', version: 1,
  updatedAt: '2026-10-16T02:30:00Z', lastExportedVersion: null,
  createdAt: '2026-10-15T02:30:00Z', reportNumber: 7,
}

describe('monthly report identity', () => {
  it('uses the server number independently of name, version, order or update date', () => {
    expect(monthlyReportTitle(report)).toBe('Informe mensual 07')
    expect(monthlyReportTitle({ ...report, name: 'Otro nombre', version: 19, updatedAt: '2028-01-01' })).toBe('Informe mensual 07')
    expect(monthlyReportTitle({ ...report, reportNumber: 125 })).toBe('Informe mensual 125')
  })

  it('keeps a stable identity for older API responses without numbering them from their page', () => {
    expect(monthlyReportTitle({ ...report, reportNumber: undefined })).toBe('Informe mensual · 01234567')
    expect(monthlyReportTitle({ ...report, reportNumber: 0 })).toBe('Informe mensual · 01234567')
  })

  it('formats creation and update instants in Colombia without treating either as the report period', () => {
    const expected = new Intl.DateTimeFormat('es-CO', {
      dateStyle: 'medium', timeStyle: 'short', timeZone: 'America/Bogota',
    }).format(new Date(report.createdAt!))
    expect(monthlyReportDate(report.createdAt)).toBe(expected)
    expect(monthlyReportDate(report.createdAt)).toContain('14')
    expect(monthlyReportDate(undefined)).toBeNull()
    expect(monthlyReportDate('not-a-date')).toBeNull()
  })
})
