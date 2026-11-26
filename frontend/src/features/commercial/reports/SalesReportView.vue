<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue'
import { useRoute, useRouter, onBeforeRouteLeave, onBeforeRouteUpdate } from 'vue-router'
import { Save, Search, ArrowLeft, ArrowRight, FileSpreadsheet, ClipboardList, CircleCheck, CircleAlert, Pencil, Plus } from '@lucide/vue'
import AppLayout from '../../../layouts/AppLayout.vue'
import PageHeader from '../../../components/PageHeader.vue'
import { useAuthStore } from '../../../stores/auth'
import { reportService, money } from './reportService'
import NumericInput from '../../../components/NumericInput.vue'
import { formatNumber, reportNumericValidity } from '../../../utils/numberFormat'
import ReportPagination from './ReportPagination.vue'
import ReportRecordEditor from './ReportRecordEditor.vue'
import ReportResultTable from './ReportResultTable.vue'
import ReportSourceIdentity from './ReportSourceIdentity.vue'
import ReportRemissionEditor from './ReportRemissionEditor.vue'
import ReportRowEditor from './ReportRowEditor.vue'
import { preparedReportTotal } from './preparedReport'
import type { GroupEdit, OpRecord, ReplacementPreview, SalesDetail, SalesGroup, SalesReport } from './types'
import { isJobAbort, useReportJob } from './useReportJob'
import { downloadReportJobResult } from './reportJobsService'
import ReportJobStatus from './ReportJobStatus.vue'
import TrashManager from './TrashManager.vue'
import './reports.css'
import './workspace.css'
const props = withDefaults(defineProps<{ mode?: 'sales' | 'monthly' }>(), { mode: 'sales' })
const auth = useAuthStore(); const route = useRoute(); const router = useRouter()
const monthly = computed(() => props.mode === 'monthly')
const listRoute = computed(() => `/commercial/reports/${monthly.value ? 'monthly' : 'sales'}`)
const report = ref<SalesReport | null>(null); const ops = ref<OpRecord[]>([])
const trash = ref<InstanceType<typeof TrashManager> | null>(null), trashRows = ref<SalesGroup[]>([])
function trashTarget(row: SalesGroup) { return { id: row.key, version: report.value!.version, label: `${row.number} · OP ${row.op} · ${row.client}` } }
function trashChanged(value: SalesReport | null) { if (value) { setReport(value); facturaDirty.value = false; invoiceTableEpoch.value++; message.value = 'Informe actualizado.' } }
const exportTasks = useReportJob(`sales-export:${String(route.params.id)}`), { job: exportJob, working: exportWorking } = exportTasks
const showRemission = ref(false), remissionDirty = ref(false), remissionWorking = ref(false), remissionRow = ref<SalesGroup | null>(null)
const savingBusy = ref(false); const busy = computed(() => savingBusy.value || exportTasks.busy.value || remissionWorking.value); const loading = ref(true); const dirty = ref(false); const error = ref(''); const message = ref('')
const facturaDirty = ref(false); const savingFactura = ref(''); const invoiceTableEpoch = ref(0)
const editingEnabled = ref(false)
const hasUnsaved = computed(() => dirty.value || facturaDirty.value || remissionDirty.value)
const monthlyTotal = computed(() => preparedReportTotal(report.value?.groups ?? [], []))
const monthlyTotalDisplay = computed(() => monthlyTotal.value === null ? 'Sin determinar' : formatNumber(monthlyTotal.value, { maximumFractionDigits: 2 }))
const search = ref(''); const filter = ref('all'); const page = ref(1)
const pageSize = 5
const reviewTab = ref<'records' | 'amounts'>('records'); const reviewTabs = ref<HTMLElement | null>(null)
const amountSearch = ref(''); const amountFilter = ref('all'); const amountPage = ref(1)
const amountId = ref<string | null>(null); const amountPanel = ref<HTMLElement | null>(null)
const editingKey = ref<string | null>(null); const panel = ref<HTMLElement | null>(null)
const codeChoices = ref<Record<string, boolean>>({})
const savedStructure = ref<Record<string, string>>({})
const editorTask = ref<'op' | 'excel' | undefined>(); const editorEpoch = ref(0)
const resultKeys = ref<string[]>([]); const resultExcluded = ref(false); const resultPanel = ref<HTMLElement | null>(null)
const resultPage = ref(1)
const continuationIds = ref<string[]>([])
const replacement = ref<ReplacementPreview | null>(null); const replacementFile = ref<File | null>(null)
const restoreTo = ref('')
const canEdit = computed(() => auth.hasPermission('commercial.reports.edit') && (report.value ? report.value.canEdit !== false : !auth.hasPermission('commercial.reports.view_all') || auth.hasPermission('commercial.reports.edit_all')))
const canDownload = computed(() => auth.hasPermission('commercial.reports.export'))
const needsReview = (g: SalesGroup) => g.issues.length > 0
const filtered = computed(() => (report.value?.groups ?? []).filter(g =>
  (filter.value !== 'review' || needsReview(g)) && (filter.value !== 'changed' || g.modified) &&
  `${g.op} ${g.client} ${g.product} ${g.line} ${g.number}`.toLowerCase().includes(search.value.toLowerCase())))
const pages = computed(() => Math.max(1, Math.ceil(filtered.value.length / pageSize)))
const visible = computed(() => filtered.value.slice((page.value - 1) * pageSize, page.value * pageSize))
const active = computed(() => report.value?.groups.find(g => g.key === editingKey.value) ?? null)
const activeDetails = computed(() => report.value?.data.details.filter(d => active.value?.detailIds.includes(d.id)) ?? [])
const edit = computed(() => report.value?.data.edits.find(e => e.key === editingKey.value) ?? null)
function structure(detail: SalesDetail) {
  return JSON.stringify([detail.selectedOpId, detail.selectedProduct, detail.usePortalCode, detail.excluded, detail.manualGroup])
}
const regroup = computed(() => report.value?.data.details.some(detail => savedStructure.value[detail.id] !== structure(detail)) ?? false)
const resultGroups = computed(() => report.value?.groups.filter(group => resultKeys.value.includes(group.key)) ?? [])
const visibleResultGroups = computed(() => resultGroups.value.slice((resultPage.value - 1) * pageSize, resultPage.value * pageSize))
const unresolvedControls = computed(() => report.value?.controls.filter(c => c.expected === null || c.difference !== 0) ?? [])
const controlsById = computed(() => new Map(report.value?.controls.map(c => [c.id, c]) ?? []))
const amountPending = (id: string) => { const control = controlsById.value.get(id); return !!control && (control.expected === null || control.difference !== 0) }
const amountDocuments = computed(() => (report.value?.data.documents ?? []).filter(doc => controlsById.value.has(doc.id) &&
  (amountFilter.value !== 'pending' || amountPending(doc.id)) && (amountFilter.value !== 'checked' || !amountPending(doc.id)) &&
  `${doc.number} ${doc.client}`.toLowerCase().includes(amountSearch.value.toLowerCase())))
const amountPages = computed(() => Math.max(1, Math.ceil(amountDocuments.value.length / pageSize)))
const visibleAmounts = computed(() => amountDocuments.value.slice((amountPage.value - 1) * pageSize, amountPage.value * pageSize))
const activeAmount = computed(() => report.value?.data.documents.find(d => d.id === amountId.value && controlsById.value.has(d.id)) ?? null)
watch(pages, count => { page.value = Math.min(page.value, count) })
watch(amountPages, count => { amountPage.value = Math.min(amountPage.value, count) })
watch(page, () => { editingKey.value = null })
watch(amountPage, () => { amountId.value = null })
watch([search, filter], () => { page.value = 1; editingKey.value = null })
watch([amountSearch, amountFilter], () => { amountPage.value = 1; amountId.value = null })
function changed() { dirty.value = true; message.value = '' }
function setReport(value: SalesReport) {
  report.value = value; savedStructure.value = Object.fromEntries(value.data.details.map(detail => [detail.id, structure(detail)]))
  dirty.value = false; codeChoices.value = {}; editingKey.value = null; amountId.value = null
  resultKeys.value = []; resultExcluded.value = false; resultPage.value = 1; continuationIds.value = []
}
function remissionSaved(value: SalesReport) {
  setReport(value); showRemission.value = false; remissionRow.value = null; remissionDirty.value = false
  message.value = 'Remisión guardada. La tabla y el total incluyen los datos guardados.'
}
async function showDownload() {
  if (report.value) await router.push(`/commercial/reports/monthly/${report.value.id}`)
}
async function backToReview() {
  await nextTick(); reviewTabs.value?.scrollIntoView({ behavior: 'smooth', block: 'start' })
}
async function selectReviewTab(tab: 'records' | 'amounts') {
  reviewTab.value = tab
  await nextTick(); reviewTabs.value?.scrollIntoView({ behavior: 'smooth', block: 'start' })
}
async function openAmount(id: string) {
  amountId.value = id
  await nextTick(); amountPanel.value?.focus(); amountPanel.value?.scrollIntoView({ behavior: 'smooth', block: 'start' })
}
async function load() {
  loading.value = true; error.value = ''
  try { const data = await reportService.workspace(String(route.params.id)); setReport(data); ops.value = []; facturaDirty.value = false; invoiceTableEpoch.value++ }
  catch (e) { error.value = e instanceof Error ? e.message : 'No fue posible abrir el reporte.' }
  finally { loading.value = false }
}
async function open(group: SalesGroup, task?: 'op' | 'excel') {
  if (group.isRemission) { remissionRow.value = group; return }
  if (!resultKeys.value.includes(group.key)) { resultKeys.value = []; continuationIds.value = [] }
  editingKey.value = group.key; editorTask.value = task; editorEpoch.value++; resultExcluded.value = false
  if (report.value && canEdit.value && !report.value.data.edits.some(e => e.key === group.key))
    report.value.data.edits.push({ key: group.key, factura: group.factura, amount: group.amount, client: null, line: null, seller: null, reason: '' })
  await nextTick(); panel.value?.focus(); panel.value?.scrollIntoView({ behavior: 'smooth', block: 'start' })
}
function selectOp(detail: SalesDetail, selected?: OpRecord) {
  const op = selected ?? ops.value.find(o => o.id === detail.selectedOpId)
  if (op && !ops.value.some(value => value.id === op.id)) ops.value.push(op)
  if (op) { detail.selectedOpNumber = op.number; detail.selectedProduct = op.product }
  else { detail.selectedOpNumber = ''; detail.selectedProduct = '' }
  detail.usePortalCode = false; codeChoices.value[detail.id] = false; detail.reviewed = false
  changed()
}
function setCode(id: string, value: boolean) {
  const detail = report.value?.data.details.find(item => item.id === id)
  if (detail) detail.usePortalCode = value
  codeChoices.value[id] = value; changed()
}
function undoDetail(detail: SalesDetail) {
  detail.selectedOpId = null; selectOp(detail); detail.excluded = false; detail.reason = ''; detail.manualGroup = null
}
async function revealGroup(group: SalesGroup, task?: 'op' | 'excel') {
  if (!filtered.value.some(item => item.key === group.key)) { search.value = ''; filter.value = 'all' }
  await nextTick()
  page.value = Math.floor(Math.max(0, filtered.value.findIndex(item => item.key === group.key)) / pageSize) + 1
  await nextTick(); await open(group, task)
}
async function openPreviewGroup(key: string, task: 'op' | 'excel') {
  const group = report.value?.groups.find(item => item.key === key)
  if (group) {
    await revealGroup(group, task)
    const field = panel.value?.querySelector<HTMLInputElement>('.record-excel-form input')
    if (field) { field.focus({ preventScroll: true }); field.scrollIntoView({ behavior: 'smooth', block: 'center' }) }
  }
}
async function continueReview() {
  const group = report.value?.groups.find(needsReview) ?? report.value?.groups[0]
  resultKeys.value = []; resultExcluded.value = false
  if (group) await revealGroup(group)
}
async function save(context: 'editor' | 'header' | 'other' = 'other') {
  if (!reportNumericValidity()) return
  if (!report.value || busy.value || facturaDirty.value) return
  const keepEditor = context === 'editor' || context === 'header' && reviewTab.value === 'records'
  const detailIds = keepEditor ? new Set(active.value?.detailIds ?? []) : new Set<string>()
  const contextIds = new Set(keepEditor && continuationIds.value.length ? continuationIds.value : detailIds)
  savingBusy.value = true; error.value = ''
  try {
    const value = await reportService.save(report.value, codeChoices.value)
    const results = value.groups.filter(group => group.detailIds.some(id => detailIds.has(id)))
    const contextResults = value.groups.filter(group => group.detailIds.some(id => contextIds.has(id)))
    setReport(value); message.value = 'Reporte guardado. Puedes continuar después.'
    if (detailIds.size) { continuationIds.value = [...contextIds]; resultKeys.value = contextResults.map(group => group.key) }
    if (detailIds.size && results.length === 1) await revealGroup(results[0]!)
    else if (detailIds.size) {
      resultExcluded.value = results.length === 0
      await nextTick(); resultPanel.value?.focus(); resultPanel.value?.scrollIntoView({ behavior: 'smooth', block: 'start' })
    }
  }
  catch (e) { error.value = e instanceof Error ? e.message : 'No se guardaron los cambios. Siguen disponibles en pantalla.' }
  finally { savingBusy.value = false }
}
async function saveFactura(value: { key: string; factura: string }) {
  if (!report.value || !canEdit.value || busy.value || dirty.value) return
  const group = report.value.groups.find(item => item.key === value.key)
  if (!group) return
  // Legacy reports retain their original save contract and grouping logic.
  const request: SalesReport = JSON.parse(JSON.stringify(report.value))
  const existing = request.data.edits.find(item => item.key === value.key)
  if (existing) existing.factura = value.factura
  else request.data.edits.push({ key: value.key, factura: value.factura, amount: group.amount,
    client: null, line: null, seller: null, reason: '' })
  savingBusy.value = true; savingFactura.value = value.key; error.value = ''
  try {
    setReport(group.isRemission ? await reportService.savePrepared(report.value, [value]) : await reportService.save(request, codeChoices.value))
    message.value = 'FACTURA guardada. El informe y la descarga reflejan esta versión.'
  } catch (e) { error.value = e instanceof Error ? e.message : 'No se pudo guardar FACTURA. El texto sigue disponible.' }
  finally { savingBusy.value = false; savingFactura.value = '' }
}
function undoGroup() {
  if (!report.value || !active.value) return
  const documentDetails = report.value.data.details.filter(d => d.documentId === active.value?.documentId)
  const proposedAmount = activeDetails.value.length === documentDetails.length && activeDetails.value.every(d => d.selectedOpId && d.reviewed)
    ? report.value.data.documents.find(d => d.id === active.value?.documentId)?.sourceAmount ?? null : null
  report.value.data.edits = report.value.data.edits.filter(e => e.key !== active.value?.key)
  report.value.data.edits.push({ key: active.value.key, factura: '', amount: proposedAmount, client: null, line: null, seller: null, reason: '' }); changed()
}
function restore(previous: GroupEdit) {
  if (!report.value || !restoreTo.value) return
  report.value.data.edits = report.value.data.edits.filter(e => e.key !== restoreTo.value)
  report.value.data.edits.push({ ...previous, key: restoreTo.value }); changed()
  message.value = 'Ajustes copiados al registro elegido. Revísalos y guarda para confirmar.'
}
async function previewSource(event: Event) {
  const file = (event.target as HTMLInputElement).files?.[0]; (event.target as HTMLInputElement).value = ''
  if (!file || !report.value) return
  if (dirty.value) { error.value = 'Guarda tus cambios antes de actualizar el archivo.'; return }
  savingBusy.value = true; error.value = ''
  try {
    replacement.value = await reportService.replace(report.value, file, false); replacementFile.value = file
    if (replacement.value.identical) { message.value = 'Es el mismo archivo. No se duplicaron ventas ni se cambiaron tus ajustes.'; replacement.value = null }
  } catch (e) { error.value = e instanceof Error ? e.message : 'No fue posible revisar el nuevo archivo.' }
  finally { savingBusy.value = false }
}
async function confirmSource() {
  if (!report.value || !replacementFile.value) return
  savingBusy.value = true; error.value = ''
  try { setReport((await reportService.replace(report.value, replacementFile.value, true)).preview); replacement.value = null; replacementFile.value = null; message.value = 'Fuente actualizada. Revisa los registros y ajustes que necesiten reconfirmación.' }
  catch (e) { error.value = e instanceof Error ? e.message : 'No se cambió la fuente del reporte.' }
  finally { savingBusy.value = false }
}
async function download() {
  if (!report.value || busy.value || hasUnsaved.value || !report.value.canExportDraft || !canDownload.value) return
  savingBusy.value = true; error.value = ''; message.value = ''
  try {
    const result = await exportTasks.runExport('sales-export-draft', report.value.id, report.value.version)
    if (result?.status === 'Completed') await downloadCompleted()
  } catch (e) { if (!isJobAbort(e)) error.value = e instanceof Error ? e.message : 'No fue posible generar el Excel.' }
  finally { savingBusy.value = false }
}
async function downloadCompleted() {
  if (exportJob.value?.status !== 'Completed') return
  await downloadReportJobResult(exportJob.value, 'BORRADOR-VENTAS-MES.xlsx')
  message.value = 'Borrador descargado de la versión guardada.'
}
async function resumeExport() {
  try { const result = await exportTasks.resume(); if (result?.status === 'Completed') await downloadCompleted() }
  catch (e) { if (!isJobAbort(e)) error.value = e instanceof Error ? e.message : 'No fue posible consultar la descarga.' }
}
async function cancelExport() { try { await exportTasks.cancel() } catch (e) { error.value = e instanceof Error ? e.message : 'No fue posible cancelar.' } }
async function retryDownload() { try { await downloadCompleted() } catch (e) { error.value = e instanceof Error ? e.message : 'No fue posible descargar el resultado.' } }
function protect(event: BeforeUnloadEvent) { if (hasUnsaved.value) { event.preventDefault(); event.returnValue = '' } }
function reloadSaved() { if (!hasUnsaved.value || window.confirm('¿Recargar la versión guardada y descartar los cambios de esta pantalla?')) void load() }
function allowNavigation() { return !hasUnsaved.value || window.confirm('Hay cambios sin guardar. ¿Quieres salir y conservar solamente la versión guardada?') }
onBeforeRouteLeave(allowNavigation)
onBeforeRouteUpdate(allowNavigation)
onMounted(() => { void load(); if (canDownload.value) void resumeExport(); window.addEventListener('beforeunload', protect) })
onUnmounted(() => window.removeEventListener('beforeunload', protect))
</script>
<template>
  <AppLayout>
    <PageHeader eyebrow="COMERCIAL · REPORTES" :title="monthly ? 'Informe mensual' : 'Reporte de ventas'" :description="monthly ? 'Consulta el informe completo preparado con el reporte de ventas.' : 'Confirma las OP, completa los datos manuales y conserva todos los detalles.'">
      <RouterLink class="button" :to="listRoute"><ArrowLeft :size="17" />{{ monthly ? 'Informes mensuales' : 'Reportes de ventas' }}</RouterLink>
      <button v-if="canEdit" class="button primary" :disabled="busy || loading || !dirty || facturaDirty" @click="save('header')"><Save :size="17" />{{ busy ? 'Procesando…' : 'Guardar reporte' }}</button>
    </PageHeader>
    <p v-if="error" class="form-error" role="alert">{{ error }} <button v-if="report" class="button small" @click="reloadSaved">Recargar versión guardada</button></p>
    <p v-if="message" class="reports-success" role="status">{{ message }}</p>
    <ReportJobStatus :job="exportJob" :working="exportWorking" @resume="resumeExport" @cancel="cancelExport" @download="retryDownload" />
    <p v-if="loading" role="status">Cargando reporte…</p>
    <template v-if="report && !loading">
      <div v-if="monthly" class="rw-workspace">
        <section class="rw-result-surface rw-legacy-monthly" aria-labelledby="rw-legacy-result-title">
          <header class="rw-result-heading"><div class="rw-result-identity"><div><h2 id="rw-legacy-result-title">INFORME DE VENTAS MENSUAL</h2><ReportSourceIdentity :source-file="report.data.sourceFile" :version="report.version" /><span>{{ report.groups.length }} registros</span></div></div><button v-if="canEdit" type="button" :class="['rw-button', editingEnabled ? 'rw-button-selected' : 'rw-button-subtle']" :aria-pressed="editingEnabled" :disabled="busy || hasUnsaved" @click="editingEnabled = !editingEnabled"><Pencil :size="16" />{{ editingEnabled ? 'Terminar edición' : 'Editar otros campos' }}</button></header>
          <div class="rw-review-actions"><TrashManager ref="trash" kind="rows" :report-id="report.id" :targets="trashRows.map(trashTarget)" :disabled="busy || hasUnsaved || !!active || !!remissionRow || showRemission" @changed="trashChanged" /><button v-if="canEdit" type="button" class="rw-button rw-button-outlined" :disabled="busy || hasUnsaved || !!active || !!remissionRow" @click="showRemission = true"><Plus :size="18" />Agregar remisión</button></div>
          <p class="rw-small-note">Este informe conserva su preparación anterior.</p>
          <p v-if="hasUnsaved" class="rw-small-note">Hay cambios sin guardar. Guarda o cancela la edición antes de descargar.</p>
          <div class="rw-worksheet-heading"><div><h3>VENTAS</h3><p>Diez columnas del archivo VENTAS MES</p></div><div class="rw-worksheet-total" aria-label="Total de VALOR_BRUT"><span>TOTAL · VALOR_BRUT</span><strong>{{ monthlyTotalDisplay }}</strong><small v-if="monthlyTotal === null">Hay importes por completar o confirmar.</small></div></div>
          <ReportResultTable :key="invoiceTableEpoch" :rows="report.groups" :deletable="auth.hasPermission('commercial.reports.delete_rows')" :locked="busy || hasUnsaved || !!active || !!remissionRow || showRemission" @visible-rows="trashRows = $event" @delete="trash?.openDelete([trashTarget($event)])" :editable="canEdit && editingEnabled && !busy && !facturaDirty" :factura-editable="canEdit && !dirty && !active && (!busy || !!savingFactura)" :saving-factura="savingFactura" @dirty="facturaDirty = $event" @save-factura="saveFactura" @edit="open($event, 'excel')" />
        </section>
        <ReportRemissionEditor v-if="showRemission && canEdit" :report="report" @dirty="remissionDirty = $event" @working="remissionWorking = $event" @close="showRemission = false" @saved="remissionSaved" />
        <ReportRowEditor v-if="remissionRow && canEdit" :key="remissionRow.key" :report="report" :row="remissionRow" @dirty="remissionDirty = $event" @close="remissionRow = null; remissionDirty = false" @saved="remissionSaved" @download="download" />
        <section v-if="active" ref="panel" tabindex="-1" class="panel reports-editor" aria-label="Editar registro del informe mensual">
          <ReportRecordEditor :key="`${active.key}-${editorEpoch}`" :group="active" :details="activeDetails" :ops="ops" :edit="edit"
            :groups="report.groups" :edits="report.data.edits" :can-edit="canEdit" :busy="busy" :dirty="dirty" :regroup="regroup"
            :code-choices="codeChoices" :initial-task="editorTask" @change="changed" @select-op="selectOp" @structural-change="changed"
            @set-code="setCode" @undo-detail="undoDetail" @undo-group="undoGroup" @save="save('editor')"
            @open-group="openPreviewGroup" @close="editingKey = null" />
        </section>
      </div>
      <template v-else>
      <ol class="reports-steps" aria-label="Pasos del reporte"><li><b>1</b> Datos preparados</li><li aria-current="step"><button @click="backToReview"><b>2</b> Revisar reporte</button></li><li><button @click="showDownload"><b>3</b> Informe mensual</button></li></ol>
      <section class="panel reports-source-summary" aria-label="Datos del reporte">
        <div class="reports-name-field"><label for="report-name">Nombre del reporte</label><input id="report-name" v-model="report.name" maxlength="180" :disabled="!canEdit || busy" @input="changed" /></div>
        <div class="reports-source-file-row">
          <div class="reports-source-file"><span class="reports-source-file-icon"><FileSpreadsheet :size="22" aria-hidden="true" /></span><div class="reports-source-file-info"><span class="reports-source-file-label">Archivo de Manager</span><strong class="reports-source-filename">{{ report.data.sourceFile }}</strong><div class="reports-source-meta"><span>{{ report.data.details.length }} detalles de origen</span><span>Versión {{ report.version }}</span></div></div></div>
          <div class="reports-source-actions"><span class="reports-save-state" :class="{ unsaved: dirty }" role="status"><CircleAlert v-if="dirty" :size="15" aria-hidden="true" /><CircleCheck v-else :size="15" aria-hidden="true" />{{ dirty ? 'Cambios sin guardar' : 'Guardado' }}</span><a class="button small" :href="reportService.originalUrl(report.data.currentSourceId)">Ver Excel original</a></div>
        </div>
      </section>
      <section v-if="replacement" class="panel reports-replacement" aria-label="Revisión del nuevo archivo"><h2>Antes de actualizar la fuente</h2><p>{{ replacement.fileName }}: {{ replacement.retained }} detalles conservados, {{ replacement.added }} nuevos y {{ replacement.removed }} retirados.</p><p>Los ajustes de registros que cambien se conservan para reconfirmarlos. Los nuevos detalles requieren revisión.</p><details><summary>Ver registros de la nueva fuente</summary><ul><li v-for="g in replacement.preview.groups" :key="g.key">NUMERO {{ g.number }} · {{ g.op || 'OP pendiente' }} · {{ g.product || g.line }} · {{ g.details.length }} detalles</li></ul></details><button class="button primary" :disabled="busy" @click="confirmSource">Aplicar este archivo</button><button class="button" :disabled="busy" @click="replacement = null; replacementFile = null">Conservar archivo actual</button></section>
        <nav ref="reviewTabs" class="reports-review-tabs" aria-label="Secciones de revisión">
          <button :aria-pressed="reviewTab === 'records'" @click="selectReviewTab('records')"><FileSpreadsheet :size="18" aria-hidden="true" /> Informe de ventas <span>{{ report.groups.length }}</span></button>
          <button :aria-pressed="reviewTab === 'amounts'" @click="selectReviewTab('amounts')"><ClipboardList :size="18" aria-hidden="true" /> Informe de OPs <span>{{ unresolvedControls.length }} por comprobar</span></button>
        </nav>
        <section v-show="reviewTab === 'records'" class="panel reports-table-panel" aria-label="Informe de ventas">
          <div class="reports-section-head"><div><h2>Informe de ventas</h2><p class="muted">Revisa las OP y completa los datos de un registro a la vez.</p></div></div>
          <div class="reports-toolbar"><label class="reports-search"><Search :size="18" /><span class="sr-only">Buscar OP, cliente, producto o NUMERO</span><input v-model="search" placeholder="Buscar OP, cliente o producto" @input="page = 1" /></label><label>Mostrar<select v-model="filter" @change="page = 1"><option value="all">Todos</option><option value="review">Por revisar</option><option value="changed">Modificados por mí</option></select></label></div>
          <div class="reports-table-scroll"><table class="reports-table"><thead><tr><th>OP / NUMERO</th><th>Cliente</th><th>Producto / línea</th><th>Importe</th><th>Estado</th><th>Acción</th></tr></thead><tbody><tr v-for="group in visible" :key="group.key"><td data-label="OP / NUMERO"><strong>{{ group.op || 'OP por confirmar' }}</strong><small>NUMERO {{ group.number }}</small></td><td data-label="Cliente">{{ group.client }}</td><td data-label="Producto / línea">{{ group.product || 'Producto por confirmar' }}<small>{{ group.line }}</small></td><td data-label="Importe">{{ money(group.amount) }}</td><td data-label="Estado"><span class="reports-badge" :class="{ pending: needsReview(group) }">{{ needsReview(group) ? 'Por revisar' : 'Revisado' }}</span></td><td data-label="Acción"><button class="button small" :disabled="busy" @click="open(group)">{{ canEdit ? 'Revisar / editar' : 'Ver' }}</button><small>{{ group.details.length }} detalles</small></td></tr><tr v-if="visible.length === 0"><td colspan="6">No hay registros para este filtro.</td></tr></tbody></table></div>
          <ReportPagination :page="page" :total="filtered.length" :page-size="pageSize" label="Páginas del informe de ventas" @change="page = $event" />
        </section>
        <section v-if="active" v-show="reviewTab === 'records'" ref="panel" tabindex="-1" class="panel reports-editor" aria-label="Revisar registro">
          <ReportRecordEditor :key="`${active.key}-${editorEpoch}`" :group="active" :details="activeDetails" :ops="ops" :edit="edit"
            :groups="report.groups" :edits="report.data.edits" :can-edit="canEdit" :busy="busy" :dirty="dirty" :regroup="regroup"
            :code-choices="codeChoices" :initial-task="editorTask" @change="changed" @select-op="selectOp" @structural-change="changed"
            @set-code="setCode" @undo-detail="undoDetail" @undo-group="undoGroup" @save="save('editor')"
            @open-group="openPreviewGroup" @close="editingKey = null" />
        </section>
        <section v-if="resultGroups.length > 1 || resultExcluded" v-show="reviewTab === 'records'" ref="resultPanel" tabindex="-1" class="panel reports-editor reports-save-results" :aria-label="resultExcluded ? 'Resultado de la revisión' : 'Registros resultantes'">
          <h2>{{ resultExcluded ? 'Los detalles quedaron excluidos' : 'Continúa con los registros resultantes' }}</h2>
          <p class="muted">{{ resultExcluded ? 'Puedes consultar sus motivos en Detalles excluidos o continuar con otro registro.' : 'La corrección reorganizó estos detalles. Abre cada registro para revisar sus datos del Excel.' }}</p>
          <ul v-if="resultGroups.length" class="reports-result-list"><li v-for="group in visibleResultGroups" :key="group.key"><div><strong>OP {{ group.op || 'por confirmar' }} · {{ group.product || group.line }}</strong><span>{{ group.client }} · {{ group.details.length }} detalles</span></div><button class="button small" :disabled="busy" @click="revealGroup(group)">Revisar registro</button></li></ul>
          <ReportPagination v-if="resultGroups.length > pageSize" :page="resultPage" :total="resultGroups.length" :page-size="pageSize" label="Páginas de registros resultantes" @change="resultPage = $event" />
          <button v-if="resultExcluded" class="button" :disabled="busy" @click="continueReview">Continuar revisión</button>
        </section>
        <section v-show="reviewTab === 'amounts'" class="panel reports-table-panel" aria-label="Informe de OPs">
          <div class="reports-section-head"><div><h2>Informe de OPs</h2><p class="muted">Comprueba el total de cada NUMERO. Abre solo el importe que necesitas ajustar.</p></div></div>
          <div class="reports-toolbar">
            <label class="reports-search"><Search :size="18" /><span class="sr-only">Buscar importe por NUMERO o cliente</span><input v-model="amountSearch" placeholder="Buscar NUMERO o cliente" @input="amountPage = 1" /></label>
            <label>Mostrar<select v-model="amountFilter" @change="amountPage = 1"><option value="all">Todos</option><option value="pending">Por comprobar</option><option value="checked">Comprobados</option></select></label>
          </div>
          <div class="reports-table-scroll"><table class="reports-table reports-amount-table"><thead><tr><th>NUMERO / Cliente</th><th>Valor de Manager</th><th>Total confirmado</th><th>Distribuido</th><th>Diferencia</th><th>Estado</th><th>Acción</th></tr></thead><tbody>
            <tr v-for="doc in visibleAmounts" :key="doc.id"><td data-label="NUMERO / Cliente"><strong>{{ doc.number }}</strong><small>{{ doc.client }}</small></td><td data-label="Valor de Manager">{{ money(doc.sourceAmount) }}</td><td data-label="Total confirmado">{{ money(doc.confirmedAmount) }}</td><td data-label="Distribuido">{{ money(controlsById.get(doc.id)?.distributed ?? 0) }}</td><td data-label="Diferencia">{{ money(controlsById.get(doc.id)?.difference ?? null) }}</td><td data-label="Estado"><span class="reports-badge" :class="{ pending: amountPending(doc.id) }">{{ amountPending(doc.id) ? 'Por comprobar' : 'Comprobado' }}</span></td><td data-label="Acción"><button class="button small" :disabled="busy" @click="openAmount(doc.id)">{{ canEdit ? 'Revisar importe' : 'Ver importe' }}</button></td></tr>
            <tr v-if="visibleAmounts.length === 0"><td colspan="7">No hay importes para este filtro.</td></tr>
          </tbody></table></div>
          <ReportPagination :page="amountPage" :total="amountDocuments.length" :page-size="pageSize" label="Páginas del informe de OPs" @change="amountPage = $event" />
          <p class="muted reports-table-note">Los totales y las diferencias se actualizan al guardar. Los cambios que hagas se conservan al pasar de página o de sección.</p>
        </section>
        <section v-if="activeAmount" v-show="reviewTab === 'amounts'" ref="amountPanel" tabindex="-1" class="panel reports-editor reports-amount-editor" aria-label="Revisar importe">
          <div class="reports-section-head"><div><p class="eyebrow">NUMERO {{ activeAmount.number }}</p><h2>Revisar este importe</h2><p>{{ activeAmount.client }}</p></div><button class="button small" @click="amountId = null">Cerrar</button></div>
          <p class="muted">El valor de Manager puede repetirse en varios detalles. Confirma el total de este NUMERO y distribúyelo entre sus registros de ventas.</p>
          <div class="reports-amount-summary"><div><span>Valor de Manager</span><strong>{{ money(activeAmount.sourceAmount) }}</strong></div><div><span>Distribuido</span><strong>{{ money(controlsById.get(activeAmount.id)?.distributed ?? 0) }}</strong></div><div><span>Diferencia guardada</span><strong>{{ money(controlsById.get(activeAmount.id)?.difference ?? null) }}</strong></div></div>
          <div v-if="canEdit" class="reports-amount-fields"><label>Total confirmado<NumericInput v-model="activeAmount.confirmedAmount" :max-fraction-digits="2" step="0.01" :disabled="busy" @input="changed" /></label><button v-if="activeAmount.sourceAmount !== null" class="button small" :disabled="busy" @click="activeAmount.confirmedAmount = activeAmount.sourceAmount; changed()">Confirmar este valor de Manager</button><label class="reports-amount-reason">Explicación si el total cambia<input v-model="activeAmount.reason" maxlength="1000" :disabled="busy" @input="changed" /></label></div>
          <button v-if="canEdit" class="button primary" :disabled="busy || !dirty" @click="save()"><Save :size="17" /> Guardar y actualizar revisión</button>
        </section>
        <details v-if="report.data.details.some(d => d.excluded)" class="panel"><summary>Detalles excluidos</summary><p v-for="d in report.data.details.filter(x => x.excluded)" :key="d.id">Fila {{ d.sourceRow }} · {{ d.detail }} · Motivo: {{ d.reason }} <button v-if="canEdit" class="button small" :disabled="busy" @click="d.excluded = false; changed()">Volver a incluir</button></p></details>
        <details v-if="report.data.unappliedEdits.length" class="panel reports-history"><summary>Ajustes anteriores conservados para reconfirmar</summary><p>Cambió el contenido o la agrupación. Estos valores se conservan para que puedas revisarlos y copiarlos al registro correcto.</p><label v-if="canEdit">Registro de destino<select v-model="restoreTo"><option value="">Seleccionar</option><option v-for="g in report.groups" :key="g.key" :value="g.key">{{ g.number }} · {{ g.op }} · {{ g.product }}</option></select></label><article v-for="(previous, index) in report.data.unappliedEdits" :key="index"><p>FACTURA {{ previous.factura || 'Vacía' }} · {{ money(previous.amount) }} · {{ previous.client }} · {{ previous.line }} · {{ previous.seller }} · {{ previous.reason }}</p><button v-if="canEdit" class="button small" :disabled="!restoreTo" @click="restore(previous)">Copiar para reconfirmar</button></article></details>
        <details v-if="canEdit" class="panel reports-history"><summary>Actualizar el informe de Manager</summary><p>Guarda primero tus cambios. Verás las diferencias antes de aplicar el archivo.</p><label for="replace-manager">Nuevo archivo (.xlsx)<input id="replace-manager" type="file" accept=".xlsx" :disabled="busy || dirty" @change="previewSource" /></label></details>
        <button class="button primary" @click="showDownload">Ver informe mensual <ArrowRight :size="17" /></button>
      </template>
    </template>
  </AppLayout>
</template>

<style scoped>
.rw-legacy-monthly > .rw-review-actions, .rw-legacy-monthly > .rw-small-note { padding: 0 24px 20px; margin: 0; }
@media (max-width: 620px) { .rw-legacy-monthly > .rw-review-actions, .rw-legacy-monthly > .rw-small-note { padding-right: 16px; padding-left: 16px; } }
</style>
