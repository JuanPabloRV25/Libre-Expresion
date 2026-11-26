import { getJson, putJson } from '../../../api/httpClient'
import type { RemotePage } from '../../../composables/useRemotePage'
import type { TraficoValues } from '../trafico/traficoService'
export interface ControlSelection { rmfcIds: string[]; monthlyIds: string[] }
export interface ControlSource { id: string; kind: string; name: string; version: number }
export interface Forecast { month: string; amount: number | null }
export interface SourcePlan { month: string; amount: number | null; pending: number | null; sheet: string; rows: number[]; issue: string | null }
export interface Calculated { ingressDate: string | null; values: TraficoValues; invoices: string[]; months: string[]; invoiced: number | null; pending: number | null; pendingQuantity: number | null; notes: string[]; inTraffic: boolean; sourcePlans?: SourcePlan[] }
export interface ControlRow { id: string; op: string; version: number; status: string; observation: string; forecast: Forecast[]; calculated: Calculated; updatedAt: string }
export interface ControlInfo { id: string | null; version: number; updatedAt: string | null; selection: ControlSelection; sources: ControlSource[]; summary: { status: string; orders: number; pending: number; withoutAmount: number }[]; statuses: string[]; canRebuild?: boolean; rebuildMessage?: string | null }
export interface ControlPreview { id: string; version: number; state: string; createdAt: string; newOrders: number; updatedOrders: number; unchangedOrders: number; unassignedDocuments: number; sources: ControlSource[] }
export interface ControlPreviewRow { op: string; action: string; notes: string[] }
export interface ControlDocument { reportId: string; reportName: string; rowKey: string; op: string; type: string; number: string; date: string | null; client: string; product: string; quantity: number | null; amount: number | null; balance: string }
export interface ControlEvent { id: string; actor: string; at: string; version: number; status: string; observation: string; forecast: Forecast[] }
const base = '/commercial/control-ventas'
export const controlService = {
  info: () => getJson<ControlInfo>(`${base}/info`),
  page: (filters: { search: string; status: string; month: string }, page: number, pageSize: number, signal?: AbortSignal) => {
    const query = new URLSearchParams({ page: String(page), pageSize: String(pageSize) })
    for (const [key, value] of Object.entries(filters)) if (value) query.set(key, value)
    return getJson<RemotePage<ControlRow>>(`${base}/?${query}`, signal)
  },
  get: (id: string) => getJson<{ entry: ControlRow; canEdit: boolean }>(`${base}/${id}`),
  save: (id: string, value: { version: number; status: string; observation: string; forecast: Forecast[] }) => putJson<ControlRow>(`${base}/${id}`, value),
  documents: (id: string, page = 1) => getJson<RemotePage<ControlDocument>>(`${base}/${id}/documents?page=${page}&pageSize=20`),
  history: (id: string, page = 1) => getJson<RemotePage<ControlEvent>>(`${base}/${id}/history?page=${page}&pageSize=10`),
  preview: (id: string) => getJson<ControlPreview>(`${base}/previews/${id}`),
  previewRows: (id: string, page = 1) => getJson<RemotePage<ControlPreviewRow>>(`${base}/previews/${id}/rows?page=${page}&pageSize=20`),
}
