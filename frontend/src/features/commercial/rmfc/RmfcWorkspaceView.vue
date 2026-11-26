<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, ref, watch } from 'vue'
import { onBeforeRouteLeave, onBeforeRouteUpdate, useRoute } from 'vue-router'
import { ArrowLeft, FileSpreadsheet, ListChecks, RefreshCw } from '@lucide/vue'
import AppLayout from '../../../layouts/AppLayout.vue'
import PageHeader from '../../../components/PageHeader.vue'
import { formatNumber } from '../../../utils/numberFormat'
import { ApiError } from '../../../api/httpClient'
import { useAuthStore } from '../../../stores/auth'
import { rmfcService } from './rmfcService'
import RmfcResultGrid from './RmfcResultGrid.vue'
import RmfcCasePanel from './RmfcCasePanel.vue'
import RmfcSourcePreview from './RmfcSourcePreview.vue'
import RmfcRowEditor from './RmfcRowEditor.vue'
import RmfcSidePanel from './RmfcSidePanel.vue'
import RmfcReconcilePanel from './RmfcReconcilePanel.vue'
import type { RmfcReport, SaveRmfcRequest } from './types'
import './rmfc.css'
const route = useRoute(), auth = useAuthStore()
const report = ref<RmfcReport | null>(null), loading = ref(true), saving = ref(false), refreshing = ref(false)
const reconciliationBusy = ref(false)
const error = ref(''), success = ref(''), conflicted = ref(false), editDirty = ref(false), caseDirty = ref(false)
const panel = ref<'edit' | 'source' | 'incidences' | 'reconcile' | null>(null), selectedRowId = ref(''), highlighted = ref('')
const resultElement = ref<HTMLElement | null>(null)
const selectedRow = computed(() => report.value?.rows.find(row => row.id === selectedRowId.value))
const panelTitle = computed(() => panel.value === 'reconcile' ? 'Conciliar documentos y OP' : panel.value === 'edit' ? 'Editar registro' : panel.value === 'source' ? 'Filas de origen' : 'Resolver incidencias')
const panelDescription = computed(() => selectedRow.value ? `Documento ${selectedRow.value.documentType} ${selectedRow.value.documentNumber || 'por verificar'}` : 'Revisa los campos que necesitan tu decisión.')
const dirty = computed(() => editDirty.value || caseDirty.value)
const busy = computed(() => loading.value || saving.value || refreshing.value || reconciliationBusy.value)
const canEdit = computed(() => auth.hasPermission('commercial.reports.edit') && report.value?.canEdit === true)
const canRefreshOpMatches = computed(() => auth.hasPermission('commercial.reports.edit') && report.value?.canRefreshOpMatches === true)
let loadTicket = 0
let loadController: AbortController | undefined
function leave() { return !dirty.value || window.confirm('Hay cambios sin guardar en el informe RMFC. ¿Descartarlos y salir?') }
onBeforeRouteLeave(() => busy.value ? false : leave())
onBeforeRouteUpdate(() => busy.value ? false : leave())
function beforeUnload(event: BeforeUnloadEvent) { if (dirty.value || saving.value || reconciliationBusy.value) { event.preventDefault(); event.returnValue = '' } }
window.addEventListener('beforeunload', beforeUnload)
onBeforeUnmount(() => { loadTicket++; loadController?.abort(); window.removeEventListener('beforeunload', beforeUnload) })
async function load() {
  if (dirty.value && !window.confirm('Tu edición sigue aquí. ¿Descartarla y cargar la última versión guardada?')) return
  const ticket = ++loadTicket, id = String(route.params.id)
  loadController?.abort(); loadController = new AbortController()
  loading.value = true; error.value = ''; success.value = ''
  try { const value = await rmfcService.workspace(id, loadController.signal); if (ticket !== loadTicket) return; report.value = value; conflicted.value = false; editDirty.value = false; caseDirty.value = false; panel.value = null; highlighted.value = '' }
  catch (e) { if (ticket === loadTicket) error.value = e instanceof Error ? e.message : 'No fue posible cargar el informe.' }
  finally { if (ticket === loadTicket) loading.value = false }
}
watch(() => route.params.id, () => { editDirty.value = false; caseDirty.value = false; void load() }, { immediate: true })
async function refreshResult(revealUpdatedRow = false) {
  if (!report.value || busy.value || dirty.value) return
  const id = report.value.id, ticket = ++loadTicket
  loadController?.abort(); loadController = new AbortController()
  refreshing.value = true; error.value = ''
  try {
    const value = await rmfcService.workspace(id, loadController.signal)
    if (ticket !== loadTicket || report.value?.id !== id) return
    if (value.version < report.value.version) throw new Error('La consulta devolvió una versión anterior. Intenta actualizar de nuevo.')
    if (!revealUpdatedRow) highlighted.value = ''
    report.value = value; conflicted.value = false
  } catch (e) {
    if (ticket === loadTicket) error.value = `No se pudo actualizar el resultado. ${e instanceof Error ? e.message : 'Intenta de nuevo.'} Se conserva la última versión mostrada.`
  } finally { if (ticket === loadTicket) refreshing.value = false }
}
async function save(request: Omit<SaveRmfcRequest, 'version'>, message: string, rowId: string) {
  if (!report.value || !(canEdit.value || (request.action === 'matchOps' && canRefreshOpMatches.value)) || busy.value || conflicted.value) return
  saving.value = true; error.value = ''; success.value = ''
  try {
    const result = await rmfcService.save(report.value.id, { ...request, version: report.value.version })
    report.value = result; highlighted.value = request.sourceRowId ? result.rows.find(row => row.sourceRowIds.includes(request.sourceRowId!))?.id ?? '' : rowId
    if (request.sourceRowId) selectedRowId.value = highlighted.value
    success.value = `${message}. Versión ${result.version} guardada · ${result.totalPending === 1 ? '1 incidencia de OP pendiente' : result.totalPending ? `${result.totalPending} incidencias de OP pendientes` : 'Sin incidencias pendientes'}.`
    editDirty.value = false; caseDirty.value = false
  } catch (e) {
    if (e instanceof ApiError && e.status === 409) { conflicted.value = true; error.value = 'Este informe cambió en otra sesión. Tu edición se conserva aquí. Carga la última versión antes de volver a guardar.' }
    else error.value = `${e instanceof Error ? e.message : 'No fue posible guardar la corrección.'} Tu edición sigue aquí; aún no se ha confirmado el guardado.`
  } finally { saving.value = false }
}
function closePanel(recheck = false) {
  if (busy.value) return false
  if (dirty.value && !window.confirm('Hay cambios sin guardar. ¿Descartarlos y cerrar el panel?')) return false
  if (dirty.value) error.value = ''
  const wasReview = panel.value === 'incidences' || panel.value === 'reconcile'
  panel.value = null; editDirty.value = false; caseDirty.value = false
  if (recheck && wasReview) void refreshResult(true)
  return true
}
function openPanel(mode: 'edit' | 'source' | 'incidences' | 'reconcile', rowId = '') {
  if (busy.value || conflicted.value || ((mode === 'edit' || mode === 'reconcile') && !canEdit.value)) return
  if (panel.value && !closePanel()) return
  selectedRowId.value = rowId; error.value = ''; success.value = ''; panel.value = mode
}
async function showResult() {
  const wasReview = panel.value === 'incidences'
  if (panel.value && !closePanel()) return
  if (wasReview) await refreshResult(true)
  await nextTick(); resultElement.value?.scrollIntoView({ behavior: 'smooth', block: 'start' })
}
async function reconciled(value: RmfcReport) {
  reconciliationBusy.value = false; report.value = value; highlighted.value = ''; panel.value = null
  success.value = `Documentos y OP conciliados. Versión ${value.version} guardada.`
  await refreshResult()
}
</script>
<template>
  <AppLayout><div class="rmfc-shell">
    <PageHeader eyebrow="COMERCIAL · REPORTES" title="Informe RMFC" description="Consulta el resultado y completa los datos que necesitan tu decisión."><RouterLink class="rmfc-button" to="/commercial/reports/generation"><ArrowLeft :size="16" />Mis informes RMFC</RouterLink></PageHeader>
    <div v-if="error && !panel" class="rmfc-error" role="alert">{{ error }}<button v-if="conflicted || (!report && !loading)" type="button" class="rmfc-button" :disabled="busy" @click="load">Cargar última versión</button></div>
    <div v-if="success && !panel" class="rmfc-success" role="status">{{ success }} <button type="button" class="rmfc-button text" @click="showResult">Ver registro actualizado</button></div>
    <p v-if="loading" class="rmfc-empty" role="status">Cargando informe…</p>
    <template v-if="report && !loading">
      <section v-if="canRefreshOpMatches" class="rmfc-panel"><p>Este informe conserva el cruce anterior. Actualiza las OP usando cliente y referencia del histórico guardado; se conservan las decisiones manuales, cantidades y saldos.</p><button type="button" class="rmfc-button primary" :disabled="busy || conflicted || dirty" @click="save({ action: 'matchOps' }, 'Cruce de OP actualizado por cliente y referencia', '')">Actualizar cruce de OP</button></section>
      <section class="rmfc-panel"><div class="rmfc-section-heading"><div class="rmfc-file-heading"><span class="rmfc-icon"><FileSpreadsheet :size="23" /></span><div><h2>{{ report.name }}</h2><p class="rmfc-muted">{{ formatNumber(report.rows.length) }} registros preparados</p></div></div><div class="rmfc-actions"><button type="button" class="rmfc-button" :disabled="busy || dirty" @click="refreshResult()"><RefreshCw :size="18" />{{ refreshing ? 'Actualizando…' : 'Actualizar' }}</button><button v-if="canEdit" type="button" class="rmfc-button" :disabled="busy || conflicted || dirty" @click="openPanel('reconcile')">Conciliar documentos y OP</button><button type="button" class="rmfc-button" title="Incidencias pendientes de asignación o revisión de OP" :disabled="busy || conflicted" :aria-expanded="panel === 'incidences'" aria-haspopup="dialog" @click="openPanel('incidences')"><ListChecks :size="18" />Resolver incidencias de OP <span class="rmfc-count">{{ formatNumber(report.totalPending) }}</span></button></div></div><div class="rmfc-file-meta"><span>Archivo de origen: <strong>{{ report.sourceFile }}</strong></span><span>Versión guardada <strong>{{ report.version }}</strong></span><span>Actualizado {{ new Date(report.updatedAt).toLocaleString('es-CO') }}</span></div></section>
      <section ref="resultElement" class="rmfc-panel rmfc-result" aria-labelledby="rmfc-result-title"><div class="rmfc-section-heading"><div><h2 id="rmfc-result-title">Resultado del informe</h2><p class="rmfc-muted">{{ canEdit ? 'Abre las acciones de cada registro para consultar o completar sus datos.' : 'Estás consultando la versión guardada.' }}</p></div></div><RmfcResultGrid :key="report.id" :rows="report.rows" :editable="canEdit" :busy="busy" :highlighted="highlighted" :disabled="conflicted" @edit="openPanel('edit', $event)" /></section>
    </template>
  </div></AppLayout>
  <RmfcSidePanel v-if="panel && report" :title="panelTitle" :description="panel === 'reconcile' ? 'Comprueba documentos y OP con las fuentes guardadas.' : panelDescription" :busy="busy" :wide="panel === 'incidences' || panel === 'reconcile'" @close="closePanel(true)">
    <div v-if="error" class="rmfc-error rmfc-panel-notice" role="alert">{{ error }}<button v-if="conflicted" type="button" class="rmfc-button" :disabled="busy" @click="load">Cargar última versión</button></div>
    <div v-if="success" class="rmfc-success rmfc-panel-notice" role="status">{{ success }} <button type="button" class="rmfc-button text" @click="showResult">Ver registro actualizado</button></div>
    <p v-if="dirty" class="rmfc-dirty rmfc-panel-notice" role="status">Tienes cambios sin guardar.</p>
    <RmfcReconcilePanel v-if="panel === 'reconcile'" :report="report" :disabled="conflicted || !canEdit" @busy="reconciliationBusy = $event" @applied="reconciled" @reload="load" />
    <RmfcCasePanel v-else-if="panel === 'incidences'" :report="report" :editable="canEdit" :busy="busy" :disabled="conflicted" :requested-row-id="selectedRowId" embedded @dirty="caseDirty = $event" @save="save" @close="closePanel(true)" />
    <RmfcSourcePreview v-else-if="panel === 'source' && selectedRow" :key="selectedRow.id" :row="selectedRow" :sources="report.sourceRows" />
    <RmfcRowEditor :report="report" v-else-if="panel === 'edit' && selectedRow" :key="selectedRow.id" :row="selectedRow" :busy="busy" :disabled="conflicted || !canEdit" @dirty="editDirty = $event" @save="save" @cancel="closePanel" />
  </RmfcSidePanel>
</template>

