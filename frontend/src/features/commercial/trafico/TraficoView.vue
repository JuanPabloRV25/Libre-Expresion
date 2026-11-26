<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue'
import { onBeforeRouteLeave, useRoute } from 'vue-router'
import { AlertCircle, Download, Eye, Pencil, Upload } from '@lucide/vue'
import AppLayout from '../../../layouts/AppLayout.vue'
import PageHeader from '../../../components/PageHeader.vue'
import { useAuthStore } from '../../../stores/auth'
import { useRemotePage, type RemotePage } from '../../../composables/useRemotePage'
import { formatNumber } from '../../../utils/numberFormat'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import ReportJobStatus from '../reports/ReportJobStatus.vue'
import { isJobAbort, useReportJob } from '../reports/useReportJob'
import { downloadReportJobResult, type FileJobKind, type ReportJob } from '../reports/reportJobsService'
import RmfcSidePanel from '../rmfc/RmfcSidePanel.vue'
import NumericInput from '../../../components/NumericInput.vue'
import { reportNumericValidity } from '../../../utils/numberFormat'
import TraficoScheduleBadge from './TraficoScheduleBadge.vue'

import { traficoService, type TraficoSourceSummary, type TraficoSourceIssue, type TraficoBatch, type TraficoDetail, type TraficoEvent, type TraficoPreview, type TraficoRow, type TraficoStatusGroup, type TraficoValues } from './traficoService'
import '../reports/workspace.css'
import '../rmfc/rmfc.css'
import './trafico.css'

const route = useRoute()
const auth = useAuthStore(), search = ref(typeof route.query.search === 'string' ? route.query.search.slice(0, 200) : ''), status = ref(''), from = ref(''), to = ref('')
const sourceStatus = ref('')
const pageSize = 10
const sourceSummary = ref<TraficoSourceSummary | null>(null), sourceError = ref('')
const issues = ref<RemotePage<TraficoSourceIssue> | null>(null), issuePage = ref(1), issueLoading = ref(false)
async function loadSources() {
  sourceError.value = ''
  try { sourceSummary.value = await traficoService.sourceSummary(); if (route.hash === '#incidencias' || route.hash === '#filas-por-revisar') await openIssues() }
  catch { sourceError.value = 'No se pudieron consultar las incidencias.' }
}
async function openIssues() {
  if (panel.value === 'entry' && changed.value && !window.confirm('Tienes cambios sin guardar. ¿Abrir incidencias y descartarlos?')) return
  panel.value = 'issues'; panelError.value = ''; issuePage.value = 1; await loadIssues()
}
watch(() => route.hash, hash => { if (hash === '#incidencias' || hash === '#filas-por-revisar') void openIssues() })
async function loadIssues() {
  issueLoading.value = true
  try { issues.value = await traficoService.sourceIssues(issuePage.value) }
  catch { sourceError.value = 'No se pudieron consultar las filas por revisar.' }
  finally { issueLoading.value = false }
}
watch(issuePage, () => { void loadIssues() })
const statusLabel = (value: string) => value === 'POR CONFIRMAR' ? 'OK' : value
const canEdit = computed(() => auth.hasPermission('commercial.reports.edit'))
const statusGroups = ref<TraficoStatusGroup[]>([]), statusGroup = ref(''), catalogError = ref('')
const filteredStatuses = computed(() => statusGroups.value.find(group => group.id === statusGroup.value)?.statuses ?? [])
async function loadStatusGroups() {
  catalogError.value = ''
  try { statusGroups.value = await traficoService.statusGroups() }
  catch { catalogError.value = 'No fue posible consultar los grupos de estados.' }
}
const { items, page, total, loading, error: loadError, refresh } = useRemotePage<TraficoRow>({
  pageSize, query: () => [search.value, statusGroup.value, status.value, sourceStatus.value, from.value, to.value],
  load: (current, size, signal) => traficoService.page({ search: search.value, sourceStatus: sourceStatus.value, status: status.value, statusGroup: statusGroup.value, from: from.value, to: to.value }, current, size, signal),
})
const tasks = useReportJob('trafico-update'), { job, working, busy } = tasks
const exports = useReportJob('trafico-export'), { job: exportJob, working: exportWorking, busy: exporting } = exports
const panel = ref<'upload' | 'entry' | 'issues' | null>(null), error = ref(''), message = ref(''), panelError = ref(''), saving = ref(false), detailLoading = ref(false)
const source = ref('infoprod'), file = ref<File | null>(null), batch = ref<TraficoBatch | null>(null)
const preview = ref<RemotePage<TraficoPreview> | null>(null), previewPage = ref(1)
const detail = ref<TraficoDetail | null>(null), section = ref('tracking'), history = ref<RemotePage<TraficoEvent> | null>(null), historyPage = ref(1)
const sourcePages = ref<Record<string, number>>({}), sourceLoading = ref(false)
const draft = ref({ version: 1, ingressDate: '', status: '', observation: '' }), initial = ref('')
const editableFields = ['client', 'reference', 'productCode', 'executive', 'delivery', 'agreedDelivery', 'quantity', 'unitPrice', 'orderValue'] as const
const fieldLabels: Record<string, string> = { client: 'Cliente', reference: 'Referencia', productCode: 'Código de producto', executive: 'Ejecutivo comercial', delivery: 'Fecha de entrega', quantity: 'Cantidad pedida', unitPrice: 'Valor unitario', orderValue: 'Valor pedido', ingressDate: 'Fecha de ingreso', status: 'Estado', observation: 'Observación' }
fieldLabels.agreedDelivery = 'Nueva fecha acordada'
const emptyValues = (): TraficoValues => ({ client: '', reference: '', productCode: '', executive: '', delivery: null, agreedDelivery: null, quantity: null, unitPrice: null, orderValue: null, managerIngress: null })
const draftValues = ref<TraficoValues>(emptyValues()), restoreSource = ref(false), totalEdited = ref(false), form = ref<HTMLFormElement | null>(null)
const state = () => JSON.stringify([draft.value, draftValues.value, restoreSource.value])
const draftGroup = ref('')
const draftStatuses = computed(() => detail.value?.statusGroups.find(group => group.id === draftGroup.value)?.statuses ?? [])
const changed = computed(() => state() !== initial.value)
function setNumber(field: 'quantity' | 'unitPrice' | 'orderValue', value: number | null) {
  draftValues.value[field] = value
  if (field === 'orderValue') totalEdited.value = true
  else if (!totalEdited.value) draftValues.value.orderValue = draftValues.value.quantity === null || draftValues.value.unitPrice === null ? null
    : Number((draftValues.value.quantity * draftValues.value.unitPrice).toFixed(8))
}
function resetValues() {
  if (!detail.value?.sourceValues) return
  draftValues.value = { ...detail.value.sourceValues }; restoreSource.value = true; totalEdited.value = false
}
function historicalValue(values: TraficoValues, field: typeof editableFields[number]) {
  const value = values[field]
  return field === 'delivery' || field === 'agreedDelivery' ? date(value as string | null) : typeof value === 'number' || value === null ? number(value as number | null) : value || '—'
}
onBeforeRouteLeave(() => panel.value !== 'entry' || !changed.value || window.confirm('Tienes cambios de seguimiento sin guardar. ¿Salir y descartarlos?'))
const blocked = computed(() => saving.value || busy.value || detailLoading.value)
const date = (value: string | null) => value ? value.split('-').reverse().join('/') : 'Sin fecha'
const number = (value: number | null) => value === null ? 'Ver partidas / sin dato' : formatNumber(value)
const days = (value?: number | null) => value == null ? 'Sin dato' : formatNumber(value)
const bogotaDay = () => new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Bogota' }).format(new Date())
let currentDay = bogotaDay(), dayTimer: ReturnType<typeof setInterval> | undefined
function checkDay() {
  const next = bogotaDay()
  if (next !== currentDay) { currentDay = next; void refresh() }
}
onUnmounted(() => { clearInterval(dayTimer); document.removeEventListener('visibilitychange', checkDay) })
const sourceName = (kind: string) => ({ infoprod: 'InfoProd', remisiones: 'INF Remisiones', ops: 'Informe de OP', portal: 'Informe OPs del portal', snapshot: 'Informe original de Tráfico', retained: 'Datos conservados de cargas anteriores' })[kind] || kind
function close() {
  if (blocked.value) return
  if (panel.value === 'entry' && changed.value && !window.confirm('Tienes cambios sin guardar. ¿Cerrar el panel y descartarlos?')) return
  panel.value = null; panelError.value = ''
}
async function useBatch(id: string) {
  const loaded = await traficoService.batch(id)
  if (loaded.kind !== 'infoprod' && loaded.kind !== 'remisiones') {
    try { sessionStorage.removeItem('portal-trafico-preview') } catch { /* Optional recovery. */ }
    return
  }
  source.value = loaded.kind; await nextTick()
  batch.value = loaded; previewPage.value = 1
  preview.value = await traficoService.preview(id); panel.value = 'upload'
  try { sessionStorage.setItem('portal-trafico-preview', id) } catch { /* Optional recovery. */ }
}
async function completed(result: ReportJob | null) {
  if (result?.status !== 'Completed') return
  if (result.kind === 'trafico-apply') {
    batch.value = null; preview.value = null; panel.value = null; message.value = result.message || 'Tráfico actualizado.'
    try { sessionStorage.removeItem('portal-trafico-preview') } catch { /* Optional recovery. */ }
    await refresh()
  } else if (result.resultReportId) await useBatch(result.resultReportId)
}
function choose(event: Event) { file.value = (event.target as HTMLInputElement).files?.[0] ?? null; batch.value = null; preview.value = null; panelError.value = '' }
async function prepare() {
  if (!file.value || blocked.value) return
  if (!file.value.name.toLowerCase().endsWith('.xlsx') || file.value.size > 10 * 1024 * 1024 || !file.value.size) { panelError.value = 'Selecciona un Excel .xlsx de hasta 10 MB.'; return }
  panelError.value = ''
  try { await completed(await tasks.runFile(`trafico-${source.value}` as FileJobKind, file.value)) }
  catch (cause) { if (!isJobAbort(cause)) panelError.value = cause instanceof Error ? cause.message : 'No fue posible preparar la carga.' }
}
async function apply() {
  if (!batch.value || blocked.value) return
  panelError.value = ''
  try { await completed(await tasks.applyTrafico(batch.value.id, batch.value.version)) }
  catch (cause) { if (!isJobAbort(cause)) panelError.value = cause instanceof Error ? cause.message : 'No fue posible incorporar la carga.' }
}
async function resume() {
  try { await completed(await tasks.resume()) }
  catch (cause) { if (!isJobAbort(cause)) error.value = cause instanceof Error ? cause.message : 'No fue posible consultar el trabajo.' }
}
async function cancel() { try { await tasks.cancel() } catch (cause) { error.value = String(cause) } }
async function loadPreview() {
  if (!batch.value) return
  const id = batch.value.id, current = previewPage.value
  try { const result = await traficoService.preview(id, current); if (batch.value?.id === id && previewPage.value === current) preview.value = result }
  catch (cause) { panelError.value = cause instanceof Error ? cause.message : 'No fue posible consultar la vista previa.' }
}
watch(previewPage, loadPreview)
watch(source, () => { batch.value = null; preview.value = null; panelError.value = '' })
async function open(row: TraficoRow) {
  panel.value = 'entry'; detail.value = null; panelError.value = ''; detailLoading.value = true; section.value = 'tracking'; history.value = null; historyPage.value = 1; sourcePages.value = {}
  try {
    detail.value = await traficoService.get(row.id)
    const entry = detail.value.entry
    if (entry.values.agreedDelivery === undefined) entry.values.agreedDelivery = entry.values.delivery
    if (detail.value.sourceValues?.agreedDelivery === undefined && detail.value.sourceValues) detail.value.sourceValues.agreedDelivery = detail.value.sourceValues.delivery
    draft.value = { version: entry.version, ingressDate: entry.ingressDate, status: entry.status, observation: entry.observation }
    draftValues.value = { ...entry.values }; restoreSource.value = false; totalEdited.value = entry.manualFields?.includes('orderValue') ?? false
    draftGroup.value = detail.value.statusGroups.find(group => group.statuses.includes(entry.status))?.id ?? ''
    initial.value = state()
    history.value = await traficoService.history(row.id)
  } catch (cause) { panelError.value = cause instanceof Error ? cause.message : 'No fue posible consultar la OP.' }
  finally { detailLoading.value = false }
}
async function loadHistory() {
  if (!detail.value) return
  const id = detail.value.entry.id, current = historyPage.value
  try { const result = await traficoService.history(id, current); if (detail.value?.entry.id === id && historyPage.value === current) history.value = result }
  catch (cause) { panelError.value = cause instanceof Error ? cause.message : 'No fue posible consultar el historial.' }
}
watch(historyPage, loadHistory)
async function sourcePage(kind: string, current: number) {
  if (!detail.value || sourceLoading.value) return
  const id = detail.value.entry.id
  sourceLoading.value = true
  try {
    const result = await traficoService.source(id, kind, current)
    if (detail.value?.entry.id === id) { detail.value.sources[kind] = result.items; sourcePages.value[kind] = current }
  } catch (cause) { panelError.value = cause instanceof Error ? cause.message : 'No fue posible consultar las partidas.' }
  finally { sourceLoading.value = false }
}
async function save() {
  if (!detail.value || saving.value) return
  if (!reportNumericValidity(form.value)) return
  saving.value = true; panelError.value = ''
  const baseline = restoreSource.value ? detail.value.sourceValues! : detail.value.entry.values
  const fields = editableFields.filter(field => draftValues.value[field] !== baseline[field] && (field !== 'orderValue' || totalEdited.value))
  try { await traficoService.save(detail.value.entry.id, { ...draft.value, ...(fields.length ? { edits: { fields, values: draftValues.value } } : {}), ...(restoreSource.value ? { restoreSource: true } : {}) }); initial.value = state(); panel.value = null; message.value = 'Seguimiento guardado.'; await refresh() }
  catch (cause) { panelError.value = cause instanceof Error ? cause.message : 'No fue posible guardar. Tus cambios siguen en el formulario.' }
  finally { saving.value = false }
}
async function download() { if (exportJob.value?.status === 'Completed') await downloadReportJobResult(exportJob.value, 'TRAFICO.xlsx') }
async function exportFile(resumeOnly = false) {
  try { const result = resumeOnly ? await exports.resume() : await exports.runExport('trafico-export'); if (result?.status === 'Completed') await download() }
  catch (cause) { if (!isJobAbort(cause)) error.value = cause instanceof Error ? cause.message : 'No fue posible descargar Tráfico.' }
}
async function cancelExport() { try { await exports.cancel() } catch (cause) { error.value = String(cause) } }
onMounted(async () => {
  dayTimer = setInterval(checkDay, 60_000); document.addEventListener('visibilitychange', checkDay)
  void loadStatusGroups(); void loadSources()
  await resume(); void exportFile(true)
  if (!panel.value && canEdit.value) {
    try { const id = sessionStorage.getItem('portal-trafico-preview'); if (id) { const value = await traficoService.batch(id); if (value.state === 'Preview') await useBatch(id) } } catch { /* An expired or revoked preview is not restored. */ }
  }
})
</script>

<template>
  <AppLayout><div class="rw-workspace trafico-shell">
    <PageHeader eyebrow="COMERCIAL · REPORTES" title="Tráfico" description="Consulta las OP y conserva su seguimiento entre cargas.">
      <button v-if="sourceSummary?.pendingOrders" class="rw-button rw-button-outlined" type="button" aria-haspopup="dialog" :disabled="blocked" @click="openIssues"><AlertCircle :size="17" /> Incidencias ({{ sourceSummary.pendingOrders }})</button>
      <button class="rw-button rw-button-outlined" type="button" :disabled="loading" @click="refresh">Actualizar consulta</button>
      <button v-if="auth.hasPermission('commercial.reports.export')" class="rw-button rw-button-outlined" type="button" :disabled="exporting" @click="exportFile()"><Download :size="17" /> Descargar Tráfico</button>
      <button v-if="canEdit" class="rw-button rw-button-primary" type="button" :disabled="busy" @click="panel = 'upload'; panelError = ''"><Upload :size="17" /> Actualizar datos</button>
    </PageHeader>
    <p v-if="error || loadError" class="rw-error" role="alert">{{ error || loadError }} <button type="button" class="rw-button rw-button-subtle" @click="refresh">Volver a consultar</button></p>
    <p v-if="message" class="rw-success" role="status">{{ message }}</p>
    <ReportJobStatus :job="job" :working="working" @resume="resume" @cancel="cancel" />
    <ReportJobStatus :job="exportJob" :working="exportWorking" @resume="exportFile(true)" @cancel="cancelExport" @download="download" />
    <p v-if="sourceError" class="rw-error" role="alert">{{ sourceError }} <button type="button" class="rw-button rw-button-subtle" @click="loadSources">Reintentar</button></p>
    <section class="rw-result-surface" aria-label="Tablero de Tráfico">
      <div class="trafico-filters">
        <label><span>Buscar OP, cliente, referencia, ejecutivo o estado original</span><input v-model="search" maxlength="200" type="search" placeholder="Buscar en Tráfico" /></label>
        <label v-if="sourceSummary"><span>Estado original del informe</span><select v-model="sourceStatus"><option value="">Todos los estados originales</option><option v-for="entry in sourceSummary.statuses" :key="entry.status" :value="entry.status">{{ entry.status }}</option></select></label><label><span>Grupo de seguimiento</span><select v-model="statusGroup" aria-label="Grupo de estados" :disabled="!statusGroups.length" @change="status = ''"><option value="">Todos los grupos</option><option v-for="group in statusGroups" :key="group.id" :value="group.id">{{ group.name }}</option></select></label>
        <label><span>Estado de seguimiento</span><select v-model="status" aria-label="Estado" :disabled="!statusGroup"><option value="">{{ statusGroup ? 'Todos los estados del grupo' : 'Selecciona un grupo' }}</option><option v-for="value in filteredStatuses" :key="value" :value="value">{{ statusLabel(value) }}</option></select></label>
        <label><span>Ingreso desde</span><input v-model="from" type="date" /></label><label><span>Ingreso hasta</span><input v-model="to" type="date" /></label>
      </div>
      <p v-if="catalogError" class="rw-error" role="alert">{{ catalogError }} <button type="button" class="rw-button rw-button-subtle" @click="loadStatusGroups">Reintentar estados</button></p>
      <p v-if="loading" class="rw-empty" role="status">Cargando Tráfico…</p>
      <p v-else-if="!items.length" class="rw-empty">{{ search || statusGroup || status || sourceStatus || from || to ? 'No hay OP que coincidan con estos filtros.' : 'Carga InfoProd o INF Remisiones para incorporar las OP a Tráfico.' }}</p>
      <p v-else class="trafico-board-hint">Desplaza la tabla para consultar todas las columnas. La OP y la edición permanecen visibles.</p>
      <WorkspacePagination v-if="total" v-model="page" class="trafico-pagination trafico-pagination-top" :total="total" :page-size="pageSize" :disabled="loading" label="Páginas de Tráfico al inicio" />
      <div v-if="items.length && !loading" class="trafico-table-scroll trafico-board-scroll" tabindex="0" role="region" aria-label="Datos de Tráfico con desplazamiento horizontal"><table class="trafico-table"><caption class="sr-only">Seguimiento actual de las OP de Tráfico</caption><thead><tr><th>OP</th><th>Cliente / referencia</th><th>Ejecutivo comercial</th><th>Ingreso</th><th>Entrega</th><th>Cantidad pedida</th><th>Valor unitario</th><th>Valor pedido</th><th>Estado del informe / seguimiento</th><th class="trafico-schedule-heading">Nueva fecha acordada</th><th class="trafico-schedule-heading">Días en tránsito</th><th class="trafico-schedule-heading">Días acordados hábiles</th><th class="trafico-schedule-heading">Semáforo</th><th class="trafico-action-heading"><span class="sr-only">Acción</span></th></tr></thead><tbody>
        <tr v-for="row in items" :key="row.id"><td data-label="OP"><strong>{{ row.op }}</strong></td><td data-label="Cliente / referencia">{{ row.values.client || 'Sin dato de origen' }}<small>{{ row.values.productCode }} · {{ row.values.reference || 'Sin referencia de origen' }}</small></td><td data-label="Ejecutivo">{{ row.values.executive || '—' }}</td><td data-label="Ingreso">{{ date(row.ingressDate) }}</td><td data-label="Entrega">{{ date(row.values.delivery) }}</td><td data-label="Cantidad pedida" class="trafico-number">{{ number(row.values.quantity) }}</td><td data-label="Valor unitario" class="trafico-number">{{ number(row.values.unitPrice) }}</td><td data-label="Valor pedido" class="trafico-number">{{ number(row.values.orderValue) }}</td><td data-label="Estado" class="trafico-status-cell"><span class="trafico-status" :class="{ 'trafico-status-unconfirmed': row.status === 'POR CONFIRMAR' }">{{ row.displayStatus || statusLabel(row.status) }}</span><small v-if="row.status === 'POR CONFIRMAR'">Equivalencia sin confirmar</small><small v-if="row.observation && !row.observation.startsWith('Importado del informe original.')">{{ row.observation }}</small></td><td data-label="Nueva fecha acordada" class="trafico-schedule-cell">{{ row.values.agreedDelivery ? date(row.values.agreedDelivery) : 'Sin fecha acordada' }}</td><td data-label="Días en tránsito" class="trafico-schedule-cell trafico-number">{{ days(row.schedule?.transitBusinessDays) }}</td><td data-label="Días acordados hábiles" class="trafico-schedule-cell trafico-number">{{ days(row.schedule?.agreedBusinessDays) }}</td><td data-label="Semáforo" class="trafico-schedule-cell trafico-signal-cell"><TraficoScheduleBadge :schedule="row.schedule" /></td><td class="trafico-action"><button type="button" class="trafico-icon-button" :aria-label="`${canEdit ? 'Editar seguimiento' : 'Consultar OP'} ${row.op}`" :title="canEdit ? 'Editar' : 'Consultar'" @click="open(row)"><Pencil v-if="canEdit" :size="18" aria-hidden="true" /><Eye v-else :size="18" aria-hidden="true" /></button></td></tr>
      </tbody></table></div>
      <WorkspacePagination v-model="page" class="trafico-pagination" :total="total" :page-size="pageSize" :disabled="loading" label="Páginas de Tráfico" />
    </section>
  </div>
  <RmfcSidePanel v-if="panel" :title="panel === 'issues' ? 'Incidencias de Tráfico' : panel === 'upload' ? 'Actualizar datos de Tráfico' : `Seguimiento · OP ${detail?.entry.op || ''}`" :busy="blocked" :wide="panel === 'upload'" @close="close">
    <div class="trafico-panel-content">
    <p v-if="panelError" class="rw-error" role="alert">{{ panelError }}</p>
    <template v-if="panel === 'issues'">
      <p class="trafico-note">Revisa el ingreso de estas OP para incorporarlas al seguimiento.</p>
      <p v-if="issueLoading" role="status">Consultando incidencias…</p>
      <p v-else-if="!issues?.items.length" class="rw-empty">No hay incidencias de ingreso pendientes.</p>
      <article v-for="issue in issues?.items ?? []" :key="issue.op" class="trafico-source">
        <h3>OP {{ issue.op }}</h3>
        <p>{{ issue.reason }}</p>
        <div v-for="fact in issue.rows" :key="fact.row">
          <p><strong>{{ fact.client }}</strong> · {{ fact.reference }}</p>
          <p>Ingreso original: {{ fact.managerIngress ? date(fact.managerIngress) : fact.original?.B || 'Sin dato' }} · Entrega: {{ date(fact.delivery ?? null) }}</p>
          <small>{{ fact.sheet }} · fila {{ fact.row }}</small>
        </div>
      </article>
      <WorkspacePagination v-if="issues" v-model="issuePage" :total="issues.totalCount" :page-size="10" :disabled="issueLoading" label="Incidencias de Tráfico" />
    </template>
    <template v-else-if="panel === 'upload'">
      <p class="trafico-note">Carga únicamente la fuente que necesites. Tráfico es el resultado; no tienes que subirlo en cada actualización.</p>
      <div class="trafico-form"><label>Tipo de archivo<select v-model="source" :disabled="busy"><option value="infoprod">InfoProd · descarga de Manager</option><option value="remisiones">INF Remisiones · histórico o complemento</option></select></label>
        <label>Archivo Excel<input type="file" accept=".xlsx" :disabled="busy" @change="choose" /></label>
        <p class="trafico-note">La fecha de ingreso se toma del informe que incorpores, también para las OP existentes. Se conservan su estado y observación.</p>
        <button type="button" class="rw-button rw-button-outlined" :disabled="!file || busy" @click="prepare">{{ busy ? 'Procesando…' : 'Preparar vista previa' }}</button>
      </div>
      <section v-if="batch" class="trafico-preview"><h3>Vista previa · {{ batch.fileName }}</h3>
        <p>{{ formatNumber(batch.sourceRows) }} filas · {{ formatNumber(batch.totalOrders) }} OP · {{ formatNumber(batch.newOrders) }} nuevas · {{ formatNumber(batch.updatedOrders) }} por actualizar · {{ formatNumber(batch.unchangedOrders) }} sin cambios</p>
        <p v-if="batch.ignoredRows" class="trafico-note">{{ formatNumber(batch.ignoredRows) }} filas sin OP quedan fuera de la carga; el original se conserva.</p>
        <div v-if="preview" class="trafico-table-scroll"><table class="trafico-table"><thead><tr><th>OP</th><th>Resultado</th><th>Partidas conservadas</th></tr></thead><tbody><tr v-for="item in preview.items" :key="item.op"><td>{{ item.op }}</td><td>{{ item.action }}</td><td>{{ formatNumber(item.partCount) }}</td></tr></tbody></table></div>
        <WorkspacePagination v-if="preview" v-model="previewPage" :total="preview.totalCount" :page-size="20" :disabled="busy" label="Páginas de la vista previa" />
        <p class="trafico-note">Las partidas se conservan por fuente. No se suman cantidades ni valores repetidos de remisión o factura. Una celda vacía de una nueva fuente no borra información de otra fuente.</p>
        <button v-if="batch.state === 'Preview'" type="button" class="rw-button rw-button-primary" :disabled="busy" @click="apply">Confirmar e incorporar datos</button>
        <p v-else class="rw-success">Este archivo ya fue incorporado. No se aplicará una segunda vez.</p>
      </section>
    </template>
    <template v-else>
      <p v-if="detailLoading" role="status">Consultando OP…</p>
      <template v-if="detail && !detailLoading">
        <p v-if="detail.entry.sourceStatus" class="trafico-note">Estado original del informe: <strong>{{ detail.entry.sourceStatus }}</strong>. El estado de seguimiento se confirma por separado.</p><h3>{{ detail.entry.values.client }}</h3><p class="trafico-note">{{ detail.entry.values.reference }}</p>        <p v-if="detail.deliveryOrigin" class="trafico-note">Entrega estimada tomada del Control: {{ detail.deliveryOrigin.sheet }}, filas {{ detail.deliveryOrigin.rows.join(", ") }}.</p>
        <div class="trafico-tabs"><button type="button" :class="{ active: section === 'tracking' }" @click="section = 'tracking'">Seguimiento</button><button type="button" :class="{ active: section === 'documents' }" @click="section = 'documents'">Documentos y valores</button></div>
        <template v-if="section === 'tracking'">

          <p v-if="changed" class="trafico-note">Tienes cambios sin guardar.</p>
          <form ref="form" class="trafico-form trafico-edit-grid" @submit.prevent="save">
            <label>OP<input :value="detail.entry.op" readonly aria-readonly="true" /></label>
            <label>Cliente<input v-model="draftValues.client" maxlength="1000" :disabled="saving || !detail.canEdit" /></label>
            <label class="trafico-field-wide">Referencia<textarea v-model="draftValues.reference" rows="2" maxlength="1000" :disabled="saving || !detail.canEdit" /></label>
            <label>Código de producto<input v-model="draftValues.productCode" maxlength="1000" :disabled="saving || !detail.canEdit" /></label>
            <label>Ejecutivo comercial<input v-model="draftValues.executive" maxlength="1000" :disabled="saving || !detail.canEdit" /></label>
            <label>Fecha de ingreso<input v-model="draft.ingressDate" required type="date" min="2000-01-01" max="2100-12-31" :disabled="saving || !detail.canEdit" /></label>
            <label>Fecha de entrega<input :value="draftValues.delivery || ''" type="date" min="2000-01-01" max="2100-12-31" :disabled="saving || !detail.canEdit" @input="draftValues.delivery = ($event.target as HTMLInputElement).value || null" /></label>
            <label>Nueva fecha acordada<input :value="draftValues.agreedDelivery || ''" type="date" min="2000-01-01" max="2100-12-31" :disabled="saving || !detail.canEdit" @input="draftValues.agreedDelivery = ($event.target as HTMLInputElement).value || null" /></label>
            <p class="trafico-note">Inicialmente sigue la fecha de entrega. Puedes guardar una nueva promesa sin cambiar la entrega original. Los indicadores se actualizan al guardar.</p>
            <section class="trafico-schedule-summary trafico-field-wide" aria-label="Indicadores de la OP guardada">
              <h4>Seguimiento de la fecha acordada</h4><TraficoScheduleBadge :schedule="detail.entry.schedule" />
              <dl class="trafico-values"><div><dt>Días en tránsito</dt><dd>{{ days(detail.entry.schedule?.transitBusinessDays) }}</dd></div><div><dt>Días acordados hábiles</dt><dd>{{ days(detail.entry.schedule?.agreedBusinessDays) }}</dd></div></dl>
              <p class="trafico-note">Días hábiles desde el ingreso; tránsito hasta el primer registro de entrega o anulación. Corte: {{ date(detail.entry.schedule?.asOf || null) }}.<template v-if="detail.entry.schedule?.firstClosedOn"> Primer cierre: {{ date(detail.entry.schedule.firstClosedOn) }}.</template></p>
              <p v-if="changed" class="trafico-note">Estos indicadores corresponden a los datos guardados.</p>
            </section>
            <label>Cantidad pedida<NumericInput :model-value="draftValues.quantity" :max-fraction-digits="8" :disabled="saving || !detail.canEdit" @update:model-value="setNumber('quantity', $event)" /></label>
            <label>Valor unitario<NumericInput :model-value="draftValues.unitPrice" :max-fraction-digits="8" :disabled="saving || !detail.canEdit" @update:model-value="setNumber('unitPrice', $event)" /></label>
            <label>Valor pedido<NumericInput :model-value="draftValues.orderValue" :max-fraction-digits="8" :disabled="saving || !detail.canEdit" @update:model-value="setNumber('orderValue', $event)" /></label>
            <p class="trafico-note">El valor pedido se calcula con cantidad y valor unitario hasta que lo edites directamente.</p>
            <label>Grupo de estados<select v-model="draftGroup" aria-label="Grupo de estados" required :disabled="saving || !detail.canEdit" @change="draft.status = ''"><option value="" disabled>Selecciona un grupo</option><option v-for="group in detail.statusGroups" :key="group.id" :value="group.id">{{ group.name }}</option></select></label>
            <label>Estado actual<select v-model="draft.status" aria-label="Estado actual" required :disabled="saving || !detail.canEdit || !draftGroup"><option value="" disabled>Selecciona un estado</option><option v-for="value in draftStatuses" :key="value" :value="value">{{ statusLabel(value) }}</option></select></label>
            <label class="trafico-field-wide">Observación<textarea v-model="draft.observation" rows="4" maxlength="4000" :disabled="saving || !detail.canEdit" /></label>
            <div v-if="detail.canEdit && detail.entry.manualFields?.length" class="trafico-field-wide"><button type="button" class="rw-button rw-button-subtle" :disabled="saving || !detail.sourceValues" @click="resetValues">Restaurar datos de origen</button><p class="trafico-note">Las correcciones se conservan entre cargas. Restaurar permite volver a los datos del informe al guardar.</p></div>
            <button v-if="detail.canEdit" type="submit" class="rw-button rw-button-primary" :disabled="saving">{{ saving ? 'Guardando…' : 'Guardar seguimiento' }}</button>
          </form>
          <section class="trafico-history"><h3>Historial de seguimiento</h3><ol v-if="history?.items.length"><li v-for="event in history.items" :key="event.id"><strong>{{ statusLabel(event.status) }}</strong><small>{{ new Date(event.occurredAt).toLocaleString('es-CO', { timeZone: 'America/Bogota' }) }} · {{ event.actor }}</small><p>{{ event.observation || 'Sin observación' }}</p><small>Ingreso: {{ date(event.ingressDate) }}</small><small v-if="event.changedFields?.length">Campos: {{ event.changedFields.map(field => fieldLabels[field] || field).join(', ') }}</small><details v-if="event.values"><summary>Ver datos guardados</summary><dl class="trafico-values"><div v-for="field in editableFields" :key="field"><dt>{{ fieldLabels[field] }}</dt><dd>{{ historicalValue(event.values, field) }}</dd></div></dl></details></li></ol><p v-else class="trafico-note">Las actualizaciones que guardes aparecerán aquí con fecha y usuario.</p><WorkspacePagination v-if="history && history.totalCount > 10" v-model="historyPage" :total="history.totalCount" :page-size="10" label="Historial de la OP" /></section>
        </template>
        <template v-else>
          <dl class="trafico-values"><div><dt>Cantidad pedida</dt><dd>{{ number(detail.entry.values.quantity) }}</dd></div><div><dt>Valor unitario</dt><dd>{{ number(detail.entry.values.unitPrice) }}</dd></div><div><dt>Valor pedido</dt><dd>{{ number(detail.entry.values.orderValue) }}</dd></div></dl>
          <section v-for="(facts, kind) in detail.sources" :key="kind" class="trafico-source"><h3>{{ sourceName(String(kind)) }} · {{ formatNumber(detail.sourceCounts[kind] ?? facts.length) }} registros</h3><article v-for="(fact, index) in facts" :key="index"><p><strong>{{ fact.file }}</strong><small>{{ fact.sheet }}{{ fact.row ? ` · Fila ${fact.row}` : '' }}</small></p><p>{{ fact.client }} · {{ fact.productCode }} · {{ fact.reference }}</p><p>Cantidad: {{ number(fact.quantity) }} · Valor unitario: {{ number(fact.unitPrice) }}</p><p v-if="fact.sourceStatus">Estado original: {{ fact.sourceStatus }} · Valor pedido: {{ number(fact.orderValue ?? null) }}</p><p v-if="fact.remission">Remisión {{ fact.remission }} · {{ date(fact.remissionDate) }} · {{ number(fact.remissionValue) }}</p><p v-if="fact.invoice">Factura {{ fact.invoice }} · {{ date(fact.invoiceDate) }} · {{ number(fact.invoiceValue) }}</p></article><WorkspacePagination v-if="(detail.sourceCounts[kind] ?? 0) > 20" :model-value="sourcePages[kind] || 1" :total="detail.sourceCounts[kind]!" :page-size="20" :disabled="sourceLoading" :label="`Partidas de ${sourceName(String(kind))}`" @update:model-value="sourcePage(String(kind), $event)" /></section>
          <p class="trafico-note">Cada importe pertenece a su fila de origen. No representa una suma de documentos compartidos ni determina el estado de producción.</p>
        </template>
      </template>
    </template>
    </div>
  </RmfcSidePanel>
  </AppLayout>
</template>
