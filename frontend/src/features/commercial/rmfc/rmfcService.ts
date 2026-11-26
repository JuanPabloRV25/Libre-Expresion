import { getJson, mutateForm, putJson } from '../../../api/httpClient'
import type { RmfcHistoryEntry, RmfcReport, RmfcReportSummary, RmfcReconciliationPlan, SaveRmfcRequest } from './types'
import type { RemotePage } from '../../../composables/useRemotePage'
const base = '/commercial/rmfc'
export const rmfcService = {
  list: () => getJson<RmfcReportSummary[]>(base),
  page: (search = '', page = 1, pageSize = 5, signal?: AbortSignal) => getJson<RemotePage<RmfcReportSummary>>(`${base}/page?${new URLSearchParams({ search, page: String(page), pageSize: String(pageSize) })}`, signal),
  get: (id: string) => getJson<RmfcReport>(`${base}/${id}`),
  workspace: (id: string, signal?: AbortSignal) => getJson<RmfcReport>(`${base}/${id}/workspace`, signal, 'no-store'),
  historyPage: (report: RmfcReport, search = '', page = 1, pageSize = 5, signal?: AbortSignal, ids?: string[], candidateRowId?: string) => getJson<RemotePage<RmfcHistoryEntry>>(`${base}/${report.id}/history/page?${new URLSearchParams({ version: String(report.version), search, page: String(page), pageSize: String(pageSize), ...(ids ? { ids: ids.join(',') } : {}), ...(candidateRowId ? { candidateRowId } : {}) })}`, signal),
  create: (file: File) => { const form = new FormData(); form.set('file', file); return mutateForm<RmfcReport>('POST', base, form) },
  save: (id: string, request: SaveRmfcRequest) => putJson<RmfcReport>(`${base}/${id}?compact=true`, request),
  previewReconciliation: (id: string, version: number, file: File) => { const form = new FormData(); form.set('file', file); form.set('version', String(version)); return mutateForm<RmfcReconciliationPlan>('POST', `${base}/${id}/reconciliation/preview`, form) },
  reconcile: (id: string, version: number, token: string, file: File) => { const form = new FormData(); form.set('file', file); form.set('version', String(version)); form.set('token', token); return mutateForm<RmfcReport>('POST', `${base}/${id}/reconciliation`, form) },
  previewOpReconciliation: (id: string, version: number, source: File | string) => { const form = new FormData(); form.set(source instanceof File ? 'file' : 'sourceId', source); form.set('version', String(version)); return mutateForm<RmfcReconciliationPlan>('POST', `${base}/${id}/reconciliation/ops/preview`, form) },
  reconcileOps: (id: string, version: number, token: string, source: File | string) => { const form = new FormData(); form.set(source instanceof File ? 'file' : 'sourceId', source); form.set('version', String(version)); form.set('token', token); return mutateForm<RmfcReport>('POST', `${base}/${id}/reconciliation/ops`, form) },
}
