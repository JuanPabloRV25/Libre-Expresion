<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { onBeforeRouteLeave } from 'vue-router'
import { Download, Pencil, RefreshCw } from '@lucide/vue'
import AppLayout from '../../../layouts/AppLayout.vue'
import PageHeader from '../../../components/PageHeader.vue'
import NumericInput from '../../../components/NumericInput.vue'
import { useAuthStore } from '../../../stores/auth'
import { useRemotePage, type RemotePage } from '../../../composables/useRemotePage'
import { formatNumber } from '../../../utils/numberFormat'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import ReportJobStatus from '../reports/ReportJobStatus.vue'
import RmfcSidePanel from '../rmfc/RmfcSidePanel.vue'
import { rmfcService } from '../rmfc/rmfcService'
import { reportService } from '../reports/reportService'
import { isJobAbort, useReportJob } from '../reports/useReportJob'
import { downloadReportJobResult, type ReportJob } from '../reports/reportJobsService'
import { controlService, type ControlInfo, type ControlRow, type ControlSelection, type ControlPreview, type ControlPreviewRow, type ControlDocument, type ControlEvent, type Forecast } from './controlService'
import '../reports/workspace.css'
import '../rmfc/rmfc.css'
import '../trafico/trafico.css'
import './control.css'

const auth = useAuthStore(), canEdit = computed(() => auth.hasPermission('commercial.reports.edit') && (!auth.hasPermission('commercial.reports.view_all') || auth.hasPermission('commercial.reports.edit_all')))
const search = ref(''), status = ref(''), month = ref(''), info = ref<ControlInfo | null>(null), error = ref(''), message = ref('')
const statuses = ['Planta', 'Inventario', 'Entregado', 'Pendiente de Facturar']
const { items, page, total, loading, error: pageError, refresh } = useRemotePage<ControlRow>({ pageSize: 20,
  query: () => [search.value, status.value, month.value], load: (p, size, signal) => controlService.page({ search: search.value, status: status.value, month: month.value }, p, size, signal) })
const updates = useReportJob('sales-control-update'), { job, working, busy } = updates
const downloads = useReportJob('sales-control-export'), { job: exportJob, working: exportWorking, busy: exporting } = downloads
const panel = ref<'sources' | 'entry' | null>(null), panelError = ref(''), section = ref('tracking'), saving = ref(false), detailLoading = ref(false)
const selection = ref<ControlSelection>({ rmfcIds: [], monthlyIds: [] }), sourceKind = ref<'rmfc' | 'monthly'>('rmfc'), sourceSearch = ref(''), sourcePage = ref(1)
const sourceResults = ref<{ id: string; name: string; version: number }[]>([]), sourceTotal = ref(0), sourceLoading = ref(false)
const preview = ref<ControlPreview | null>(null), previewRows = ref<RemotePage<ControlPreviewRow> | null>(null), previewPage = ref(1)
const detail = ref<{ entry: ControlRow; canEdit: boolean } | null>(null), documents = ref<RemotePage<ControlDocument> | null>(null), documentsPage = ref(1), documentsLoading = ref(false)
const history = ref<RemotePage<ControlEvent> | null>(null), historyPage = ref(1)
const draft = ref<{ version: number; status: string; observation: string; forecast: Forecast[] }>({ version: 1, status: 'Planta', observation: '', forecast: [] }), initial = ref('')
const dirty = computed(() => panel.value === 'entry' && JSON.stringify(draft.value) !== initial.value)
const blocked = computed(() => saving.value || detailLoading.value || busy.value)
const number = (v: number | null) => v === null ? 'Sin dato' : formatNumber(v)
const forecasts = (row: ControlRow): Forecast[] => [...row.forecast, ...(row.calculated.sourcePlans ?? [])
  .filter(plan => !row.forecast.some(value => value.month === plan.month))
  .map(plan => ({ month: plan.month, amount: plan.issue ? null : plan.amount }))].sort((a, b) => a.month.localeCompare(b.month))
const date = (v: string | null) => v ? v.split('-').reverse().join('/') : 'Sin dato'
const months = (values: string[]) => values.map(v => new Date(`${v}-15T12:00:00Z`).toLocaleDateString('es-CO', { month: 'long', year: 'numeric', timeZone: 'UTC' })).join(' / ') || 'Sin fecha de facturación'
const at = (v: string) => new Date(v).toLocaleString('es-CO', { timeZone: 'America/Bogota' })
onBeforeRouteLeave(() => !dirty.value || window.confirm('Hay cambios de seguimiento sin guardar. ¿Salir y descartarlos?'))
function close() { if (blocked.value || dirty.value && !window.confirm('Hay cambios sin guardar. ¿Cerrar y descartarlos?')) return; panel.value = null; panelError.value = '' }
async function reload() { try { info.value = await controlService.info(); await refresh() } catch (e) { error.value = String(e) } }
function clearPreview() { preview.value = null; previewRows.value = null; try { sessionStorage.removeItem('portal-control-preview') } catch { /* Optional recovery. */ } }
let sourceSequence = 0
async function loadSources() {
  const seq = ++sourceSequence; sourceLoading.value = true; panelError.value = ''
  try {
    const result = sourceKind.value === 'rmfc' ? await rmfcService.page(sourceSearch.value, sourcePage.value, 10) : await reportService.page(sourceSearch.value, sourcePage.value, 10)
    if (seq === sourceSequence) { sourceResults.value = result.items; sourceTotal.value = result.totalCount }
  } catch (e) { if (seq === sourceSequence) panelError.value = String(e) } finally { if (seq === sourceSequence) sourceLoading.value = false }
}
watch(sourceKind, () => { sourcePage.value = 1; sourceResults.value = []; void loadSources() })
watch(sourceSearch, () => { sourcePage.value = 1; void loadSources() })
watch(sourcePage, loadSources)
async function openSources() {
  panel.value = 'sources'; panelError.value = ''
  selection.value = preview.value ? { rmfcIds: preview.value.sources.filter(s => s.kind === 'rmfc').map(s => s.id), monthlyIds: preview.value.sources.filter(s => s.kind === 'monthly').map(s => s.id) }
    : { rmfcIds: [...(info.value?.selection.rmfcIds || [])], monthlyIds: [...(info.value?.selection.monthlyIds || [])] }
  await loadSources()
}
async function loadPreview(id: string) {
  preview.value = await controlService.preview(id); previewPage.value = 1
  selection.value = { rmfcIds: preview.value.sources.filter(s => s.kind === 'rmfc').map(s => s.id), monthlyIds: preview.value.sources.filter(s => s.kind === 'monthly').map(s => s.id) }
  previewRows.value = await controlService.previewRows(id); panel.value = 'sources'
  try { sessionStorage.setItem('portal-control-preview', id) } catch { /* Optional recovery. */ }
}
watch(previewPage, async () => {
  if (!preview.value) return
  const id = preview.value.id, p = previewPage.value
  try { const result = await controlService.previewRows(id, p); if (preview.value?.id === id && previewPage.value === p) previewRows.value = result } catch (e) { panelError.value = String(e) }
})
async function completed(value: ReportJob | null) {
  if (value?.status !== 'Completed') return
  if (value.kind === 'control-prepare' && value.resultReportId) await loadPreview(value.resultReportId)
  if (value.kind === 'control-apply') { clearPreview(); panel.value = null; message.value = 'Control actualizado. El seguimiento manual se conserva.'; await reload() }
}
async function prepare() { panelError.value = ''; try { await completed(await updates.prepareControl(selection.value)) } catch (e) { if (!isJobAbort(e)) panelError.value = String(e) } }
async function apply() { if (!preview.value) return; panelError.value = ''; try { await completed(await updates.applyControl(preview.value.id, preview.value.version)) } catch (e) { if (!isJobAbort(e)) panelError.value = String(e) } }
async function resume() { try { await completed(await updates.resume()) } catch (e) { if (!isJobAbort(e)) error.value = String(e) } }
async function cancel() { try { await updates.cancel() } catch (e) { error.value = String(e) } }
async function open(row: ControlRow) {
  panel.value = 'entry'; panelError.value = ''; detailLoading.value = true; detail.value = null; section.value = 'tracking'; documents.value = null; history.value = null; historyPage.value = 1; documentsPage.value = 1
  try { detail.value = await controlService.get(row.id); const entry = detail.value.entry; draft.value = { version: entry.version, status: entry.status, observation: entry.observation, forecast: entry.forecast.map(f => ({ ...f })) }; initial.value = JSON.stringify(draft.value); history.value = await controlService.history(row.id) }
  catch (e) { panelError.value = String(e) } finally { detailLoading.value = false }
}
async function loadDocuments() {
  if (!detail.value) return
  const id = detail.value.entry.id, p = documentsPage.value; documentsLoading.value = true
  try { const result = await controlService.documents(id, p); if (detail.value?.entry.id === id && documentsPage.value === p) documents.value = result } catch (e) { panelError.value = String(e) } finally { documentsLoading.value = false }
}
watch(documentsPage, loadDocuments)
watch(section, value => { if (value === 'documents' && !documents.value) void loadDocuments() })
watch(historyPage, async () => { if (!detail.value) return; const id = detail.value.entry.id, p = historyPage.value; try { const result = await controlService.history(id, p); if (detail.value?.entry.id === id && historyPage.value === p) history.value = result } catch (e) { panelError.value = String(e) } })
async function save() {
  if (!detail.value || saving.value) return
  if (draft.value.forecast.some(f => !f.month || f.amount === null) || new Set(draft.value.forecast.map(f => f.month)).size !== draft.value.forecast.length) { panelError.value = 'Completa meses e importes sin repetir meses.'; return }
  saving.value = true; panelError.value = ''
  try { await controlService.save(detail.value.entry.id, draft.value); initial.value = JSON.stringify(draft.value); panel.value = null; message.value = 'Seguimiento guardado.'; await reload() }
  catch (e) { panelError.value = String(e) } finally { saving.value = false }
}
async function download() { if (exportJob.value?.status === 'Completed') await downloadReportJobResult(exportJob.value, 'CUADRO CONTROL DE VENTAS.xlsx') }
async function exportFile(resumeOnly = false) { try { const value = resumeOnly ? await downloads.resume() : info.value?.id ? await downloads.runExport('control-export', info.value.id, info.value.version) : null; if (value?.status === 'Completed') await download() } catch (e) { if (!isJobAbort(e)) error.value = String(e) } }
async function cancelExport() { try { await downloads.cancel() } catch (e) { error.value = String(e) } }
onMounted(async () => { await reload(); await resume(); void exportFile(true); if (!panel.value && canEdit.value && info.value?.canRebuild !== false) try { const id = sessionStorage.getItem('portal-control-preview'); if (id && (await controlService.preview(id)).state === 'Preview') await loadPreview(id) } catch { /* Expired or revoked preview is not restored. */ } })
</script>

<template>
  <AppLayout><div class="rw-workspace trafico-shell control-shell">
    <PageHeader eyebrow="COMERCIAL · REPORTES" title="Cuadro control de ventas" description="Consulta la facturación de cada OP y organiza lo pendiente por facturar.">
      <button v-if="auth.hasPermission('commercial.reports.export')" type="button" class="rw-button rw-button-outlined" :disabled="!info?.id || exporting" @click="exportFile()"><Download :size="17" /> Descargar Excel</button>
      <button v-if="canEdit && info?.canRebuild !== false" type="button" class="rw-button rw-button-primary" :disabled="busy" @click="openSources"><RefreshCw :size="17" /> Actualizar control</button>
    </PageHeader>
    <p v-if="info?.updatedAt" class="trafico-note">Última actualización de datos: {{ at(info.updatedAt) }} · Versión {{ info.version }}</p>
    <p v-if="info?.rebuildMessage" class="trafico-note">{{ info.rebuildMessage }}</p>
    <p v-if="error || pageError" role="alert" class="rw-error">{{ error || pageError }} <button class="rw-button rw-button-subtle" type="button" @click="reload">Volver a consultar</button></p>
    <p v-if="message" role="status" class="rw-success">{{ message }}</p>
    <ReportJobStatus :job="job" :working="working" @resume="resume" @cancel="cancel" />
    <ReportJobStatus :job="exportJob" :working="exportWorking" @resume="exportFile(true)" @cancel="cancelExport" @download="download" />
    <section v-if="info?.id" class="control-summary" aria-label="Importes pendientes por estado"><article v-for="state in statuses" :key="state"><span>{{ state }}</span><strong>{{ number(info.summary.find(s => s.status === state)?.pending ?? 0) }}</strong><small>{{ formatNumber(info.summary.find(s => s.status === state)?.orders ?? 0) }} OP<span v-if="info.summary.find(s => s.status === state)?.withoutAmount"> · {{ info.summary.find(s => s.status === state)?.withoutAmount }} sin importe calculable</span></small></article></section>
    <section class="rw-result-surface" aria-label="Cuadro control de ventas">
      <div class="trafico-tabs control-views" aria-label="Vistas por estado"><button type="button" :class="{ active: !status }" @click="status = ''">OPs General</button><button v-for="state in statuses" :key="state" type="button" :class="{ active: status === state }" @click="status = state">{{ state }}</button></div>
      <div class="trafico-filters control-filters"><label>Buscar OP, cliente, referencia o ejecutivo<input v-model="search" type="search" maxlength="200" placeholder="Buscar en el control" /></label><label>Mes facturado<input v-model="month" type="month" min="2000-01" max="2100-12" /></label></div>
      <p v-if="loading" role="status" class="rw-empty">Consultando control…</p><p v-else-if="!items.length" class="rw-empty">{{ info?.id ? 'No hay OP que coincidan con esta vista.' : 'Actualiza el control con Tráfico y los resultados finales guardados de RMFC e Informe mensual.' }}</p>
      <div v-else class="trafico-table-scroll"><table class="trafico-table control-table"><caption class="sr-only">OPs General y control de facturación</caption><thead><tr><th>Estado</th><th>OP</th><th>Cliente / referencia</th><th>Ejecutivo</th><th>Ingreso / entrega</th><th>Cantidad pedida</th><th>Valor unitario</th><th>Valor pedido</th><th>Facturas</th><th>Meses facturados</th><th>Valor facturado</th><th>Pendiente de Facturar</th><th>Cantidad pendiente</th><th>Previsión mensual</th><th>Observación</th><th>Acción</th></tr></thead><tbody>
        <tr v-for="row in items" :key="row.id"><td data-label="Estado"><span class="trafico-status">{{ row.status }}</span><small v-if="!row.calculated.inTraffic">Conservada de actualización anterior</small></td><td data-label="OP"><strong>{{ row.op }}</strong></td><td data-label="Cliente / referencia">{{ row.calculated.values.client || 'Sin dato' }}<small>{{ row.calculated.values.reference || 'Sin dato' }}</small></td><td data-label="Ejecutivo">{{ row.calculated.values.executive || '—' }}</td><td data-label="Ingreso / entrega">{{ date(row.calculated.ingressDate) }}<small>Entrega: {{ date(row.calculated.values.delivery) }}</small></td><td data-label="Cantidad pedida">{{ number(row.calculated.values.quantity) }}</td><td data-label="Valor unitario">{{ number(row.calculated.values.unitPrice) }}</td><td data-label="Valor pedido">{{ number(row.calculated.values.orderValue) }}</td><td data-label="Facturas">{{ row.calculated.invoices.join(' / ') || 'Sin facturas asociadas' }}</td><td data-label="Meses facturados">{{ months(row.calculated.months) }}</td><td data-label="Valor facturado">{{ number(row.calculated.invoiced) }}</td><td data-label="Pendiente de Facturar"><strong>{{ number(row.calculated.pending) }}</strong><small v-for="note in row.calculated.notes" :key="note">{{ note }}</small></td><td data-label="Cantidad pendiente">{{ number(row.calculated.pendingQuantity) }}</td><td data-label="Previsión mensual"><small v-for="forecast in forecasts(row)" :key="forecast.month">{{ months([forecast.month]) }}: {{ number(forecast.amount) }}</small><span v-if="!forecasts(row).length">Sin programar</span></td><td data-label="Observación">{{ row.observation || 'Sin observación' }}</td><td><button type="button" class="rw-button rw-button-subtle" :aria-label="`${canEdit ? 'Editar seguimiento' : 'Consultar OP'} ${row.op}`" @click="open(row)"><Pencil v-if="canEdit" :size="17" />{{ canEdit ? 'Editar seguimiento' : 'Consultar' }}</button></td></tr>
      </tbody></table></div>
      <WorkspacePagination v-model="page" :total="total" :page-size="20" :disabled="loading" label="Páginas del control de ventas" />
    </section>
  </div>
  <RmfcSidePanel v-if="panel" :title="panel === 'sources' ? 'Actualizar cuadro control de ventas' : `Seguimiento · OP ${detail?.entry.op || ''}`" :busy="blocked" :wide="panel === 'sources'" @close="close"><div class="trafico-panel-content">
    <p v-if="panelError" role="alert" class="rw-error">{{ panelError }}</p>
    <template v-if="panel === 'sources'">
      <p class="trafico-note">Tráfico aporta las OP. Selecciona los resultados finales guardados de Remisión y facturas e Informe mensual. La selección se conserva para la próxima actualización.</p>
      <p>{{ selection.rmfcIds.length }} informes RMFC · {{ selection.monthlyIds.length }} informes mensuales seleccionados</p>
      <div class="trafico-form"><label>Tipo de informe<select v-model="sourceKind" :disabled="busy"><option value="rmfc">Remisión y facturas</option><option value="monthly">Informe mensual · final aprobado</option></select></label><label>Buscar informe<input v-model="sourceSearch" type="search" maxlength="200" :disabled="busy" /></label></div>
      <p v-if="sourceLoading" role="status">Buscando informes…</p><p v-else-if="!sourceResults.length" class="trafico-note">No hay informes que coincidan.</p>
      <div class="control-source-list"><label v-for="source in sourceResults" :key="source.id"><input v-model="selection[sourceKind === 'rmfc' ? 'rmfcIds' : 'monthlyIds']" type="checkbox" :value="source.id" :disabled="busy" @change="clearPreview" /><span>{{ source.name }}<small>Versión {{ source.version }}</small></span></label></div>
      <WorkspacePagination v-model="sourcePage" :total="sourceTotal" :page-size="10" :disabled="sourceLoading || busy" label="Informes disponibles" />
      <button type="button" class="rw-button rw-button-outlined" :disabled="busy" @click="prepare">Preparar vista previa</button>
      <section v-if="preview" class="trafico-preview"><h3>Vista previa del control</h3><p>{{ formatNumber(preview.newOrders) }} OP nuevas · {{ formatNumber(preview.updatedOrders) }} por actualizar · {{ formatNumber(preview.unchangedOrders) }} sin cambios</p><p v-if="preview.unassignedDocuments" class="trafico-note">{{ formatNumber(preview.unassignedDocuments) }} documentos sin OP final quedan sin atribuir; se conservan en el detalle de fuentes de la descarga.</p>
        <p v-for="source in preview.sources" :key="source.id" class="trafico-note">{{ source.name }} · Versión {{ source.version }}</p>
        <div class="trafico-table-scroll"><table class="trafico-table"><thead><tr><th>OP</th><th>Resultado</th><th>Datos disponibles</th></tr></thead><tbody><tr v-for="row in previewRows?.items" :key="row.op"><td>{{ row.op }}</td><td>{{ row.action }}</td><td>{{ row.notes.join(' ') || 'Datos calculables' }}</td></tr></tbody></table></div>
        <WorkspacePagination v-if="previewRows" v-model="previewPage" :total="previewRows.totalCount" :page-size="20" :disabled="busy" label="Vista previa del control" />
        <p class="trafico-note">Al confirmar se actualizan los datos automáticos. Se conservan estado, observaciones y previsiones mensuales.</p><button v-if="preview.state === 'Preview'" class="rw-button rw-button-primary" type="button" :disabled="busy" @click="apply">Confirmar actualización</button><p v-else>Esta actualización ya fue incorporada.</p>
      </section>
    </template>
    <template v-else><p v-if="detailLoading" role="status">Consultando OP…</p><template v-if="detail && !detailLoading"><h3>{{ detail.entry.calculated.values.client }}</h3><p class="trafico-note">{{ detail.entry.calculated.values.reference }}</p><div class="trafico-tabs"><button type="button" :class="{ active: section === 'tracking' }" @click="section = 'tracking'">Seguimiento</button><button type="button" :class="{ active: section === 'documents' }" @click="section = 'documents'">Documentos asociados</button></div>
      <template v-if="section === 'tracking'"><form class="trafico-form" @submit.prevent="save"><label>Estado<select v-model="draft.status" aria-label="Estado de la OP" :disabled="saving || !detail.canEdit"><option v-for="state in statuses" :key="state">{{ state }}</option></select></label><label>Observaciones<textarea v-model="draft.observation" rows="4" maxlength="4000" :disabled="saving || !detail.canEdit" /></label><details v-if="detail.entry.calculated.sourcePlans?.length"><summary>Previsiones del informe</summary><p v-for="plan in detail.entry.calculated.sourcePlans" :key="plan.month">{{ months([plan.month]) }}: {{ number(plan.amount) }} COP<small v-if="plan.issue"> · {{ plan.issue }}</small><small> · {{ plan.sheet }}, filas {{ plan.rows.join(", ") }}</small></p></details><h3>Facturar por mes</h3><div v-for="(forecast, index) in draft.forecast" :key="index" class="control-forecast"><label>Mes<input v-model="forecast.month" type="month" min="2000-01" max="2100-12" required :aria-label="`Mes previsto ${index + 1}`" :disabled="saving || !detail.canEdit" /></label><label>Valor<NumericInput v-model="forecast.amount" required :min="0" :max="999999999999999" :aria-label="`Valor previsto ${index + 1}`" :disabled="saving || !detail.canEdit" /></label><button v-if="detail.canEdit" type="button" class="rw-button rw-button-subtle" :disabled="saving" :aria-label="`Quitar previsión ${index + 1}`" @click="draft.forecast.splice(index, 1)">Quitar</button></div><button v-if="detail.canEdit" type="button" class="rw-button rw-button-outlined" :disabled="saving || draft.forecast.length >= 120" @click="draft.forecast.push({ month: '', amount: null })">Agregar mes</button><button v-if="detail.canEdit" type="submit" class="rw-button rw-button-primary" :disabled="saving">{{ saving ? 'Guardando…' : 'Guardar seguimiento' }}</button></form>
        <section class="trafico-history"><h3>Historial de seguimiento</h3><ol v-if="history?.items.length"><li v-for="event in history.items" :key="event.id"><strong>{{ event.status }}</strong><small>{{ at(event.at) }} · {{ event.actor }}</small><p>{{ event.observation || 'Sin observación' }}</p><small v-for="forecast in event.forecast" :key="forecast.month">{{ months([forecast.month]) }}: {{ number(forecast.amount) }}</small></li></ol><p v-else class="trafico-note">Los cambios guardados aparecerán aquí con fecha y usuario.</p><WorkspacePagination v-if="history && history.totalCount > 10" v-model="historyPage" :total="history.totalCount" :page-size="10" label="Historial del control" /></section>
      </template><template v-else><dl class="trafico-values"><div><dt>Valor pedido</dt><dd>{{ number(detail.entry.calculated.values.orderValue) }}</dd></div><div><dt>Valor facturado</dt><dd>{{ number(detail.entry.calculated.invoiced) }}</dd></div><div><dt>Pendiente de Facturar</dt><dd>{{ number(detail.entry.calculated.pending) }}</dd></div><div><dt>Cantidad pendiente</dt><dd>{{ number(detail.entry.calculated.pendingQuantity) }}</dd></div></dl><p v-for="note in detail.entry.calculated.notes" :key="note" class="trafico-note">{{ note }}</p><p>{{ months(detail.entry.calculated.months) }}</p><p v-if="documentsLoading" role="status">Consultando documentos…</p><p v-else-if="documents?.totalCount === 0" class="trafico-note">Esta OP aún no tiene documentos asociados.</p><article v-for="document in documents?.items" :key="`${document.reportId}-${document.rowKey}`" class="trafico-source"><strong>{{ document.type }} {{ document.number }}</strong><p>{{ document.product }}</p><p>{{ date(document.date) }} · Cantidad {{ number(document.quantity) }} · Valor {{ number(document.amount) }}</p><small>{{ document.reportName }}</small></article><WorkspacePagination v-if="documents" v-model="documentsPage" :total="documents.totalCount" :page-size="20" :disabled="documentsLoading" label="Documentos de la OP" /><p class="trafico-note">Consulta de resultados finales. Las remisiones se distinguen de las facturas y no se añaden al valor facturado.</p></template>
    </template></template>
  </div></RmfcSidePanel></AppLayout>
</template>
