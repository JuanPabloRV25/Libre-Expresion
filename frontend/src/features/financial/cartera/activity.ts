import { getJson, mutateForm, putJson } from '../../../api/httpClient'
import type { Cut } from './cartera'

export const collectionStatuses = ['Sin gestión', 'Contactado', 'Compromiso de pago', 'En revisión', 'Cerrado']
export interface MailTarget { nit?: string; advisorId?: string }
export interface PreparedEmail {
  requestId: string; target: string; subject: string; body: string; attachment: string
  amounts: { count: number; total: number }
}
export interface MailEntry {
  id: string; target: string; to: string; copy?: string; subject: string; body: string
  attachments: { name: string; sha256: string }[]; status: string; startedAt: string; completedAt?: string
}
export interface TrackingEntry { id: string; status: string; note?: string; recordedAt: string }
export interface Metrics {
  cut: Cut
  amounts: { bands: number[]; overdue: number; total: number; count: number }
  overdueDocuments: number
  sentCommunications: number
  clients: MetricGroup[]
  advisors: MetricGroup[]
}
export interface MetricGroup { key: string; title: string; total: number; overdue: number; rows: number }

function cut(id: string) { return '/financial/cartera/cuts/' + encodeURIComponent(id) }
const dateTime = Intl.DateTimeFormat('es-CO', { dateStyle: 'short', timeStyle: 'short', timeZone: 'America/Bogota' })
export const activityDate = (value: string) => dateTime.format(new Date(value))

export const activity = {
  preview(id: string, target: MailTarget) {
    const params: Record<string, string> = target.nit ? { nit: target.nit } : { advisorId: target.advisorId ?? '' }
    return getJson<PreparedEmail>(cut(id) + '/communications/preview?' + new URLSearchParams(params))
  },
  send(id: string, value: MailTarget & { requestId: string; to: string; copy: string; subject: string; body: string }, pdf?: File) {
    const form = new FormData()
    form.append('message', JSON.stringify(value))
    if (pdf) form.append('managerPdf', pdf)
    return mutateForm<MailEntry>('POST', cut(id) + '/communications', form)
  },
  emails: (id: string, page: number) => getJson<MailEntry[]>(cut(id) + '/communications?page=' + page),
  statuses: (id: string, signal?: AbortSignal) => getJson<{ rowId: number; status: string }[]>(cut(id) + '/statuses', signal),
  tracking: (id: string, row: number, page: number) => getJson<TrackingEntry[]>(cut(id) + '/rows/' + row + '/tracking?page=' + page),
  update: (id: string, row: number, previousId: string | null, status: string, note: string) =>
    putJson<TrackingEntry>(cut(id) + '/rows/' + row + '/tracking', { previousId, status, note }),
  metrics: (id: string, signal?: AbortSignal) => getJson<Metrics>(cut(id) + '/metrics', signal),
}
