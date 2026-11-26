import { getJson, postJson } from '../../../api/httpClient'
import type { SalesReport } from './types'
import type { RemotePage } from '../../../composables/useRemotePage'

export type TrashKind = 'orders' | 'reports' | 'rows'
export interface TrashTarget { id: string; version: number; label: string }
export interface TrashItem extends TrashTarget { deletedAt?: string | null; reason?: string | null; deletedByUserId?: string | null }
export interface TrashRequest { kind: TrashKind; restore: boolean; items: { id: string; version: number }[]; reportId?: string; reason: string; token?: string }
export interface TrashPreview { token: string; items: TrashItem[]; effects: string[]; affected: number; rowsBefore: number | null; rowsAfter: number | null; amountBefore: number | null; amountAfter: number | null }
export const trashService = {
  list(kind: TrashKind, reportId: string | undefined, search: string, page: number) {
    const query = new URLSearchParams({ page: String(page), pageSize: '10' })
    if (reportId) query.set('reportId', reportId)
    if (search.trim()) query.set('search', search.trim())
    return getJson<RemotePage<TrashItem>>(`/commercial/trash/${kind}?${query}`)
  },
  preview: (request: TrashRequest) => postJson<TrashPreview>('/commercial/trash/preview', request),
  apply: (request: TrashRequest) => postJson<{ affected: number; report: SalesReport | null }>('/commercial/trash/apply', request),
}
