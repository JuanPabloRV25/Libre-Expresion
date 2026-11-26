<script setup lang="ts">
import { computed, nextTick, onMounted, ref } from 'vue'
import { Download, Pencil, Plus, Save, Search, Upload, X } from '@lucide/vue'
import AppLayout from '../../../layouts/AppLayout.vue'
import PageHeader from '../../../components/PageHeader.vue'
import { useAuthStore } from '../../../stores/auth'
import { reportService } from './reportService'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import type { OpRecord } from './types'
import { useRemotePage } from '../../../composables/useRemotePage'
import NumericInput from '../../../components/NumericInput.vue'
import { formatCanonicalNumber, parseNumberInput, reportNumericValidity } from '../../../utils/numberFormat'
import { isJobAbort, useReportJob } from './useReportJob'
import { downloadReportJobResult } from './reportJobsService'
import ReportJobStatus from './ReportJobStatus.vue'
import './workspace.css'
const auth = useAuthStore(), search = ref('')
const { items: visible, total, page, loading, error: loadError, refresh: load } = useRemotePage<OpRecord>({
  query: () => search.value,
  load: (currentPage, size, signal) => reportService.opsPage(search.value, currentPage, size, signal),
})
const error = ref(''), message = ref(''), saving = ref(false)
const importTasks = useReportJob('ops-import'), { job: importJob, working: importWorking, busy: importing } = importTasks
const exportTasks = useReportJob('ops-export'), { job: exportJob, working: exportWorking, busy: exporting } = exportTasks
const fileInput = ref<HTMLInputElement | null>(null), dialog = ref<HTMLDialogElement | null>(null)
const selected = ref<OpRecord | null>(null), editing = ref(false), cells = ref<string[]>(Array(21).fill('')), editorError = ref('')
const canEdit = computed(() => auth.hasPermission('commercial.reports.edit'))
const labels = ['OP', 'F. INGRESO', 'COTIZACION', 'OC', 'NIT', 'CLIENTE', 'REFERENCIA', 'LINEA DE PRODUCCION', 'CODIGO PRODUCTO', 'PRODUCTO', 'MATERIAL', 'TINTAS', 'TAMAÑO', 'TERMINADOS', 'TIPO', 'F. ENTREGA', 'CÓD VENDEDOR', 'VENDEDOR', 'CANTIDAD', 'VALOR UNITARIO', 'VALOR TOTAL']
function numericCell(value: string): number | null | undefined {
  if (!value.trim()) return null
  if (!/^[+-]?\d+(?:\.\d+)?$/.test(value.trim())) return undefined
  const parsed = parseNumberInput(value.trim().replace(/^\+/, '').replace('.', ','))
  return parsed.status === 'valid' ? parsed.value : undefined
}
function cellDisplay(value: string, index: number) {
  return (index >= 18 ? formatCanonicalNumber(value) : value) || '—'
}
async function importHistory(event: Event) {
  const file = (event.target as HTMLInputElement).files?.[0]; if (!file || importing.value) return
  error.value = ''; message.value = ''
  try { const result = await importTasks.runFile('ops-import', file); if (result?.status === 'Completed') { message.value = result.message || 'Histórico incorporado.'; await load() } }
  catch (e) { if (!isJobAbort(e)) error.value = e instanceof Error ? e.message : 'No fue posible incorporar el histórico.' }
  finally { (event.target as HTMLInputElement).value = '' }
}
async function resumeImport() {
  try { const result = await importTasks.resume(); if (result?.status === 'Completed') { message.value = result.message || 'Histórico incorporado.'; await load() } }
  catch (e) { if (!isJobAbort(e)) error.value = e instanceof Error ? e.message : 'No fue posible consultar la incorporación.' }
}
async function downloadExport() { if (exportJob.value?.status === 'Completed') await downloadReportJobResult(exportJob.value, 'Informe-OPs.xlsx') }
async function exportHistory() {
  error.value = ''
  try { const result = await exportTasks.runExport('ops-export'); if (result?.status === 'Completed') await downloadExport() }
  catch (e) { if (!isJobAbort(e)) error.value = e instanceof Error ? e.message : 'No fue posible preparar la descarga.' }
}
async function resumeExport() {
  try { const result = await exportTasks.resume(); if (result?.status === 'Completed') await downloadExport() }
  catch (e) { if (!isJobAbort(e)) error.value = e instanceof Error ? e.message : 'No fue posible consultar la descarga.' }
}
async function cancelImport() { try { await importTasks.cancel() } catch (e) { error.value = e instanceof Error ? e.message : 'No fue posible cancelar.' } }
async function cancelExport() { try { await exportTasks.cancel() } catch (e) { error.value = e instanceof Error ? e.message : 'No fue posible cancelar.' } }
async function retryDownload() { try { await downloadExport() } catch (e) { error.value = e instanceof Error ? e.message : 'No fue posible descargar el resultado.' } }
async function open(record: OpRecord | null) {
  selected.value = record; editing.value = !record; editorError.value = ''
  cells.value = Array.from({ length: 21 }, (_, index) => record?.data.cells[index] ?? '')
  await nextTick(); dialog.value?.showModal()
}
function close() { if (!saving.value) dialog.value?.close() }
async function save() {
  if (!reportNumericValidity(dialog.value)) return
  if (saving.value) return
  saving.value = true; editorError.value = ''
  try {
    const result = selected.value ? await reportService.saveOp(selected.value, cells.value) : await reportService.createOp(cells.value)
    selected.value = result; message.value = `OP ${result.number} guardada en el histórico.`; editing.value = false
    dialog.value?.close(); await load()
  } catch (e) { editorError.value = e instanceof Error ? e.message : 'No fue posible guardar. Los datos que escribiste siguen aquí.' }
  finally { saving.value = false }
}
onMounted(() => { void resumeImport(); void resumeExport() })
</script>
<template>
  <AppLayout>
    <div class="rw-workspace">
      <PageHeader eyebrow="COMERCIAL · REPORTES" title="Informe OPs" description="Histórico de las órdenes de producción y sus datos registrados."><button v-if="auth.hasPermission('commercial.reports.export')" type="button" class="rw-button rw-button-primary" :disabled="exporting" @click="exportHistory"><Download :size="17" />{{ exporting ? 'Preparando descarga…' : 'Descargar histórico' }}</button></PageHeader>
      <p v-if="error || loadError" class="rw-error" role="alert">{{ error || loadError }} <button v-if="loadError" type="button" class="rw-button rw-button-subtle" @click="load">Volver a intentar</button></p><p v-if="message" class="rw-success" role="status">{{ message }}</p>
      <ReportJobStatus :job="importJob" :working="importWorking" @resume="resumeImport" @cancel="cancelImport" /><ReportJobStatus :job="exportJob" :working="exportWorking" @resume="resumeExport" @cancel="cancelExport" @download="retryDownload" /><section class="rw-result-surface" aria-label="Registro histórico de OPs"><div class="rw-registry-tools"><label class="rw-search"><Search :size="18" /><input v-model="search" placeholder="Buscar OP, cliente o referencia" aria-label="Buscar en el histórico de OPs" /></label><button v-if="canEdit" type="button" class="rw-button rw-button-outlined" @click="open(null)"><Plus :size="17" /> Registrar OP</button></div><p v-if="loading" role="status" class="rw-empty">Cargando histórico…</p><p v-else-if="!visible.length" class="rw-empty">{{ search ? 'No hay OPs que coincidan con tu búsqueda.' : 'Todavía no hay OPs registradas. Puedes registrar una OP o incorporar tu histórico.' }}</p><div v-else class="rw-table-scroll rw-registry-adaptive" role="region" aria-label="Tabla del Informe de OPs"><table class="rw-registry-table"><thead><tr><th>OP</th><th>CLIENTE</th><th>REFERENCIA</th><th>Procedencia</th><th><span class="sr-only">Acciones</span></th></tr></thead><tbody><tr v-for="record in visible" :key="record.id"><td data-label="OP"><strong>{{ record.number || 'Por completar' }}</strong><small v-if="record.code">{{ record.code }}</small></td><td data-label="CLIENTE">{{ record.data.cells[5] || '—' }}</td><td data-label="REFERENCIA">{{ record.data.cells[6] || '—' }}</td><td data-label="Procedencia">{{ record.origin }}<small>{{ new Date(record.capturedAt).toLocaleDateString('es-CO') }}</small></td><td><button type="button" class="rw-button rw-button-subtle" @click="open(record)">Ver datos</button></td></tr></tbody></table></div><WorkspacePagination v-if="!loading" v-model="page" :total="total" :disabled="loading" label="Páginas del Informe de OPs" /></section>
      <details v-if="canEdit" class="rw-registry-import"><summary>Incorporar Informe de OPs desde Excel</summary><div><p class="rw-small-note">Selecciona el histórico con sus columnas originales. Los registros ya incorporados se reconocerán al volver a cargarlo.</p><input ref="fileInput" type="file" accept=".xlsx" hidden :disabled="importing" @change="importHistory" /><button type="button" class="rw-button rw-button-outlined" :disabled="importing" @click="fileInput?.click()"><Upload :size="17" />{{ importing ? 'Incorporando histórico…' : 'Seleccionar Excel de OPs' }}</button></div></details>
    </div>
    <Teleport to="body"><dialog ref="dialog" class="rw-op-dialog" aria-labelledby="rw-op-title" @cancel.prevent="close"><header class="rw-editor-heading"><div><p>INFORME DE OPS</p><h2 id="rw-op-title">{{ selected ? `OP ${selected.number || 'por completar'}` : 'Registrar OP' }}</h2><span v-if="selected">{{ selected.origin }} · {{ new Date(selected.capturedAt).toLocaleString('es-CO') }}</span></div><button type="button" class="rw-icon-button" aria-label="Cerrar datos de OP" :disabled="saving" @click="close"><X :size="21" /></button></header><div class="rw-editor-body"><p v-if="editorError" class="rw-error" role="alert">{{ editorError }}</p><form v-if="editing" id="rw-op-form" @submit.prevent="save"><div class="rw-edit-fields"><label v-for="(label, index) in labels" :key="label"><span>{{ label }}</span><NumericInput v-if="index >= 18 && numericCell(cells[index] ?? '') !== undefined" :model-value="numericCell(cells[index] ?? '')" :disabled="saving" @update:model-value="cells[index] = $event === null ? '' : String($event)" /><input v-else v-model="cells[index]" :disabled="saving" :required="index === 0" /></label></div></form><dl v-else class="rw-op-data"><div v-for="(label, index) in labels" :key="label"><dt>{{ label }}</dt><dd>{{ cellDisplay(cells[index] ?? '', index) }}</dd></div></dl></div><footer class="rw-editor-footer"><button type="button" class="rw-button rw-button-subtle" :disabled="saving" @click="close">{{ editing ? 'Cancelar' : 'Cerrar' }}</button><button v-if="!editing && canEdit" type="button" class="rw-button rw-button-outlined" @click="editing = true"><Pencil :size="17" /> Editar registro</button><button v-if="editing && canEdit" type="submit" form="rw-op-form" class="rw-button rw-button-primary" :disabled="saving"><Save :size="17" />{{ saving ? 'Guardando…' : 'Guardar registro' }}</button></footer></dialog></Teleport>
  </AppLayout>
</template>
