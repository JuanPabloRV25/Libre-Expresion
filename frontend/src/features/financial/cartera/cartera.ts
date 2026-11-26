import { getBlob, getJson, mutateForm, postJson, putJson } from '../../../api/httpClient'

export interface Advisor { id: string; name: string; managerCode: string | null; isActive: boolean; version: string }
export interface Row {
  id: number; sheet: string; sourceRow: number; number: string; documentType: string; installment: string
  company: string; documentClass: string
  nit: string; client: string; term: number; start: string; due: string; age: number; managerCode: string
  sourceBalance: number; bands: (number | null)[]; advisorId: string | null; advisor: string | null
  advisorPending: boolean; adjustmentReason: string | null; bandPending: boolean
  overdue: number; total: number; overdueShare: number
}
export interface Cut { id: string; cutDate: string; createdAt: string; sourceName: string }
export interface Preview { cutDate: string; fingerprint: string; rows: Row[] }
export interface Adjustment { rowId: number; advisorId: string; reason: string }
export type AdvisorChange = Omit<Advisor, 'id' | 'version'> & { version: string | null }

const base = '/financial/cartera'
function upload(file: File, path: string, params: Record<string, string> = {}) {
  const form = new FormData()
  form.append('file', file)
  for (const [key, value] of Object.entries(params)) form.append(key, value)
  return { form, path: base + path }
}

export const cartera = {
  cuts: (page: number, signal?: AbortSignal) => getJson<Cut[]>(`${base}/cuts?page=${page}`, signal),
  cut: (id: string, signal?: AbortSignal) => getJson<{ cut: Cut; rows: Row[] }>(`${base}/cuts/${id}`, signal),
  advisors: (showDisabled = false, signal?: AbortSignal) => getJson<Advisor[]>(`${base}/advisors?showDisabled=${showDisabled}`, signal),
  saveAdvisor: (value: AdvisorChange, id?: string) => id
    ? putJson<Advisor>(`${base}/advisors/${id}`, value)
    : postJson<Advisor>(`${base}/advisors`, value),
  preview(file: File) {
    const request = upload(file, '/preview')
    return mutateForm<Preview>('POST', request.path, request.form)
  },
  confirm(file: File, fingerprint: string, adjustments: Adjustment[]) {
    const request = upload(file, '/confirm', { fingerprint, adjustments: JSON.stringify(adjustments) })
    return mutateForm<Cut>('POST', request.path, request.form)
  },
  excel: (id: string, params: Record<string, string> = {}) => getBlob(`${base}/cuts/${id}/excel?${new URLSearchParams(params)}`),
}

export const bandLabels = ['Por vencer', 'Corriente', '1 a 30 · Alta', '31 a 60 · Alta', '61 a 90 · Media', '91+ · Baja', '121 a 360 · Baja']
const moneyFormat = new Intl.NumberFormat('es-CO', { maximumFractionDigits: 2 })
const percentFormat = new Intl.NumberFormat('es-CO', { style: 'percent', maximumFractionDigits: 2 })
export const money = (value: number | null, blank = false) => value === null || (blank && value === 0) ? '' : moneyFormat.format(value)
export const percent = (value: number) => percentFormat.format(value)
export const dateLabel = (date: string) => date.split('-').reverse().join('/')
export const fold = (text: string) => text.normalize('NFD').replace(/\p{M}/gu, '').toLocaleLowerCase('es-CO').trim()
export const errorText = (error: unknown) => error instanceof Error ? error.message : 'No fue posible completar la operación.'

export function totals(rows: Row[]) {
  const bands = bandLabels.map((_, index) => rows.reduce((sum, row) => sum + (row.bands[index] ?? 0), 0))
  return { bands, overdue: bands.slice(2).reduce((a, b) => a + b, 0), total: bands.reduce((a, b) => a + b, 0) }
}

export function saveFile(blob: Blob, name: string) {
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = url
  link.download = name
  link.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}
