import { getJson, putJson } from '../../../api/httpClient'
import type { RemotePage } from '../../../composables/useRemotePage'

export interface TraficoValues { client: string; reference: string; productCode: string; executive: string; delivery: string | null; agreedDelivery?: string | null; quantity: number | null; unitPrice: number | null; orderValue: number | null; managerIngress: string | null }
export interface TraficoScheduleTiming { asOf: string; firstClosedOn: string | null; transitBusinessDays: number | null; agreedBusinessDays: number | null; state: string; message: string }
export interface TraficoDeliveryTiming { asOf: string; closedOn: string | null; plannedBusinessDays: number | null; elapsedBusinessDays: number | null; remainingBusinessDays: number | null; overdueBusinessDays: number | null; state: string; message: string }
export interface TraficoRow { displayStatus?: string; sourceStatus?: string; id: string; op: string; version: number; ingressDate: string; status: string; observation: string; updatedAt: string; values: TraficoValues; timing?: TraficoDeliveryTiming | null; schedule?: TraficoScheduleTiming | null; manualFields?: string[] }
export interface TraficoFact { sourceStatus?: string; orderValue?: number | null; managerIngress?: string | null; delivery?: string | null; original?: Record<string, string>; op: string; file: string; sheet: string; row: number; client: string; nit: string; reference: string; productCode: string; executive: string; quantity: number | null; unitPrice: number | null; remission: string; remissionDate: string | null; remissionValue: number | null; invoice: string; invoiceDate: string | null; invoiceValue: number | null }
export interface TraficoStatusGroup { id: string; name: string; statuses: string[] }
export interface TraficoDetail { entry: TraficoRow; statuses: string[]; statusGroups: TraficoStatusGroup[]; sources: Record<string, TraficoFact[]>; sourceCounts: Record<string, number>; canEdit: boolean; sourceValues?: TraficoValues; deliveryOrigin?: { file: string; sourceSha256: string; sheet: string; rows: number[] } | null }
export interface TraficoEvent { id: string; occurredAt: string; actor: string; ingressDate: string; status: string; observation: string; version: number; values?: TraficoValues; changedFields?: string[] }
export interface TraficoPreview { op: string; action: string; partCount: number }
export interface TraficoBatch { id: string; kind: string; fileName: string; state: string; version: number; sourceRows: number; ignoredRows: number; newOrders: number; updatedOrders: number; unchangedOrders: number; totalOrders: number }
export interface TraficoSave { version: number; ingressDate: string; status: string; observation: string; edits?: { fields: string[]; values: TraficoValues }; restoreSource?: boolean }
export interface TraficoSourceSummary { fileName: string; sourceThrough: string | null; sourceRows: number; sourceOrders: number; trackedSourceOrders: number; pendingOrders: number; pendingRows: number; duplicateRows: number; statuses: { status: string; orders: number }[] }
export interface TraficoSourceIssue { op: string; reason: string; rows: TraficoFact[] }
const base = '/commercial/trafico'
export const traficoService = {
  sourceSummary: () => getJson<TraficoSourceSummary | null>(`${base}/source-summary`),
  sourceIssues: (page = 1) => getJson<RemotePage<TraficoSourceIssue>>(`${base}/source-issues?page=${page}&pageSize=10`),
  statusGroups: () => getJson<TraficoStatusGroup[]>(`${base}/status-groups`),
  page: (filters: { search: string; status: string; statusGroup?: string; sourceStatus?: string; displayStatuses?: string[]; from: string; to: string }, page: number, pageSize: number, signal?: AbortSignal) => {
    const query = new URLSearchParams({ page: String(page), pageSize: String(pageSize) })
    for (const [key, value] of Object.entries(filters)) { if (Array.isArray(value)) for (const item of value) query.append(key, item); else if (value) query.set(key, value) }
    return getJson<RemotePage<TraficoRow>>(`${base}/?${query}`, signal)
  },
  get: (id: string) => getJson<TraficoDetail>(`${base}/${id}`),
  source: (id: string, kind: string, page = 1) => getJson<RemotePage<TraficoFact>>(`${base}/${id}/sources/${encodeURIComponent(kind)}?page=${page}&pageSize=20`),
  save: (id: string, value: TraficoSave) => putJson<TraficoRow>(`${base}/${id}`, value),
  history: (id: string, page = 1) => getJson<RemotePage<TraficoEvent>>(`${base}/${id}/history?page=${page}&pageSize=10`),
  batch: (id: string) => getJson<TraficoBatch>(`${base}/batches/${id}`),
  preview: (id: string, page = 1) => getJson<RemotePage<TraficoPreview>>(`${base}/batches/${id}/preview?page=${page}&pageSize=20`),
}
