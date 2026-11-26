export interface RmfcSourceRow {
  id: string; excelRow: number; sheet: string; sourceCells: Record<string, string>
  mcnVincula: string | null; vinNombre: string | null; mcnProduct: string | null; proNombre: string | null
  mcnFecha: string | null; mcnTipoDoc: string | null; mcnNumeDoc: string | null
  mcnCantid: number | null; mcnParciO: number | null
}
export interface RmfcHistoryEntry {
  id: string; revision: number; op: string; client: string; nit: string
  reference: string; productCode: string; product: string
}
export interface RmfcFinding {
  id: string; rowId: string; field: string; code: string; message: string; sourceRowIds: string[]; retainedId?: string | null
}
export interface RmfcDocument { rowId: string | null; documentType: string; documentNumber: string; reason?: string | null }
export interface RmfcRelatedDocument { rowId: string; linkedRowId: string | null; documentType: string; documentNumber: string }
export interface RmfcRow {
  documents?: RmfcDocument[]
  id: string; sourceRowIds: string[]; date: string | null; client: string; productCode: string; product: string
  op: string; selectedHistoryId: string | null; documentType: string; documentNumber: string
  quantity: number | null; partial: number | null; balance: string; candidateIds: string[]; findings: RmfcFinding[]
}
export interface RmfcRetainedDecision { id: string; rowId: string; field: string; value: string; reason: string; sourceRowIds: string[]; reviewed: boolean }
export interface RmfcReportSummary { id: string; name: string; version: number; updatedAt: string; totalRows: number; totalPending: number }
export interface RmfcReport {
  referenceSources?: { id: string; fileName: string; sha256: string; sheet: string; appliedAt: string; linkedRecords: number }[]
  unlinkedDocuments?: RmfcDocument[]
  historySnapshotId?: string | null
  id: string; name: string; version: number; updatedAt: string; sourceFile: string
  sourceRows: RmfcSourceRow[]; history: RmfcHistoryEntry[]; rows: RmfcRow[]; findings: RmfcFinding[]
  retainedDecisions: RmfcRetainedDecision[]; totalPending: number; canEdit: boolean; canRefreshOpMatches?: boolean
}
export interface SaveRmfcRequest {
  version: number; action: 'source' | 'op' | 'quantity' | 'balance' | 'row' | 'documents' | 'dismissRetained' | 'matchOps'
  relatedDocument?: RmfcRelatedDocument
  rowValues?: RmfcEditableRow; rowFields?: string[]
  rowId?: string; sourceRowId?: string; sourceValues?: RmfcSourceRow
  sourceFields?: string[]
  historyId?: string; quantity?: number; balance?: string
  retainedId?: string
}
export type RmfcEditableRow = Pick<RmfcRow, 'date' | 'client' | 'product' | 'op' | 'selectedHistoryId' | 'documentType' | 'documentNumber' | 'quantity' | 'partial' | 'balance'>
export interface RmfcReconciliationPlan {
  version: number; fileName: string; sha256: string; sheet: string; token: string; totalRows: number; preserved: number; matched: number
  links: { rowId: string; documentType: string; documentNumber: string; client: string; product: string; relatedType: string; relatedNumber: string }[]
  unresolved: { rowId: string; documentNumber: string; reason: string }[]; warnings: string[]
  changedRows: number
  ops?: {
    links: { rowId: string; documentType: string; documentNumber: string; client: string; product: string; op: string }[]
    unresolved: { rowId: string; documentNumber: string; reason: string }[]
  }
}
