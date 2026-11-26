import { API_BASE_URL, deleteJson, getJson, mutateForm, postJson, putJson } from '../../../api/httpClient'
import type { CommercialOrderInput, ProductionOrderDetail, ProductionOrderReviewer, ProductionOrderInput, ProductionOrderStatus, ProductionOrderSummary, ProductionOrderRevision, QuotationPreview, ExternalDeliveryPreview } from './types'
import type { OrderStatusGroup } from './orderStatusGroups'
import type { RemotePage } from '../../../composables/useRemotePage'

export interface OrderFilters { search?: string; status?: ProductionOrderStatus | ''; statusGroup?: OrderStatusGroup; assignedToMe?: boolean }

function list(filters: OrderFilters = {}) {
  const params = new URLSearchParams()
  if (filters.search?.trim()) params.set('search', filters.search.trim())
  if (filters.status) params.set('status', filters.status)
  if (filters.assignedToMe) params.set('assignedToMe', 'true')
  return getJson<ProductionOrderSummary[]>(`/commercial/production-orders${params.size ? `?${params}` : ''}`)
}

export const productionOrdersService = {
  list,
  page: async (filters: OrderFilters, page = 1, pageSize = 25, signal?: AbortSignal): Promise<RemotePage<ProductionOrderSummary>> => {
    const params = new URLSearchParams({ page: String(page), pageSize: String(pageSize) })
    if (filters.search?.trim()) params.set('search', filters.search.trim())
    if (filters.status) params.set('status', filters.status)
    if (filters.statusGroup) params.set('statusGroup', filters.statusGroup)
    if (filters.assignedToMe) params.set('assignedToMe', 'true')
    const result = await getJson<Omit<RemotePage<ProductionOrderSummary>, 'totalCount'> & { totalItems: number }>(`/commercial/production-orders/page?${params}`, signal)
    return { ...result, totalCount: result.totalItems }
  },
  get: (id: string) => getJson<ProductionOrderDetail>(`/commercial/production-orders/${id}`),
  createRevision: (id: string, version: number) => postJson<ProductionOrderDetail>(`/commercial/production-orders/${id}/versions`, { version }),
  revisions: (id: string) => getJson<ProductionOrderRevision[]>(`/commercial/production-orders/${id}/versions`),
  revisionPdfUrl: (id: string, revision: number) => `${API_BASE_URL}/commercial/production-orders/${id}/versions/${revision}/pdf`,
  revisionExcelUrl: (id: string, revision: number) => `${API_BASE_URL}/commercial/production-orders/${id}/versions/${revision}/excel`,
  revisionDocumentUrl: (id: string, revision: number, documentId: string) => `${API_BASE_URL}/commercial/production-orders/${id}/versions/${revision}/documents/${documentId}`,
  reviewers: (id: string) => getJson<ProductionOrderReviewer[]>(`/commercial/production-orders/${id}/reviewers`),
  create: (input: CommercialOrderInput) => postJson<ProductionOrderDetail>('/commercial/production-orders', input),
  updateCommercial: (id: string, input: CommercialOrderInput) => putJson<ProductionOrderDetail>(`/commercial/production-orders/${id}/commercial`, input),
  previewQuotation: (file: File) => mutateForm<QuotationPreview>('POST', '/commercial/production-orders/quotation-preview', fileForm(file)),
  importQuotation: (file: File, itemIndex: number, optionIndex: number, commercial: CommercialOrderInput, relatedOrderId?: string) => mutateForm<ProductionOrderDetail>('POST', '/commercial/production-orders/import-quotation', fileForm(file, { itemIndex, optionIndex, commercial: JSON.stringify(commercial), ...(relatedOrderId ? { relatedOrderId } : {}) })),
  replaceQuotation: (id: string, version: number, file: File, itemIndex: number, optionIndex: number) => mutateForm<ProductionOrderDetail>('PUT', `/commercial/production-orders/${id}/quotation`, fileForm(file, { version, itemIndex, optionIndex })),
  addDocument: (id: string, version: number, type: 'purchaseOrder' | 'design', file: File) => mutateForm<ProductionOrderDetail>('POST', `/commercial/production-orders/${id}/documents/${type}`, fileForm(file, { version })),
  setDocumentApplicability: (id: string, version: number, type: 'purchaseOrder' | 'design', notApplicable: boolean) => putJson<ProductionOrderDetail>(`/commercial/production-orders/${id}/documents/${type}/applicability`, { version, notApplicable }),
  deleteDocument: (id: string, documentId: string, version: number) => deleteJson<ProductionOrderDetail>(`/commercial/production-orders/${id}/documents/${documentId}?version=${version}`),
  discardDraft: (id: string, version: number) => deleteJson<{ discarded: boolean }>(`/commercial/production-orders/${id}/draft?version=${version}`),
  downloadUrl: (id: string, documentId: string) => `${API_BASE_URL}/commercial/production-orders/${id}/documents/${documentId}`,
  pdfUrl: (id: string) => `${API_BASE_URL}/commercial/production-orders/${id}/pdf`,
  excelUrl: (id: string) => `${API_BASE_URL}/commercial/production-orders/${id}/excel`,
  submitForReview: (id: string, version: number, reviewerUserId: string) => postJson<ProductionOrderDetail>(`/commercial/production-orders/${id}/submit-for-review`, { version, reviewerUserId }),
  externalPreview: (id: string) => getJson<ExternalDeliveryPreview>(`/commercial/production-orders/${id}/external-delivery/preview`),
  approveReview: (id: string, version: number, customerOrderNumber: string, supplierEmails: string[], requestKey: string) => postJson<ProductionOrderDetail>(`/commercial/production-orders/${id}/submit`, { version, customerOrderNumber, supplierEmails, requestKey }),
  retryExternal: (id: string, version: number, supplierEmails: string[], requestKey: string, acknowledgeUncertainDelivery: boolean) => postJson<ProductionOrderDetail>(`/commercial/production-orders/${id}/external-delivery/retry`, { version, supplierEmails, requestKey, acknowledgeUncertainDelivery }),
  returnForCorrection: (id: string, version: number, reason: string) => postJson<ProductionOrderDetail>(`/commercial/production-orders/${id}/return-for-correction`, { version, reason }),
  duplicate: (id: string) => postJson<ProductionOrderDetail>(`/commercial/production-orders/${id}/duplicate`),
  receive: (id: string, version: number) => postJson<ProductionOrderDetail>(`/commercial/production-orders/${id}/receive`, { version }),
  updateProduction: (id: string, input: ProductionOrderInput) => putJson<ProductionOrderDetail>(`/commercial/production-orders/${id}/production`, input),
  complete: (id: string, version: number) => postJson<ProductionOrderDetail>(`/commercial/production-orders/${id}/complete`, { version }),
  cancel: (id: string, version: number, reason: string) => postJson<ProductionOrderDetail>(`/commercial/production-orders/${id}/cancel`, { version, reason }),
}

function fileForm(file: File, values: Record<string, string | number> = {}) {
  const data = new FormData()
  data.append('file', file)
  Object.entries(values).forEach(([key, value]) => data.append(key, String(value)))
  return data
}
