<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ArrowRight, FileSpreadsheet, FolderOpen, Upload, X } from '@lucide/vue'
import AppLayout from '../../../layouts/AppLayout.vue'
import PageHeader from '../../../components/PageHeader.vue'
import { formatNumber } from '../../../utils/numberFormat'
import { useAuthStore } from '../../../stores/auth'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import { rmfcService } from './rmfcService'
import type { RmfcReportSummary } from './types'
import { useRemotePage } from '../../../composables/useRemotePage'
import { isJobAbort, useReportJob } from '../reports/useReportJob'
import ReportJobStatus from '../reports/ReportJobStatus.vue'
import './rmfc.css'
const router = useRouter(), auth = useAuthStore(), input = ref<HTMLInputElement | null>(null)
const file = ref<File | null>(null), dragging = ref(false), fileError = ref(''), error = ref('')
const tasks = useReportJob('rmfc-prepare'), { job, working, busy: preparing } = tasks
const { items: visibleReports, total, page, loading, error: loadError, refresh: load } = useRemotePage<RmfcReportSummary>({
  load: (currentPage, size, signal) => rmfcService.page('', currentPage, size, signal),
})
function choose(value: File | null) {
  if (preparing.value) return
  file.value = value; error.value = ''
  fileError.value = value && (!value.name.toLowerCase().endsWith('.xlsx') || value.size > 10 * 1024 * 1024)
    ? 'Selecciona un archivo Excel .xlsx de hasta 10 MB.' : ''
}
async function prepare() {
  if (!file.value || preparing.value || fileError.value) return
  error.value = ''
  try { const result = await tasks.runFile('rmfc-prepare', file.value); if (result?.status === 'Completed' && result.resultReportId) await router.push(`/commercial/reports/generation/${result.resultReportId}`) }
  catch (e) { if (!isJobAbort(e)) error.value = e instanceof Error ? e.message : 'No fue posible preparar el informe. Tu archivo sigue seleccionado.' }
}
async function resume() {
  error.value = ''
  try { const result = await tasks.resume(); if (result?.status === 'Completed' && result.resultReportId) await router.push(`/commercial/reports/generation/${result.resultReportId}`) }
  catch (e) { if (!isJobAbort(e)) error.value = e instanceof Error ? e.message : 'No fue posible consultar el progreso.' }
}
async function cancel() { try { await tasks.cancel() } catch (e) { error.value = e instanceof Error ? e.message : 'No fue posible cancelar. Consulta el progreso.' } }
onMounted(resume)
</script>
<template>
  <AppLayout>
    <div class="rmfc-shell">
      <PageHeader eyebrow="COMERCIAL · REPORTES" title="Remisión y facturas" description="Prepara el informe RMFC desde las remisiones contra factura." />
      <p v-if="error" class="rmfc-error" role="alert">{{ error }}</p>
      <ReportJobStatus :job="job" :working="working" @resume="resume" @cancel="cancel" />
      <section v-if="auth.hasPermission('commercial.reports.edit')" class="rmfc-panel rmfc-upload" :class="{ dragging }" :aria-busy="preparing" aria-labelledby="rmfc-upload-title" @dragover.prevent="dragging = true" @dragleave.prevent="dragging = false" @drop.prevent="dragging = false; choose($event.dataTransfer?.files?.[0] ?? null)">
        <div class="rmfc-file-heading"><span class="rmfc-icon"><Upload :size="25" /></span><div><h2 id="rmfc-upload-title">Remisiones contra factura</h2><p class="rmfc-muted">Excel .xlsx · Hasta 10 MB</p></div></div>
        <div class="rmfc-file-choose">
          <input id="rmfc-upload-file" ref="input" type="file" accept=".xlsx" hidden :disabled="preparing" @change="choose(($event.target as HTMLInputElement).files?.[0] ?? null)" />
          <button type="button" class="rmfc-button" :disabled="preparing" @click="input?.click()"><FolderOpen :size="18" />{{ file ? 'Cambiar archivo' : 'Seleccionar Excel' }}</button>
          <div v-if="file" class="rmfc-picked-file"><FileSpreadsheet :size="19" /><span>{{ file.name }}</span><button type="button" aria-label="Quitar Excel seleccionado" :disabled="preparing" @click="choose(null); if (input) input.value = ''"><X :size="17" /></button></div>
          <span v-else class="rmfc-muted">También puedes arrastrarlo aquí</span>
        </div>
        <p v-if="fileError" class="rmfc-error" role="alert">{{ fileError }}</p>
        <div class="rmfc-prepare rmfc-actions"><button type="button" class="rmfc-button primary" :disabled="!file || preparing || !!fileError" @click="prepare">{{ preparing ? 'Preparando informe…' : 'Preparar informe' }}<ArrowRight v-if="!preparing" :size="17" /></button><span v-if="preparing" class="rmfc-muted" role="status">Estamos preparando tu resultado.</span></div>
      </section>
      <section class="rmfc-panel" aria-labelledby="rmfc-saved-title" :aria-busy="loading">
        <div class="rmfc-section-heading"><div><h2 id="rmfc-saved-title">Informes RMFC guardados</h2><p class="rmfc-muted">Continúa la revisión o consulta el resultado.</p></div></div>
        <p v-if="loading" class="rmfc-empty" role="status">Cargando informes…</p>
        <p v-else-if="loadError" class="rmfc-error" role="alert">{{ loadError }} <button type="button" class="rmfc-button" @click="load">Volver a intentar</button></p>
        <p v-else-if="!total" class="rmfc-empty">Aquí aparecerán los informes que prepares.</p>
        <ul v-else class="rmfc-list"><li v-for="report in visibleReports" :key="report.id"><RouterLink class="rmfc-saved" :to="`/commercial/reports/generation/${report.id}`"><span class="rmfc-icon"><FileSpreadsheet :size="21" /></span><span><strong>{{ report.name }}</strong><small>Actualizado {{ new Date(report.updatedAt).toLocaleString('es-CO') }} · {{ report.totalPending ? `${formatNumber(report.totalPending)} incidencias` : 'Sin incidencias' }}</small></span><ArrowRight :size="18" /></RouterLink></li></ul>
        <WorkspacePagination v-if="!loadError && total" v-model="page" :total="total" :disabled="loading" label="Páginas de informes RMFC guardados" />
      </section>
    </div>
  </AppLayout>
</template>
