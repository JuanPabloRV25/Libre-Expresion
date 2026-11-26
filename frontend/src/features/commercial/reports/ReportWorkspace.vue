<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref } from 'vue'
import { onBeforeRouteLeave, onBeforeRouteUpdate, useRoute, useRouter } from 'vue-router'
import { ArrowLeft, Download, Pencil, Plus, ShieldCheck } from '@lucide/vue'
import AppLayout from '../../../layouts/AppLayout.vue'
import PageHeader from '../../../components/PageHeader.vue'
import { useAuthStore } from '../../../stores/auth'
import { reportService } from './reportService'
import ReportResultTable from './ReportResultTable.vue'
import ReportRowEditor from './ReportRowEditor.vue'
import ReportRemissionEditor from './ReportRemissionEditor.vue'
import ReportSaleCorrection from './ReportSaleCorrection.vue'
import ReportReviewSummary from './ReportReviewSummary.vue'
import ReportExceptionCase from './ReportExceptionCase.vue'
import ReportIncidenceList from './ReportIncidenceList.vue'
import ReportSourceIdentity from './ReportSourceIdentity.vue'
import { pendingReviewCases } from './reportReviewPresentation'
import { preparedReportTotal } from './preparedReport'
import type { ReviewCase, ReviewFinding, SalesGroup, SalesReport } from './types'
import { isJobAbort, useReportJob } from './useReportJob'
import { downloadReportJobResult } from './reportJobsService'
import ReportJobStatus from './ReportJobStatus.vue'
import TrashManager from './TrashManager.vue'
import './workspace.css'
import { formatNumber } from '../../../utils/numberFormat'
const props = withDefaults(defineProps<{ initialReport: SalesReport; mode?: 'sales' | 'monthly' }>(), { mode: 'sales' })
const router = useRouter(), route = useRoute()
const monthly = computed(() => props.mode === 'monthly')
const listRoute = computed(() => `/commercial/reports/${monthly.value ? 'monthly' : 'sales'}`)
const listLabel = computed(() => monthly.value ? 'Informe mensual' : 'Reporte de ventas')
const auth = useAuthStore(), report = ref<SalesReport>(props.initialReport), error = ref(''), message = ref('')
const trash = ref<InstanceType<typeof TrashManager> | null>(null), trashRows = ref<SalesGroup[]>([])
function trashTarget(row: SalesGroup) { return { id: row.key, version: report.value.version, label: `${row.number} · OP ${row.op} · ${row.client} · ${row.details.join(' / ')}` } }
function trashChanged(updated: SalesReport | null) { if (updated) { saved(updated); message.value = 'Informe actualizado. La nueva versión necesita aprobación.' } }
const exportTasks = useReportJob(`sales-export:${props.initialReport.id}`), { job: exportJob, working: exportWorking, busy: exportBusy } = exportTasks
const editingEnabled = ref(false), editingRow = ref<SalesGroup | null>(null), downloading = ref(false), approving = ref(false), savingFactura = ref('')
const editorDirty = ref(false), caseDirty = ref(false), tableDirty = ref(false)
const showRemission = ref(false), remissionDirty = ref(false), remissionWorking = ref(false)
const correctingSale = ref<SalesGroup | null>(null), correctionDirty = ref(false)
const reviewRegion = ref<HTMLElement | null>(null)
const downloadChoice = ref<HTMLDialogElement | null>(null), downloadKind = ref<'draft' | 'final'>('draft')
const showReview = ref(false), selectedFindingId = ref('')
const preparation = computed(() => report.value.data.preparation!)
const review = computed(() => preparation.value.review)
const pending = computed(() => review.value ? pendingReviewCases(review.value) : [])
const incidences = computed(() => pending.value.flatMap(item => item.findings.filter(finding => finding.resolution === 'pending').map(finding => ({ item, finding }))))
const activeIncidence = computed(() => incidences.value.find(value => value.finding.id === selectedFindingId.value) ?? incidences.value[0])
const incidenceIndex = computed(() => incidences.value.findIndex(value => value.finding.id === activeIncidence.value?.finding.id))
const canEdit = computed(() => auth.hasPermission('commercial.reports.edit') && report.value.canEdit !== false)
const canExport = computed(() => auth.hasPermission('commercial.reports.export'))
const dirty = computed(() => editorDirty.value || caseDirty.value || tableDirty.value || remissionDirty.value || correctionDirty.value)
const busy = computed(() => downloading.value || approving.value || !!savingFactura.value || exportBusy.value || remissionWorking.value)
const total = computed(() => preparedReportTotal(report.value.groups, preparation.value.changes))
const totalDisplay = computed(() => total.value === null ? 'Sin determinar' : formatNumber(total.value, { maximumFractionDigits: 2 }))
function saved(updated: SalesReport) {
  // Exact file evidence recovered by GET for older snapshots remains applicable
  // after a cell edit only while the immutable source and finding are unchanged.
  if (updated.data.currentSourceId === report.value.data.currentSourceId && updated.data.sha256 === report.value.data.sha256) {
    const previous = report.value.data.preparation?.review?.cases.flatMap(item => item.findings) ?? []
    for (const item of updated.data.preparation?.review?.cases ?? []) {
      if (item.scope !== 'file') continue
      for (const finding of item.findings) {
        const evidence = previous.find(value => value.id === finding.id && value.reason === finding.reason)?.sourceRows
        if (!finding.sourceRows?.length && evidence?.length) finding.sourceRows = evidence.map(row => ({
          ...row, cells: row.cells.map(cell => ({ ...cell })),
        }))
      }
    }
  }
  report.value = updated; editingRow.value = null; editorDirty.value = false; caseDirty.value = false; error.value = ''
  selectedFindingId.value = activeIncidence.value?.finding.id ?? ''
  message.value = 'Cambios guardados. Los pendientes y las descargas reflejan esta versión.'
  if (review.value && !pending.value.length) { showReview.value = false; message.value = 'Sin excepciones pendientes. Puedes aprobar el contenido guardado.' }
}
async function openReview() { showReview.value = true; await nextTick(); reviewRegion.value?.focus(); reviewRegion.value?.scrollIntoView({ block: 'start', behavior: 'smooth' }) }
function remissionSaved(updated: SalesReport) {
  saved(updated); showRemission.value = false; remissionDirty.value = false
  message.value = 'Remisión agregada. La tabla y el total incluyen los datos guardados.'
}
async function selectIncidence(value: { item: ReviewCase; finding: ReviewFinding }) {
  if (dirty.value || busy.value) return
  selectedFindingId.value = value.finding.id
  await nextTick()
  const target = document.getElementById('rw-active-incidence')
  target?.focus()
  target?.scrollIntoView({ block: 'start', behavior: 'smooth' })
}
async function openComplete() { await router.push(`/commercial/reports/monthly/${report.value.id}`) }
function editCase(key: string) { editingRow.value = report.value.groups.find(row => row.key === key) ?? null }
function correctSale(key: string) {
  if (!canEdit.value || dirty.value || busy.value) return
  editingRow.value = null
  correctingSale.value = report.value.groups.find(row => row.key === key) ?? null
}
function correctionSaved(updated: SalesReport) { correctingSale.value = null; correctionDirty.value = false; saved(updated) }
async function saveFactura(value: { key: string; factura: string }) {
  if (!canEdit.value || busy.value || caseDirty.value || editorDirty.value) return
  savingFactura.value = value.key; error.value = ''
  try { saved(await reportService.savePrepared(report.value, [value])) }
  catch (e) { error.value = e instanceof Error ? e.message : 'No fue posible guardar FACTURA. El texto sigue disponible.' }
  finally { savingFactura.value = '' }
}
async function approve() {
  if (dirty.value || !report.value.canApprove || !canEdit.value) return
  approving.value = true; error.value = ''
  try { report.value = await reportService.approve(report.value); message.value = 'Contenido aprobado. Ya puedes descargar VENTAS MES.' }
  catch (e) { error.value = e instanceof Error ? e.message : 'No fue posible aprobar. Revisa los pendientes de esta versión.' }
  finally { approving.value = false }
}
async function exportReport(kind: 'draft' | 'final') {
  downloading.value = true; error.value = ''; downloadChoice.value?.close()
  try {
    const result = await exportTasks.runExport(kind === 'draft' ? 'sales-export-draft' : 'sales-export', report.value.id, report.value.version)
    if (result?.status === 'Completed') await downloadCompleted()
  } catch (e) { if (!isJobAbort(e)) error.value = e instanceof Error ? e.message : 'No fue posible descargar. Puedes volver a intentarlo.' }
  finally { downloading.value = false }
}
async function downloadCompleted() {
  const value = exportJob.value; if (value?.status !== 'Completed') return
  const draft = value.kind === 'sales-export-draft'
  await downloadReportJobResult(value, `${draft ? 'BORRADOR-' : ''}VENTAS-MES-${report.value.id}.xlsx`)
  message.value = draft ? 'Borrador descargado con los datos guardados. El archivo está identificado como BORRADOR.' : 'VENTAS MES aprobado descargado con los datos de esta versión.'
}
async function resumeExport() {
  try { const result = await exportTasks.resume(); if (result?.status === 'Completed') await downloadCompleted() }
  catch (e) { if (!isJobAbort(e)) error.value = e instanceof Error ? e.message : 'No fue posible consultar la descarga.' }
}
async function cancelExport() { try { await exportTasks.cancel() } catch (e) { error.value = e instanceof Error ? e.message : 'No fue posible cancelar.' } }
async function retryDownload() { try { await downloadCompleted() } catch (e) { error.value = e instanceof Error ? e.message : 'No fue posible descargar el resultado.' } }
async function download(kind: 'draft' | 'final') {
  downloadKind.value = kind
  if (dirty.value) { await nextTick(); downloadChoice.value?.showModal() } else await exportReport(kind)
}
function closeEditor() { editingRow.value = null; editorDirty.value = false }
function protect(event: BeforeUnloadEvent) { if (dirty.value) { event.preventDefault(); event.returnValue = '' } }
function allowNavigation() { return !dirty.value || window.confirm('Hay cambios sin guardar. ¿Quieres salir y descartarlos?') }
onBeforeRouteLeave(allowNavigation)
onBeforeRouteUpdate(allowNavigation)
onMounted(() => {
  window.addEventListener('beforeunload', protect)
  if (canExport.value) void resumeExport()
  if (!monthly.value && route.query.review === '1' && activeIncidence.value) void openReview()
})
onUnmounted(() => window.removeEventListener('beforeunload', protect))
</script>
<template>
  <AppLayout>
    <div class="rw-workspace">
      <PageHeader eyebrow="COMERCIAL · REPORTES" :title="monthly ? 'Informe mensual' : 'Reporte de ventas'"><RouterLink class="rw-button rw-button-outlined" :to="listRoute"><ArrowLeft :size="17" />{{ listLabel }}</RouterLink></PageHeader>
      <p v-if="error" class="rw-error" role="alert">{{ error }}</p><p v-if="message" class="rw-success" role="status">{{ message }}</p>
      <ReportJobStatus :job="exportJob" :working="exportWorking" @resume="resumeExport" @cancel="cancelExport" @download="retryDownload" />
      <ReportReviewSummary v-if="!monthly && review" :report="report" :editable="canEdit" :exportable="canExport" :busy="busy" :dirty="dirty" @resolve="openReview" @complete="openComplete" @draft="download('draft')" @approve="approve" @final="download('final')" />
      <section v-else-if="!monthly" class="rw-review-summary rw-previous-version"><header><div><h2>Reporte de ventas</h2><ReportSourceIdentity :source-file="report.data.sourceFile" :version="report.version" /></div><button type="button" class="rw-button rw-button-outlined" @click="openComplete">Ver informe completo</button></header></section>
      <div v-if="!monthly && showReview && activeIncidence" ref="reviewRegion" class="rw-review-region rw-incidence-layout" tabindex="-1"><ReportIncidenceList :report="report" :selected-id="activeIncidence.finding.id" :locked="dirty || busy" @select="selectIncidence" /><div id="rw-active-incidence" class="rw-active-incidence" tabindex="-1"><ReportExceptionCase :key="`${activeIncidence.item.id}:${activeIncidence.finding.id}:${report.version}`" :report="report" :item="activeIncidence.item" :finding-id="activeIncidence.finding.id" :index="incidenceIndex" :total="incidences.length" hide-navigation :editable="canEdit && !tableDirty && !editorDirty" @dirty="caseDirty = $event" @saved="saved" @edit="editCase" @correct-sale="correctSale" /></div></div>
      <section v-if="monthly" class="rw-result-surface" aria-labelledby="rw-result-title">
        <header class="rw-result-heading"><div class="rw-result-identity"><div><h2 id="rw-result-title">INFORME DE VENTAS MENSUAL</h2><ReportSourceIdentity :source-file="report.data.sourceFile" :version="report.version" /><span>{{ report.groups.length }} registros</span></div></div><button v-if="canEdit" type="button" :class="['rw-button', editingEnabled ? 'rw-button-selected' : 'rw-button-subtle']" :aria-pressed="editingEnabled" :disabled="busy || caseDirty || tableDirty" @click="editingEnabled = !editingEnabled"><Pencil :size="16" />{{ editingEnabled ? 'Terminar edición' : 'Editar otros campos' }}</button></header>
        <div class="rw-review-actions rw-monthly-actions">
          <TrashManager ref="trash" kind="rows" :report-id="report.id" :targets="trashRows.map(trashTarget)" :disabled="busy || dirty || !!editingRow || !!correctingSale || showRemission" @changed="trashChanged" />
          <button v-if="canEdit" type="button" class="rw-button rw-button-outlined" :disabled="busy || dirty || !!editingRow" @click="showRemission = true"><Plus :size="18" />Agregar remisión</button>
          <button v-if="canEdit && report.canApprove && !report.canExportFinal" type="button" class="rw-button rw-button-primary" :disabled="busy || dirty" @click="approve"><ShieldCheck :size="18" />Aprobar informe</button>
          <button v-if="canExport && report.canExportFinal" type="button" class="rw-button rw-button-primary" :disabled="busy || dirty" @click="download('final')"><Download :size="18" />Descargar informe</button>
        </div>
        <p v-if="dirty" class="rw-small-note rw-monthly-note">Hay cambios sin guardar. Guarda tus cambios para incluirlos en la aprobación y el archivo final.</p>
        <div class="rw-worksheet-heading"><div><h3>VENTAS</h3><p>Diez columnas del archivo VENTAS MES</p></div><div class="rw-worksheet-total" aria-label="Total de VALOR_BRUT"><span>TOTAL · VALOR_BRUT</span><strong>{{ totalDisplay }}</strong><small v-if="total === null">Hay importes por completar o confirmar.</small></div></div><ReportResultTable :rows="report.groups" :deletable="auth.hasPermission('commercial.reports.delete_rows')" :locked="busy || dirty || !!editingRow || showRemission" @visible-rows="trashRows = $event" @delete="trash?.openDelete([trashTarget($event)])" :changes="preparation.changes" :review="review" :editable="canEdit && editingEnabled && !caseDirty && !tableDirty" :factura-editable="canEdit && !caseDirty && !editorDirty && !downloading && !approving" :saving-factura="savingFactura" @dirty="tableDirty = $event" @save-factura="saveFactura" @edit="editingRow = $event" />
      </section>
      <ReportRemissionEditor v-if="monthly && showRemission && canEdit" :report="report" @dirty="remissionDirty = $event" @working="remissionWorking = $event" @close="showRemission = false" @saved="remissionSaved" />
      <ReportRowEditor v-if="editingRow && canEdit" :key="editingRow.key" :report="report" :row="editingRow" @dirty="editorDirty = $event" @close="closeEditor" @saved="saved" @download="download('draft')" @correct-sale="correctSale" />
      <ReportSaleCorrection v-if="correctingSale && canEdit" :report="report" :row="correctingSale" @dirty="correctionDirty = $event" @close="correctingSale = null" @saved="correctionSaved" />
      <dialog ref="downloadChoice" class="rw-download-dialog" aria-labelledby="rw-download-choice"><h2 id="rw-download-choice">Hay cambios sin guardar</h2><p>La descarga contiene la versión guardada. Lo que estás escribiendo seguirá aquí.</p><div><button type="button" class="rw-button rw-button-outlined" @click="exportReport(downloadKind)">Descargar versión guardada</button><button type="button" class="rw-button rw-button-subtle" @click="downloadChoice?.close()">Volver y guardar mis cambios</button></div></dialog>
    </div>
  </AppLayout>
</template>
<style scoped>
.rw-incidence-layout { display: grid; grid-template-columns: minmax(290px, 340px) minmax(0, 1fr); gap: 20px; align-items: start; }
.rw-active-incidence { min-width: 0; scroll-margin-top: 20px; }
.rw-monthly-actions { margin: 0; padding: 0 24px 20px; }
.rw-monthly-note { padding: 0 24px 16px; margin: 0; }
@media (max-width: 1100px) { .rw-incidence-layout { grid-template-columns: minmax(0, 1fr); } }
@media (max-width: 760px) { .rw-monthly-actions { padding: 0 18px 18px; }.rw-monthly-note { padding: 0 18px 16px; } }
</style>
