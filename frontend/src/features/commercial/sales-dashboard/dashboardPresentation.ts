import { formatNumber } from '../../../utils/numberFormat'

export function dashboardNumber(value: number | null | undefined): string {
  return value === null || value === undefined || !Number.isFinite(value)
    ? 'Sin determinar' : formatNumber(value, { maximumFractionDigits: 2 })
}

export function dashboardPercent(value: number | null | undefined): string {
  return value === null || value === undefined || !Number.isFinite(value)
    ? 'Sin determinar' : `${formatNumber(value * 100, { maximumFractionDigits: 1 })} %`
}

export function dashboardMonth(now = new Date()): string {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Bogota', year: 'numeric', month: '2-digit' }).formatToParts(now)
  return `${parts.find(p => p.type === 'year')?.value}-${parts.find(p => p.type === 'month')?.value}`
}

export function validDashboardMonth(month: string): boolean {
  return /^(20\d{2}|2100)-(0[1-9]|1[0-2])$/.test(month)
}

export function dashboardMonthLabel(month: string): string {
  return validDashboardMonth(month) ? new Date(`${month}-15T12:00:00Z`).toLocaleDateString('es-CO', { month: 'long', year: 'numeric', timeZone: 'UTC' }) : 'Período sin seleccionar'
}

export function dashboardAt(at: string | null | undefined): string {
  return at ? new Date(at).toLocaleString('es-CO', { timeZone: 'America/Bogota', dateStyle: 'medium', timeStyle: 'short' }) : 'Sin actualización'
}

export function dashboardBar(value: number | null, maximum: number): string {
  return value === null || !Number.isFinite(value) || maximum <= 0 ? '0%' : `${Math.min(100, Math.abs(value) / maximum * 100)}%`
}

export interface DashboardDraft {
  sellerComplianceUsesTotalSales?: boolean
  version: number
  monthlyIds: string[]
  target: number | null
  sellerTargets: { seller: string; target: number | null }[]
  excludedLines: string[]
}

export function validateDashboardDraft(value: DashboardDraft): string | null {
  if (value.monthlyIds.length > 100 || new Set(value.monthlyIds).size !== value.monthlyIds.length) return 'Selecciona hasta 100 informes sin repetir.'
  if (value.target !== null && (!Number.isFinite(value.target) || value.target < 0)) return 'La meta general debe ser cero o un importe positivo; también puedes dejarla vacía.'
  if (value.sellerTargets.some(item => !item.seller.trim() || item.target !== null && (!Number.isFinite(item.target) || item.target < 0))) return 'Completa el nombre y una meta válida para cada asesor, o deja la meta vacía.'
  if (value.sellerTargets.some(item => item.seller.trim().length > 200)) return 'El nombre de cada asesor admite hasta 200 caracteres.'
  if (new Set(value.sellerTargets.map(item => item.seller.trim().toLocaleUpperCase('es-CO'))).size !== value.sellerTargets.length) return 'Hay asesores repetidos en las metas.'
  if (value.excludedLines.some(line => !line.trim())) return 'Completa la línea que se excluye del cumplimiento o quita la fila.'
  if (value.excludedLines.some(line => line.trim().length > 160)) return 'Cada línea excluida admite hasta 160 caracteres.'
  if (new Set(value.excludedLines.map(line => line.trim().toLocaleUpperCase('es-CO'))).size !== value.excludedLines.length) return 'Hay líneas repetidas en la base de cumplimiento.'
  return null
}
