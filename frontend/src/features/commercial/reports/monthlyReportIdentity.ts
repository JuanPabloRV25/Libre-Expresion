import type { ReportSummary } from './types'

const displayDate = new Intl.DateTimeFormat('es-CO', {
  dateStyle: 'medium', timeStyle: 'short', timeZone: 'America/Bogota',
})

export function monthlyReportTitle(report: ReportSummary) {
  return Number.isSafeInteger(report.reportNumber) && report.reportNumber! > 0
    ? `Informe mensual ${String(report.reportNumber).padStart(2, '0')}`
    : `Informe mensual · ${report.id.slice(0, 8).toUpperCase()}`
}

export function monthlyReportDate(value: string | undefined) {
  if (!value) return null
  const date = new Date(value)
  return Number.isNaN(date.getTime()) ? null : displayDate.format(date)
}
