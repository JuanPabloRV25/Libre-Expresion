import { getJson, putJson } from '../../../api/httpClient'
import type { RemotePage } from '../../../composables/useRemotePage'
import type { ControlRow } from '../sales-control/controlService'
import type { TraficoDeliveryTiming } from '../trafico/traficoService'
import type { DashboardDraft } from './dashboardPresentation'

export interface DashboardSettings extends DashboardDraft { month: string; updatedAt: string | null; sourceConfigurationIssue?: string | null }
export interface DashboardSource { id: string; name: string; version: number; updatedAt: string; dataThrough?: string | null; pendingReviewCases?: number }
export interface DashboardAmount { value: number | null; knownSubtotal: number; missingCount: number; complete: boolean; knownCount?: number | null }
export interface DashboardMetrics { salesTotal: DashboardAmount; complianceBase: DashboardAmount; target: number | null; compliance: number | null; difference: number | null; pending: DashboardAmount; forecast: DashboardAmount; closureProjected: number | null; inProgress?: DashboardAmount | null; closureEstimate?: DashboardAmount | null }
export interface DashboardMatrixCell { seller: string; line: string; salesTotal: DashboardAmount; complianceBase: DashboardAmount; rows: number }
export interface DashboardBreakdown { name: string; rows: number; salesTotal: DashboardAmount; complianceBase: DashboardAmount; target: number | null; compliance: number | null }
export interface DashboardState { status: string; orders: number; pending: DashboardAmount }
export interface DashboardWarning { code: string; message: string; count: number }
export interface DashboardDay { date: string; amount: DashboardAmount }
export interface DashboardTrafficRow { id: string; op: string; ingressDate: string; delivery: string | null; status: string; timing: TraficoDeliveryTiming }
export interface DashboardTraffic { scope?: string; sourceSummary?: import('../trafico/traficoService').TraficoSourceSummary | null; sourceStatuses?: { status: string; orders: number }[]; sourceThrough?: string | null; asOf: string; total: number; delivered: number; cancelled: number; active: number; overdue: number; dueSoon: number; withoutDelivery: number; invalidDates: number; distribution: { code: string; name: string; orders: number }[]; attention: DashboardTrafficRow[] }
export interface DashboardView { automaticSources?: boolean; availableMonths?: string[]; sourceScenario?: { month: string; salesBase: number; forecast: number; closure: number; sheet: string; cells: string[] } | null; daily?: DashboardDay[]; traffic?: DashboardTraffic | null; fingerprint: string; readAt: string; month: string; sources: DashboardSource[]; metrics: DashboardMetrics; sellers: DashboardBreakdown[]; lines: DashboardBreakdown[]; states: DashboardState[]; warnings: DashboardWarning[]; salesRows: number; controlRows: number; hasControl: boolean; controlSourcesCurrent: boolean; canProject: boolean; controlUpdatedAt: string | null }
export interface DashboardRead { settings: DashboardSettings; view: DashboardView & { matrix?: DashboardMatrixCell[]; sourceThrough?: string | null } }
export interface DashboardSale { reportId: string; reportName: string; rowKey: string; documentType: string; number: string; date: string | null; client: string; op: string; line: string; seller: string; amount: number | null; isRemission: boolean }
export interface DashboardFact { sale: DashboardSale; included: boolean; inComplianceBase: boolean; reason: string; provenance: { reportId: string; reportName: string; rowKey: string }[] }
export interface DashboardControl { row: ControlRow; forecastAmount: number | null; forecastValid: boolean; reason: string }

const base = '/commercial/sales-dashboard'
export const dashboardService = {
  get: (month: string, signal?: AbortSignal) => getJson<DashboardRead>(`${base}?${new URLSearchParams({ month, automatic: 'true' })}`, signal),
  settings: (month: string, signal?: AbortSignal) => getJson<DashboardSettings>(`${base}/settings?${new URLSearchParams({ month })}`, signal),
  save: (month: string, value: DashboardDraft) => putJson<DashboardSettings>(`${base}/settings?${new URLSearchParams({ month })}`, value),
  sales: (month: string, fingerprint: string, seller = '', line = '', page = 1, pageSize = 10, signal?: AbortSignal, day = '') => {
    const query = new URLSearchParams({ month, fingerprint, page: String(page), pageSize: String(pageSize), automatic: 'true' })
    if (seller) query.set('seller', seller)
    if (line) query.set('line', line)
    if (day) query.set('day', day)
    return getJson<RemotePage<DashboardFact>>(`${base}/sales?${query}`, signal)
  },
  control: (month: string, fingerprint: string, page = 1, pageSize = 10, signal?: AbortSignal, status = '') => {
    const query = new URLSearchParams({ month, fingerprint, page: String(page), pageSize: String(pageSize), automatic: 'true' })
    if (status) query.set('status', status)
    return getJson<RemotePage<DashboardControl>>(`${base}/control?${query}`, signal)
  },
}
