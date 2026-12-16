import { getBlob, getJson, mutateForm, postJson, putJson } from '../../../api/httpClient'

export interface Source { id: string; name: string; hash: string; kinds: string[] }
export interface Origin { fileId: string; sheet: string; row: number }
export interface Band { line: string; credit: boolean; minimum: number; onTime: number; early: number; late: number; final: number }
export interface Advisor { name: string; aliases: string[]; target: number; chief: boolean; bands: Band[] }
export interface Settings { advisors: Advisor[] }
export interface Decision {
  key: string; action: string; reason: string; advisor?: string; line?: string
  receivable?: number; adjustedCollection?: number; settledOn?: string; credit?: boolean
}
export interface Review {
  key: string; kind: string; label: string; detail: string; blocking: boolean
  origins: Origin[]; decision: Decision | null
}
export interface Totals {
  advisor: string; sales: number; commercialSales: number | null; target: number | null
  attainment: number | null; collections: number; commission: number; chiefCommission: number
}
export interface Receipt { receipt: string; collected: string; amount: number; receiptDetail: string; origin: Origin }
export interface Sale {
  sale: { type: string; number: string; day: string; project: string; account: string; customer: string; debits: number; credits: number; origin: Origin }
  advisor: string | null; line: string | null; state: string
}
export interface Invoice {
  invoiceKey: string; invoice: string; customer: string; nit: string | null; advisor: string | null; line: string | null
  issued: string; due: string; paidOn: string | null; term: number; credit: boolean | null; tax: number | null; daysLate: number | null
  sale: number; collected: number; receivable: number | null; balance: number | null; attainment: number | null
  rate: number | null; commission: number; chiefCommission: number; state: string; rule: string | null; receipts: Receipt[]
}
export interface Calculation { totals: Totals[]; sales: Sale[]; lines: Invoice[]; reviews: Review[]; ready: boolean; sources: Source[] }
export interface Period {
  month: string; version: string; status: string; complete: boolean; settings: Settings
  files: Source[]; calculation: Calculation | null; history: { at: string; actor: string; action: string; detail: string | null }[]
}
export interface UploadPreview {
  month: string; version: string; status: string; exists: boolean; fingerprint: string
  firstDay: string; lastDay: string; salesCount: number; receiptCount: number
}
export interface CommissionRecipient { userId: string; name: string; advisor: string; delivered: boolean }
export interface CommissionNotice { id: string; month: string; sentAt: string; read: boolean }
export interface PersonalResult {
  month: string; summary: Omit<Totals, 'chiefCommission'>; bands: Band[];
  invoices: Pick<Invoice, 'invoice' | 'customer' | 'line' | 'paidOn' | 'collected' | 'rate' | 'commission' | 'state'>[];
  sales: { document: string; day: string; customer: string; line: string | null; net: number; state: string }[];
}
type Command = 'calculate' | 'submit' | 'approve' | 'return'

const base = '/financial/commissions/periods'
const period = (month: string) => base + '/' + encodeURIComponent(month)
const monthFormat = new Intl.DateTimeFormat('es-CO', { month: 'long', year: 'numeric', timeZone: 'UTC' })

export const commissionReviewChanged = 'commission-review-changed'
export function monthLabel(month: string) {
  const date = new Date(`${month.slice(0, 7)}-01T00:00:00Z`)
  const label = monthFormat.format(date)
  return label.charAt(0).toLocaleUpperCase('es-CO') + label.slice(1)
}

export function periodLabel(month: string) {
  const first = new Date(`${month.slice(0, 7)}-01T00:00:00Z`)
  const last = new Date(first)
  last.setUTCMonth(last.getUTCMonth() + 1, 0)
  return `1 al ${last.getUTCDate()} de ${monthFormat.format(first)}`
}

function uploadForm(files: File[]) {
  const form = new FormData()
  files.forEach(file => form.append('files', file))
  return form
}

export const commissions = {
  periods: () => getJson<string[]>(base),
  pendingReviews: (signal: AbortSignal) => getJson<string[]>('/financial/commissions/reviews/pending', signal),
  period: (month: string) => getJson<Period>(period(month)),
  advisorSuggestions: (month: string, signal: AbortSignal) => getJson<string[]>(period(month) + '/advisor-suggestions', signal),
  previewUpload(files: File[]) {
    return mutateForm<UploadPreview>('POST', '/financial/commissions/imports/preview', uploadForm(files))
  },
  upload(preview: UploadPreview, files: File[]) {
    const form = uploadForm(files)
    form.set('version', preview.version)
    form.set('fingerprint', preview.fingerprint)
    return mutateForm<Period>('POST', period(preview.month.slice(0, 7)) + '/excel', form)
  },
  rules: (month: string, version: string, settings: Settings) => putJson<Period>(period(month) + '/rules', { version, settings }),
  review: (month: string, version: string, decision: Decision) => putJson<Period>(period(month) + '/review', { version, decision }),
  command: (month: string, version: string, name: Command, reason?: string) =>
    postJson<Period>(period(month) + '/' + name, { version, reason }),
  excel: (month: string, advisor?: string) =>
    getBlob(period(month) + '/excel' + (advisor ? '?' + new URLSearchParams({ advisor }) : '')),
  recipients: (month: string) => getJson<CommissionRecipient[]>(period(month) + '/recipients'),
  deliver: (month: string, version: string, recipients: string[]) =>
    postJson<CommissionRecipient[]>(period(month) + '/deliveries', { version, recipients }),
}

const inbox = '/profile/commission-notices'
export const commissionInbox = {
  list: (signal: AbortSignal) => getJson<CommissionNotice[]>(inbox, signal),
  detail: (id: string, signal: AbortSignal) => getJson<PersonalResult>(inbox + '/' + encodeURIComponent(id), signal),
  read: (id: string) => postJson<boolean>(inbox + '/' + encodeURIComponent(id) + '/read'),
}
