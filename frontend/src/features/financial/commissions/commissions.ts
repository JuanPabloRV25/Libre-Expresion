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
type Command = 'calculate' | 'submit' | 'approve' | 'return'

const base = '/financial/commissions/periods'
const period = (month: string) => base + '/' + encodeURIComponent(month)

export const commissions = {
  periods: () => getJson<string[]>(base),
  period: (month: string) => getJson<Period>(period(month)),
  upload(month: string, version: string, sources: File[]) {
    const form = new FormData()
    form.set('version', version)
    sources.forEach(file => form.append('files', file))
    return mutateForm<Period>('POST', period(month) + '/excel', form)
  },
  rules: (month: string, version: string, settings: Settings) => putJson<Period>(period(month) + '/rules', { version, settings }),
  review: (month: string, version: string, decision: Decision) => putJson<Period>(period(month) + '/review', { version, decision }),
  command: (month: string, version: string, name: Command, reason?: string) =>
    postJson<Period>(period(month) + '/' + name, { version, reason }),
  excel: (month: string, preliminary: boolean, advisor?: string) => {
    const params = new URLSearchParams({ preliminary: String(preliminary) })
    if (advisor) params.set('advisor', advisor)
    return getBlob(period(month) + '/excel?' + params)
  },
}
