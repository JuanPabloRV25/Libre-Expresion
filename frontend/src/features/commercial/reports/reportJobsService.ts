import { getBlob, getJson, mutateForm, postJson } from '../../../api/httpClient'

export type FileJobKind = 'sales-prepare' | 'ops-import' | 'rmfc-prepare' | 'trafico-infoprod' | 'trafico-remisiones' | 'trafico-ops'
export type ExportJobKind = 'sales-export' | 'sales-export-draft' | 'ops-export' | 'trafico-export' | 'control-export'
export interface ReportJob {
  id: string
  kind: FileJobKind | ExportJobKind | 'trafico-apply' | 'control-prepare' | 'control-apply'
  status: 'Pending' | 'Running' | 'Completed' | 'Failed' | 'Cancelled'
  progress: number
  resultReportId?: string | null
  error?: string | null
  message?: string | null
  downloadUrl?: string | null
  createdAt: string
  updatedAt: string
}
const base = '/commercial/report-jobs'
export const reportJobsService = {
  file: (kind: FileJobKind, file: File, requestKey: string) => {
    const body = new FormData(); body.set('kind', kind); body.set('file', file); body.set('requestKey', requestKey)
    return mutateForm<ReportJob>('POST', base, body)
  },
  export: (kind: ExportJobKind, requestKey: string, reportId?: string, version?: number) => postJson<ReportJob>(`${base}/export`, { kind, requestKey, ...(reportId ? { reportId } : {}), ...(version !== undefined ? { version } : {}) }),
  applyTrafico: (batchId: string, version: number, requestKey: string) => postJson<ReportJob>(`/commercial/trafico/batches/${batchId}/apply`, { version, requestKey }),
  prepareControl: (selection: { rmfcIds: string[]; monthlyIds: string[] }, requestKey: string) => postJson<ReportJob>('/commercial/control-ventas/prepare', { selection, requestKey }),
  applyControl: (id: string, version: number, requestKey: string) => postJson<ReportJob>(`/commercial/control-ventas/previews/${id}/apply`, { version, requestKey }),
  get: (id: string, signal?: AbortSignal) => getJson<ReportJob>(`${base}/${id}`, signal),
  byRequest: (requestKey: string, signal?: AbortSignal) => getJson<ReportJob>(`${base}/by-request/${requestKey}`, signal),
  cancel: (id: string) => postJson<ReportJob>(`${base}/${id}/cancel`),
  result: (id: string, signal?: AbortSignal) => getBlob(`${base}/${id}/result`, signal),
}

export function reportJobActive(job: ReportJob | null) { return job?.status === 'Pending' || job?.status === 'Running' }
export async function downloadReportJobResult(job: ReportJob, filename: string) {
  const blob = await reportJobsService.result(job.id)
  const url = URL.createObjectURL(blob), link = document.createElement('a')
  link.href = url; link.download = filename; link.click()
  setTimeout(() => URL.revokeObjectURL(url), 1500)
}
export { requestKey } from '../../../utils/requestKey'
