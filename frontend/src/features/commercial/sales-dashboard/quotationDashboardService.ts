import { API_BASE_URL, getJson, mutateForm, postJson } from '../../../api/httpClient'
import type { RemotePage } from '../../../composables/useRemotePage'
export interface QuoteBreakdown { name: string; count: number }
export interface QuoteSource { id: string; name: string; sha256: string; importedAt: string; version: number }
export interface QuoteMetrics { quotations: number; sourceRows: number; clients: number; pending: number; unsent: number; converted: number; rejected: number; approved: number; other: number; conflicting: number; conversion: number | null; overdue: number; approvedValue: number | null; missingApprovedValues: number }
export interface QuoteRecord { key: string; number: string; registered: string; expires: string | null; status: string; statusGroup: string; client: string; advisor: string; type: string; products: string[]; references: string[]; ops: string[]; causes: string[]; authors: string[]; lines: string[]; clientStates: string[]; clientReasons: string[]; externalNumbers: string[]; approvedValue: number | null; conflicting: boolean; sourceRows: number }
export interface QuoteLine { sheet: string; row: number; cells: string[]; registered: string; expires: string | null; qualified: string | null; options: { quantity: number | null; unitValue: number | null; total: number | null }[]; approvedValue: number | null }
export interface QuoteRead { month: string; fingerprint: string; source: QuoteSource | null; readAt: string; metrics: QuoteMetrics | null; states: QuoteBreakdown[]; daily: { date: string; count: number }[]; advisors: QuoteBreakdown[]; products: QuoteBreakdown[]; clients: QuoteBreakdown[]; types: QuoteBreakdown[]; causes: QuoteBreakdown[]; authors: QuoteBreakdown[]; lines: QuoteBreakdown[]; options: { option: number; rows: number; quotations: number; total: number | null; missing: number }[] }
export interface QuoteImportPreview { fileName: string; sha256: string; fingerprint: string; rows: number; quotations: number; months: { month: string; rows: number; quotations: number; currentVersion: number }[] }
export interface QuoteQuery { month: string; fingerprint: string; page: number; dimension?: string; value?: string; search?: string; key?: string }
const base = '/commercial/quotation-dashboard'
const form = (file: File, fingerprint?: string) => { const data = new FormData(); data.set('file', file); if (fingerprint) data.set('fingerprint', fingerprint); return data }
export const quotationDashboardService = {
  get: (month: string, signal?: AbortSignal) => getJson<QuoteRead>(`${base}?${new URLSearchParams({ month })}`, signal),
  records: (query: QuoteQuery) => postJson<RemotePage<QuoteRecord>>(`${base}/records`, query),
  lines: (query: QuoteQuery) => postJson<RemotePage<QuoteLine>>(`${base}/lines`, query),
  preview: (file: File) => mutateForm<QuoteImportPreview>('POST', `${base}/preview`, form(file)),
  import: (file: File, fingerprint: string) => mutateForm<{ alreadyApplied: boolean; months: string[] }>('POST', `${base}/import`, form(file, fingerprint)),
  original: (source: QuoteSource) => `${API_BASE_URL}${base}/sources/${source.id}`,
}
