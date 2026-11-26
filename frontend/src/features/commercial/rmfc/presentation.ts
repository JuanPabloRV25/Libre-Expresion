import type { RmfcHistoryEntry, RmfcRow, RmfcSourceRow } from './types'
import { formatCanonicalNumber, formatNumber } from '../../../utils/numberFormat'
export const pageSize = 5
export function pageOf<T>(items: readonly T[], page: number): T[] { return items.slice((page - 1) * pageSize, page * pageSize) }
export function displayNumber(value: number | null): string { return value === null ? 'Sin verificar' : formatNumber(value) }
export function documentNumber(value: string): string {
  const text = value.trim()
  for (const separator of ['.', ',', ' ', '\u00a0', '\u202f']) {
    const groups = text.split(separator)
    if (groups.length > 1 && /^[0-9]{1,3}$/.test(groups[0] ?? '') && groups.slice(1).every(g => /^[0-9]{3}$/.test(g))) return groups.join('')
  }
  return text
}
// These source cells preserve the exact XML decimal as text. Group their digits
// without converting through a JavaScript number or changing identifying fields.
export function displayOriginalCell(key: string, value: string): string {
  if (key === 'MCNNUMEDOC') return documentNumber(value)
  if (key !== 'MCNCANTID' && key !== 'MCNPARCI_O') return value
  return formatCanonicalNumber(value)
}
export function displayDate(value: string | null): string {
  if (!value) return 'Sin verificar'
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value)
  return match ? `${match[3]}/${match[2]}/${match[1]}` : value
}
export function reportCells(row: RmfcRow): string[] {
  return [displayDate(row.date), row.client || 'Sin verificar', row.product || row.productCode || 'Sin verificar',
    row.op || 'Sin verificar', row.documentType || 'Sin verificar', documentNumber(row.documentNumber) || 'Sin verificar',
    displayNumber(row.quantity), displayNumber(row.partial), row.balance]
}
export function relevantSources(all: readonly RmfcSourceRow[], ids: readonly string[]): RmfcSourceRow[] {
  const selected = new Set(ids); return all.filter(row => selected.has(row.id))
}
export function candidateHistory(all: readonly RmfcHistoryEntry[], ids: readonly string[], allHistory = false, search = '') {
  const selected = new Set(ids), query = search.trim().toLocaleUpperCase('es-CO')
  return all.filter(row => (allHistory || selected.has(row.id)) && (!query || [row.op, row.client, row.reference, row.productCode, row.product].some(value => value.toLocaleUpperCase('es-CO').includes(query))))
}
export function optionalNumber(value: string): number | null { return value.trim() === '' ? null : Number(value) }

export function documentPairs(row: RmfcRow) {
  return row.documents?.length ? row.documents : [
    { rowId: row.id, documentType: row.documentType, documentNumber: documentNumber(row.documentNumber) },
    { rowId: null, documentType: '', documentNumber: '' },
  ]
}
