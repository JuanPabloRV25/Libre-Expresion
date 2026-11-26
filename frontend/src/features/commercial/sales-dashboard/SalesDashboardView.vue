<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import { ArrowUpRight, RefreshCw } from '@lucide/vue'
import AppLayout from '../../../layouts/AppLayout.vue'
import PageHeader from '../../../components/PageHeader.vue'
import { ApiError } from '../../../api/httpClient'
import type { RemotePage } from '../../../composables/useRemotePage'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import RmfcSidePanel from '../rmfc/RmfcSidePanel.vue'
import DashboardAmountValue from './DashboardAmountValue.vue'
import DashboardBars from './DashboardBars.vue'
import TrafficDonut from './TrafficDonut.vue'
import { traficoService, type TraficoRow } from '../trafico/traficoService'
import DashboardDailyChart from './DashboardDailyChart.vue'
import { dashboardService, type DashboardRead, type DashboardFact, type DashboardControl, type DashboardBreakdown } from './dashboardService'
import { dashboardAt, dashboardMonth, dashboardMonthLabel, dashboardNumber as number, dashboardPercent as percent, validDashboardMonth } from './dashboardPresentation'
import '../reports/workspace.css'
import './dashboard.css'
import './results.css'
import './quotations.css'
import QuotationDashboardPanel from './QuotationDashboardPanel.vue'
import DashboardMatrix from './DashboardMatrix.vue'
import DashboardConfiguration from './DashboardConfiguration.vue'
import { useAuthStore } from '../../../stores/auth'
import './workspace-dashboard.css'

const route = useRoute(), router = useRouter()
const activeTab = ref<'results' | 'quotations'>(route.query.tab === 'quotations' ? 'quotations' : 'results'), quotationRefresh = ref(0)
const month = ref(typeof route.query.month === 'string' && validDashboardMonth(route.query.month) ? route.query.month : dashboardMonth()), data = ref<DashboardRead | null>(null), loading = ref(false), error = ref('')
const settingsOpen = ref(false), controlStatus = ref(''), auth = useAuthStore()
const view = computed(() => data.value?.view), traffic = computed(() => view.value?.traffic)
const reviewNeeded = computed(() => view.value?.warnings.some(w => ['IMPORTED_SOURCE_REVIEW', 'SOURCES_PENDING_REVIEW', 'SALES_SOURCE_CONFLICT', 'PENDING_MISSING', 'FORECAST_INVALID', 'SALES_MISSING_DATE', 'SALES_MISSING_AMOUNT', 'COMPLIANCE_CONFIGURATION_REVIEW'].includes(w.code)))
const panel = ref<'sales' | 'control' | 'traffic' | null>(null), detailPage = ref(1), detailLoading = ref(false), panelError = ref(''), stale = ref(false)
const salesDay = ref(''), trafficFilter = ref(''), trafficSearch = ref(''), trafficDetail = ref<RemotePage<TraficoRow> | null>(null)
const seller = ref(''), line = ref(''), sales = ref<RemotePage<DashboardFact> | null>(null), control = ref<RemotePage<DashboardControl> | null>(null)
const detailTotal = computed(() => panel.value === 'sales' ? sales.value?.totalCount ?? 0 : panel.value === 'traffic' ? trafficDetail.value?.totalCount ?? 0 : control.value?.totalCount ?? 0)
const colors: Record<string, string> = { delivered: '#29976d', within: '#5e83c0', overdue: '#cd4f50', missing: '#b8b3ae', invalid: '#bd8a38', cancelled: '#655f69', unconfirmed: '#8c8580' }
Object.assign(colors, { source0: '#5e83c0', source1: '#bd8a38', source2: '#29976d', source3: '#996da7', source4: '#cd4f50', source5: '#5b9499', source6: '#b57554', other: '#8c8580' })
const trafficBuckets = computed(() => {
  const statuses = traffic.value?.sourceStatuses
  if (!statuses?.length) return traffic.value?.distribution ?? []
  const buckets = statuses.slice(0, 7).map((row, index) => ({ code: `source${index}`, name: row.status, orders: row.orders }))
  if (statuses.length > 7) buckets.push({ code: 'other', name: 'Otros estados del informe', orders: statuses.slice(7).reduce((total, row) => total + row.orders, 0) })
  return buckets
})
const controlMonth = computed(() => view.value?.controlUpdatedAt?.slice(0, 7) ?? null)
const date = (value: string | null) => value ? value.split('-').reverse().join('/') : 'Sin fecha'
const otherTrafficStates = computed(() => traffic.value?.sourceStatuses?.slice(7).map(row => row.status) ?? [])

let sequence = 0, detailsSequence = 0, controller: AbortController | null = null
let preferLatest = !route.query.month && activeTab.value === 'results'
const openedLatest = ref(false)
onBeforeUnmount(() => { controller?.abort(); sequence++; detailsSequence++ })
async function reload() {
  if (activeTab.value === 'quotations') { quotationRefresh.value++; return }
  const current = ++sequence
  controller?.abort(); controller = new AbortController(); loading.value = true; error.value = ''; data.value = null
  try {
    const result = await dashboardService.get(month.value, controller.signal)
    if (current !== sequence) return
    if (preferLatest) {
      preferLatest = false
      const latest = result.view.availableMonths?.filter(value => value <= dashboardMonth()).at(-1)
      if (!result.view.salesRows && latest && latest !== month.value) {
        month.value = latest; openedLatest.value = true
        await reload(); return
      }
    }
    data.value = result
  }
  catch (cause) { if (current === sequence && !(cause instanceof DOMException && cause.name === 'AbortError')) error.value = cause instanceof Error ? cause.message : String(cause) }
  finally { if (current === sequence) loading.value = false }
}
async function selectTab(tab: 'results' | 'quotations') {
  if (tab === activeTab.value) return
  activeTab.value = tab; panel.value = null; detailsSequence++; sequence++; controller?.abort(); loading.value = false; error.value = ''
  await router.replace({ query: { ...route.query, tab } })
  await nextTick(); document.getElementById(`dashboard-tab-${tab}`)?.focus()
  if (tab === 'results') void reload()
}
function changeMonth(event: Event) {
  const input = event.target as HTMLInputElement
  if (!validDashboardMonth(input.value)) { input.value = month.value; return }
  preferLatest = false; openedLatest.value = false; month.value = input.value; panel.value = null; detailsSequence++; if (activeTab.value === 'results') void reload()
}
function close() { panel.value = null; detailsSequence++ }
function matrixDetails(name: string, selectedLine: string) {
  salesDay.value = ''
  seller.value = name; line.value = selectedLine; panel.value = 'sales'
  if (detailPage.value === 1) void details(); else detailPage.value = 1
}
function openState(status: string) {
  seller.value = ''; line.value = ''; salesDay.value = ''
  controlStatus.value = status; panel.value = 'control'
  if (detailPage.value === 1) void details(); else detailPage.value = 1
}
function openDay(day: string) {
  salesDay.value = day; seller.value = ''; line.value = ''; panel.value = 'sales'
  if (detailPage.value === 1) void details(); else detailPage.value = 1
}
function openTraffic(code = '') {
  const bucket = trafficBuckets.value.find(b => b.code === code)
  trafficFilter.value = code === 'other' ? '__others' : bucket && traffic.value?.sourceStatuses?.length ? bucket.name : ''
  trafficSearch.value = ''; panel.value = 'traffic'
  if (detailPage.value === 1) void details(); else detailPage.value = 1
}
function filterTraffic() { if (detailPage.value === 1) void details(); else detailPage.value = 1 }
function settingsSaved() { settingsOpen.value = false; close(); void reload() }
async function details() {
  if (!view.value || !panel.value) return
  const current = ++detailsSequence
  detailLoading.value = true; panelError.value = ''; stale.value = false; sales.value = null; control.value = null; trafficDetail.value = null
  try {
    if (panel.value === 'sales') { const result = await dashboardService.sales(month.value, view.value.fingerprint, seller.value, line.value, detailPage.value, 10, undefined, salesDay.value); if (current === detailsSequence) sales.value = result }
    else if (panel.value === 'traffic') { const statuses = trafficFilter.value === '__others' ? otherTrafficStates.value : trafficFilter.value ? [trafficFilter.value] : []; const result = await traficoService.page({ search: trafficSearch.value, status: '', from: '', to: '', displayStatuses: statuses }, detailPage.value, 10); if (current === detailsSequence) trafficDetail.value = result }
    else { const result = await dashboardService.control(month.value, view.value.fingerprint, detailPage.value, 10, undefined, controlStatus.value); if (current === detailsSequence) control.value = result }
  } catch (cause) { if (current === detailsSequence) { panelError.value = cause instanceof Error ? cause.message : String(cause); stale.value = cause instanceof ApiError && cause.status === 409 } }
  finally { if (current === detailsSequence) detailLoading.value = false }
}
function open(kind: 'sales' | 'control', dimension?: 'seller' | 'line', row?: DashboardBreakdown) {
  controlStatus.value = ''; salesDay.value = ''
  seller.value = dimension === 'seller' ? row?.name ?? '' : ''; line.value = dimension === 'line' ? row?.name ?? '' : ''
  panel.value = kind
  if (detailPage.value === 1) void details(); else detailPage.value = 1
}
watch(detailPage, () => { if (panel.value) void details() })
async function refreshDetails() { await reload(); if (view.value) await details() }
onMounted(() => { if (activeTab.value === 'results') void reload() })
</script>

<template>
  <AppLayout>
    <div class="rw-workspace sd-shell dr-shell">
      <PageHeader title="Dashboard comercial" description="Resultados comerciales y seguimiento de cotizaciones.">
        <label class="dr-month">Mes de resultados<input :value="month" type="month" aria-label="Mes de resultados" min="2000-01" max="2100-12" :disabled="settingsOpen" @change="changeMonth" /></label>
        <button class="rw-button rw-button-outlined" type="button" :disabled="loading || settingsOpen" @click="reload"><RefreshCw :size="16" /> Actualizar</button>
        <button v-if="activeTab === 'results' && data && auth.hasPermission('commercial.reports.manage_targets')" class="rw-button rw-button-outlined" type="button" @click="settingsOpen = true">Metas y cumplimiento</button>
      </PageHeader>
      <div class="sd-dashboard-tabs" role="tablist" aria-label="Dashboards comerciales"><button id="dashboard-tab-results" type="button" role="tab" aria-controls="dashboard-results-panel" :aria-selected="activeTab === 'results'" :tabindex="activeTab === 'results' ? 0 : -1" @click="selectTab('results')" @keydown.right.prevent="selectTab('quotations')">Resultados comerciales</button><button id="dashboard-tab-quotations" type="button" role="tab" aria-controls="dashboard-quotations-panel" :aria-selected="activeTab === 'quotations'" :tabindex="activeTab === 'quotations' ? 0 : -1" @click="selectTab('quotations')" @keydown.left.prevent="selectTab('results')">Cotizaciones</button></div>
      <section v-if="activeTab === 'results'" id="dashboard-results-panel" role="tabpanel" aria-labelledby="dashboard-tab-results">
      <p v-if="error" class="rw-error" role="alert">{{ error }} <button class="rw-button rw-button-subtle" type="button" @click="reload">Volver a consultar</button></p>
      <div v-if="loading" class="dr-loading" role="status"><span></span>Consultando resultados de {{ dashboardMonthLabel(month) }}…</div>
      <template v-if="view">
        <p v-if="openedLatest" class="dr-caption">Se muestra el último mes con ventas disponibles. Puedes consultar los demás períodos con el selector.</p>
        <div class="dr-context"><strong>{{ dashboardMonthLabel(month) }}</strong><span><template v-if="view.salesRows">Movimientos hasta {{ date(view.sourceThrough ?? null) }}</template><template v-else-if="view.sources.length">Informe mensual sin movimientos</template><template v-else>Sin informes disponibles para este mes</template> · Consulta {{ dashboardAt(view.readAt) }}</span></div>
        <p v-if="reviewNeeded" class="cd-quality" role="status">Las cifras disponibles se muestran con su detalle. Los subtotales parciales y las incidencias del Excel están identificados; puedes abrir los datos para revisarlos.</p>
        <section class="dr-kpis" aria-label="Cumplimiento del período completo">
          <article class="dr-kpi dr-kpi-sales"><span class="dr-kpi-label">Ventas para cumplimiento</span><DashboardAmountValue :amount="view.metrics.complianceBase" /><small>COP · según líneas incluidas</small></article>
          <article class="dr-kpi"><span class="dr-kpi-label">Meta del mes</span><strong class="sd-amount">{{ view.metrics.target === null ? 'Sin meta registrada' : number(view.metrics.target) }}</strong><small>COP · meta general registrada</small></article>
          <article class="dr-kpi"><span class="dr-kpi-label">Cumplimiento</span><strong class="sd-amount">{{ view.metrics.target === null ? 'Sin meta registrada' : view.metrics.target === 0 ? 'No aplica' : view.metrics.compliance === null ? 'Pendiente de revisión' : percent(view.metrics.compliance) }}</strong><small>Base de cumplimiento / meta</small></article>
          <article class="dr-kpi"><span class="dr-kpi-label">Diferencia frente a la meta</span><strong class="sd-amount">{{ view.metrics.target === null ? 'Sin meta registrada' : view.metrics.difference === null ? 'Pendiente de revisión' : number(view.metrics.difference) }}</strong><small>COP · base menos meta; positivo si se supera</small></article>
        </section>
        <DashboardMatrix v-if="data" :key="month + ':' + data.settings.version" :data="data" @select="matrixDetails" />

        <section class="dr-chart-card" aria-labelledby="dr-monthly-title">
          <header><div><span class="dr-eyebrow">INFORME MENSUAL</span><h2 id="dr-monthly-title">Facturación por día</h2><p>Movimientos importados de {{ dashboardMonthLabel(month) }} · las remisiones no se suman a las ventas.</p></div><button class="rw-button rw-button-subtle" type="button" :disabled="!view.salesRows" @click="open('sales')">Ver documentos <ArrowUpRight :size="16" /></button></header>
          <DashboardDailyChart :days="view.daily ?? []" :month="month" @select="openDay" />
          <p v-if="view.warnings.some(w => w.code === 'IMPORTED_PERIOD_ADJUSTMENTS')" class="dr-caption">El total incluye ajustes del informe con fecha original de otro mes o sin fecha. Se conservan en «Ver documentos» y no se trasladan a un día ficticio en el gráfico.</p>
          <p v-if="!view.metrics.salesTotal.complete && view.sources.length" class="dr-caveat">El total del mes está sin determinar: abre el detalle para consultar los faltantes.</p>
          <div v-if="view.metrics.target !== null" class="dr-goal"><div><span>Cumplimiento de la meta registrada</span><strong>{{ view.metrics.target === null ? 'Sin meta registrada' : view.metrics.target === 0 ? 'No aplica' : view.metrics.compliance === null ? 'Pendiente de revisión' : percent(view.metrics.compliance) }}</strong></div><progress v-if="view.metrics.compliance !== null" max="1" :value="Math.max(0, Math.min(1, view.metrics.compliance))" aria-label="Cumplimiento de la meta"></progress><small>Meta {{ view.metrics.target === null ? 'Sin meta registrada' : number(view.metrics.target) }} COP · Base {{ number(view.metrics.complianceBase.value) }} COP</small></div>
        </section>
        <div class="dr-two-columns">
          <section class="dr-chart-card"><header><div><h2>Ventas por asesor</h2><p>Importe neto del mes · COP</p></div></header><DashboardBars :rows="view.sellers" label="Asesores" @select="open('sales', 'seller', $event)" /></section>
          <section class="dr-chart-card"><header><div><h2>Ventas por línea</h2><p>Importe neto del mes · COP</p></div></header><DashboardBars :rows="view.lines" label="Líneas" @select="open('sales', 'line', $event)" /></section>
        </div>

        <section class="dr-chart-card" aria-labelledby="dr-control-title">
          <header><div><span class="dr-eyebrow">CUADRO CONTROL DE VENTAS</span><h2 id="dr-control-title">Pedidos y expectativa de facturación</h2><p>Ventas de {{ dashboardMonthLabel(month) }} · control financiero al {{ date(view.controlUpdatedAt?.slice(0, 10) ?? null) }}.</p></div><RouterLink class="dr-link" to="/commercial/reports/control-ventas">Abrir control <ArrowUpRight :size="16" /></RouterLink></header>
          <template v-if="view.hasControl"><p v-if="controlMonth !== month && !view.metrics.closureEstimate" class="dr-caption dr-scope-note">El control corresponde a {{ controlMonth ? dashboardMonthLabel(controlMonth) : 'un corte no informado' }}. Sus saldos son una foto de ese corte, no el saldo histórico de {{ dashboardMonthLabel(month) }}. Para mostrar expectativa y cierre de otro mes se necesita su previsión y un corte conciliado de ese período.</p><div class="cd-control-summary">
            <article><h3>Resumen del mes</h3><span>Facturación para cumplimiento</span><DashboardAmountValue :amount="view.metrics.complianceBase" /><small>COP · según las líneas incluidas en la meta</small></article>
            <article><h3>Pedidos en curso</h3><DashboardAmountValue :amount="view.metrics.inProgress ?? view.metrics.pending" /><small>COP · Planta + Inventario + Pendiente a facturar · corte {{ date(view.controlUpdatedAt?.slice(0, 10) ?? null) }}</small></article>
            <article><h3>Expectativa del mes</h3><strong v-if="view.warnings.some(w => w.code === 'FORECAST_PERIOD_NOT_REPORTED') && view.metrics.forecast.knownSubtotal === 0 && (view.metrics.forecast.knownCount ?? 0) === 0" class="sd-amount">Sin previsión para este mes</strong><DashboardAmountValue v-else :amount="view.metrics.forecast" /><small>COP · previsión registrada, estimación</small></article>
            <article><h3>Cierre estimado</h3><DashboardAmountValue v-if="view.metrics.closureEstimate" :amount="view.metrics.closureEstimate" /><strong v-else class="sd-amount">{{ view.metrics.closureProjected === null ? controlMonth !== month ? 'Sin corte para este mes' : 'Pendiente de conciliación' : number(view.metrics.closureProjected) }}</strong><small>COP · <template v-if="view.sourceScenario">escenario del Excel: base de cumplimiento + expectativa</template><template v-else>base del mes + expectativa; estimación con los planes conocidos</template></small></article>
          </div><p v-if="view.sourceScenario" class="dr-caption">Escenario de {{ view.sourceScenario.sheet }} · celdas {{ view.sourceScenario.cells.join(', ') }} · válido para el corte y la base indicados.</p><div class="cd-state-grid"><button v-for="state in view.states" :key="state.status" type="button" @click="openState(state.status)"><span>{{ state.status }}</span><strong>{{ number(state.pending.value ?? (state.orders > state.pending.missingCount ? state.pending.knownSubtotal : null)) }} COP</strong><small>{{ state.orders }} OP<span v-if="!state.pending.complete"> · subtotal parcial, {{ state.pending.missingCount }} saldos por revisar</span></small></button></div></template>
          <p v-else class="dr-empty">El control todavía no tiene un corte financiero incorporado para esta cuenta.</p>
        </section>
        <section class="dr-chart-card" aria-labelledby="dr-traffic-title">
          <header><div><span class="dr-eyebrow">TRÁFICO</span><h2 id="dr-traffic-title">Estado general de Tráfico</h2><p>Todas las OP en seguimiento, independientemente del mes de ventas · consulta al {{ date(traffic?.asOf ?? null) }}.<span v-if="traffic?.sourceThrough"> Informe base al {{ date(traffic.sourceThrough) }}.</span></p></div><RouterLink class="dr-link" to="/commercial/reports/trafico">Abrir Tráfico <ArrowUpRight :size="16" /></RouterLink></header>
          <p v-if="traffic?.sourceSummary?.pendingOrders" class="dr-caption"><RouterLink to="/commercial/reports/trafico#incidencias">Ver {{ traffic.sourceSummary.pendingOrders }} incidencias de Tráfico</RouterLink></p>
          <div v-if="traffic" class="dr-traffic-body">
            <div class="dr-traffic-distribution"><TrafficDonut :total="traffic.total" :buckets="trafficBuckets" :colors="colors" @select="openTraffic" @all="openTraffic()" /><ul class="dr-legend"><li v-for="bucket in trafficBuckets" :key="bucket.code"><button type="button" :aria-label="`Ver OP con estado ${bucket.name}`" @click="openTraffic(bucket.code)"><i :style="{ background: colors[bucket.code] }" aria-hidden="true"></i><span>{{ bucket.name }}</span><strong>{{ number(bucket.orders) }}</strong></button></li></ul></div>
            <div class="dr-deliveries"><h3>Entregas próximas y vencidas</h3><ol v-if="traffic.attention.length"><li v-for="entry in traffic.attention" :key="entry.id"><div><strong>OP {{ entry.op }}</strong><span>Entrega {{ date(entry.delivery) }}</span></div><span :class="{ 'dr-late': entry.timing.state === 'overdue' }">{{ entry.timing.message }}</span></li></ol><p v-else class="dr-empty">No hay entregas próximas ni vencidas con fecha comprobable en estas OP.</p><p class="dr-caption">Hasta cinco OP, priorizando las vencidas. Plazos en días hábiles.</p></div>
          </div>
          <p v-else class="dr-empty">El resultado de Tráfico no está disponible en esta consulta.</p>
          <details v-if="traffic?.sourceStatuses?.length" class="dr-evidence"><summary>Estados visibles del informe · {{ number(traffic.total) }} OP</summary><ul class="dr-sources"><li v-for="entry in traffic.sourceStatuses" :key="entry.status"><span>{{ entry.status }}</span><strong>{{ number(entry.orders) }}</strong></li></ul></details><p v-if="traffic?.sourceSummary" class="dr-caption">Los estados originales se conservan. OK no acredita entrega. Los vencimientos requieren un estado con equivalencia confirmada y fechas válidas; el informe base no acredita movimientos posteriores a su corte.</p>
        </section>

        <details class="dr-evidence"><summary>Ver datos y observaciones</summary><div><p>Las tarjetas, gráficos y documentos utilizan la misma versión de las fuentes. Las copias idénticas no se suman dos veces.</p><ul class="dr-sources"><li v-for="source in view.sources" :key="source.id"><RouterLink :to="'/commercial/reports/monthly/' + source.id">{{ source.name }}</RouterLink><small>Versión {{ source.version }} · movimientos hasta {{ date(source.dataThrough ?? null) }}<template v-if="source.pendingReviewCases"> · {{ source.pendingReviewCases }} incidencias del original por revisar</template></small></li></ul><p v-if="!view.sources.length">No hay movimientos mensuales disponibles para este período.</p><ul class="dr-notes"><li v-for="warning in view.warnings" :key="warning.code">{{ warning.message }} <small>({{ warning.count }})</small></li></ul><p>Los saldos corresponden al corte indicado. La previsión es una estimación. Los importes desconocidos no se convierten en cero.</p></div></details>
      </template>
      </section>
      <section v-else id="dashboard-quotations-panel" role="tabpanel" aria-labelledby="dashboard-tab-quotations"><QuotationDashboardPanel :month="month" :refresh="quotationRefresh" /></section>
    </div>
    <DashboardConfiguration v-if="settingsOpen && data" :month="month" :data="data" @close="settingsOpen = false" @saved="settingsSaved" />
    <RmfcSidePanel v-if="panel && activeTab === 'results'" :title="panel === 'sales' ? 'Documentos de ventas del mes' : panel === 'traffic' ? 'OP de Tráfico' : 'OP del cuadro control de ventas'" wide @close="close"><div class="sd-panel">
      <p v-if="panel !== 'traffic'" class="sd-panel-period">{{ dashboardMonthLabel(month) }}<span v-if="salesDay"> · {{ date(salesDay) }}</span><span v-if="seller"> · {{ seller }}</span><span v-if="line"> · {{ line }}</span><span v-if="panel === 'control' && controlStatus"> · {{ controlStatus }}</span></p>
      <template v-if="panel === 'traffic'"><p class="sd-panel-period">Todas las OP en seguimiento · informe base {{ date(traffic?.sourceThrough ?? null) }}</p><form class="cd-filters" @submit.prevent="filterTraffic"><label>Estado visible del gráfico<select v-model="trafficFilter" @change="filterTraffic"><option value="">Todos los estados</option><option v-if="otherTrafficStates.length" value="__others">Otros estados del informe</option><option v-for="entry in traffic?.sourceStatuses ?? []" :key="entry.status" :value="entry.status">{{ entry.status }}</option></select></label><label>Buscar OP, cliente o referencia<input v-model="trafficSearch" type="search" maxlength="200" /></label><button type="submit" class="rw-button rw-button-outlined">Buscar en estas OP</button></form><p class="dr-caption">{{ number(detailTotal) }} OP en esta consulta. Selecciona un estado o abre su seguimiento para consultar las partidas.</p></template>
      <p v-if="panelError" class="rw-error" role="alert">{{ panelError }}</p><button v-if="stale" type="button" class="rw-button rw-button-outlined" @click="refreshDetails">Actualizar resultados y detalle</button>
      <p v-if="detailLoading" class="rw-empty" role="status">Consultando registros…</p>
      <div v-else-if="panel === 'sales' && sales" class="sd-detail-list"><article v-for="fact in sales.items" :key="`${fact.sale.reportId}:${fact.sale.rowKey}`"><header><strong>{{ fact.sale.documentType }} {{ fact.sale.number || 'Sin número' }}</strong><span class="sd-record-status">{{ fact.included ? 'Incluido en el mes' : 'Excluido del mes' }}</span></header><h3>{{ fact.sale.client || 'Sin cliente informado' }}</h3><dl><div><dt>Importe COP</dt><dd>{{ number(fact.sale.amount) }}</dd></div><div><dt>Fecha</dt><dd>{{ date(fact.sale.date) }}</dd></div><div><dt>OP</dt><dd>{{ fact.sale.op || 'Sin asignar' }}</dd></div><div><dt>Asesor</dt><dd>{{ fact.sale.seller || 'Sin asignar' }}</dd></div><div><dt>Línea</dt><dd>{{ fact.sale.line || 'Sin asignar' }}</dd></div></dl><p v-if="fact.reason" class="sd-note">{{ fact.reason }}</p><details><summary>Ver procedencia</summary><ul><li v-for="source in fact.provenance" :key="`${source.reportId}:${source.rowKey}`"><RouterLink :to="`/commercial/reports/monthly/${source.reportId}`">{{ source.reportName }}</RouterLink><small>Fila {{ source.rowKey }}</small></li></ul></details></article><p v-if="!sales.items.length" class="dr-empty">Sin registros para esta consulta.</p></div>
      <div v-else-if="panel === 'control' && control" class="sd-detail-list"><article v-for="entry in control.items" :key="entry.row.id"><header><strong>OP {{ entry.row.op }}</strong><span class="sd-record-status">{{ entry.row.status }}</span></header><h3>{{ entry.row.calculated.values.client || 'Sin cliente informado' }}</h3><dl><div><dt>Valor pedido</dt><dd>{{ number(entry.row.calculated.values.orderValue) }}</dd></div><div><dt>Facturado acumulado</dt><dd>{{ number(entry.row.calculated.invoiced) }}</dd></div><div><dt>Pendiente</dt><dd>{{ number(entry.row.calculated.pending) }}</dd></div><div><dt>Previsión del mes</dt><dd>{{ number(entry.forecastAmount) }}</dd></div></dl><p v-if="entry.reason" class="sd-note">{{ entry.reason }}</p></article><p v-if="!control.items.length" class="dr-empty">Sin OP para esta consulta.</p></div>
      <div v-else-if="panel === 'traffic' && trafficDetail" class="sd-detail-list"><article v-for="row in trafficDetail.items" :key="row.id"><header><strong>OP {{ row.op }}</strong><span class="sd-record-status">{{ row.displayStatus || row.status }}</span></header><h3>{{ row.values.client || 'Sin cliente informado' }}</h3><p>{{ row.values.reference || 'Sin referencia informada' }}</p><dl><div><dt>Asesor</dt><dd>{{ row.values.executive || 'Sin asignar' }}</dd></div><div><dt>Ingreso</dt><dd>{{ date(row.ingressDate) }}</dd></div><div><dt>Entrega</dt><dd>{{ date(row.values.delivery) }}</dd></div><div><dt>Cantidad</dt><dd>{{ number(row.values.quantity) }}</dd></div><div><dt>Valor pedido</dt><dd>{{ number(row.values.orderValue) }}</dd></div></dl><RouterLink class="dr-link" :to="`/commercial/reports/trafico?search=${encodeURIComponent(row.op)}`">Ver seguimiento de la OP</RouterLink></article><p v-if="!trafficDetail.items.length" class="dr-empty">Sin OP para esta consulta.</p></div>
      <WorkspacePagination v-if="!stale" v-model="detailPage" :total="detailTotal" :page-size="10" :disabled="detailLoading" label="Detalle de los resultados" />
    </div></RmfcSidePanel>
  </AppLayout>
</template>
