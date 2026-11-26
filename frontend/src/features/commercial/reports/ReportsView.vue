<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { ArrowRight, FileSpreadsheet, FolderOpen, Upload, X } from '@lucide/vue'
import AppLayout from '../../../layouts/AppLayout.vue'
import PageHeader from '../../../components/PageHeader.vue'
import { useAuthStore } from '../../../stores/auth'
import ReportJobStatus from './ReportJobStatus.vue'
import { isJobAbort, useReportJob } from './useReportJob'
import './workspace.css'
const auth = useAuthStore(), router = useRouter(), input = ref<HTMLInputElement | null>(null)
const file = ref<File | null>(null)
const tasks = useReportJob('sales-prepare'), { job, working, busy } = tasks
const error = ref(''), fileError = ref(''), dragging = ref(false)
function choose(selected: File | null) {
  if (busy.value) return
  file.value = selected; error.value = ''
  fileError.value = selected && (!selected.name.toLowerCase().endsWith('.xlsx') || selected.size > 10 * 1024 * 1024)
    ? 'Selecciona un archivo Excel .xlsx de hasta 10 MB.' : ''
}
function drop(event: DragEvent) { dragging.value = false; choose(event.dataTransfer?.files?.[0] ?? null) }
async function prepare() {
  if (!file.value || busy.value || fileError.value) return
  error.value = ''
  try { const result = await tasks.runFile('sales-prepare', file.value); if (result?.status === 'Completed' && result.resultReportId) await router.push(`/commercial/reports/ventas/${result.resultReportId}`) }
  catch (e) { if (!isJobAbort(e)) error.value = e instanceof Error ? e.message : 'No fue posible preparar el reporte. Tu archivo sigue seleccionado.' }
}
async function resume() {
  error.value = ''
  try { const result = await tasks.resume(); if (result?.status === 'Completed' && result.resultReportId) await router.push(`/commercial/reports/ventas/${result.resultReportId}`) }
  catch (e) { if (!isJobAbort(e)) error.value = e instanceof Error ? e.message : 'No fue posible consultar el progreso.' }
}
async function cancel() { try { await tasks.cancel() } catch (e) { error.value = e instanceof Error ? e.message : 'No fue posible cancelar. Consulta el progreso.' } }
onMounted(resume)
</script>
<template>
  <AppLayout>
    <div class="rw-workspace">
      <PageHeader eyebrow="COMERCIAL · REPORTES" title="Reporte de ventas" description="Adjunta el Excel de Manager para preparar el informe completo." />
      <p v-if="error" class="rw-error" role="alert">{{ error }}</p>
      <ReportJobStatus :job="job" :working="working" @resume="resume" @cancel="cancel" />
      <section v-if="auth.hasPermission('commercial.reports.edit')" class="rw-upload-surface" aria-labelledby="rw-upload-title" :aria-busy="busy" :class="{ dragging }" @dragover.prevent="dragging = true" @dragleave.prevent="dragging = false" @drop.prevent="drop">
        <div class="rw-upload-heading"><span class="rw-upload-symbol"><Upload :size="27" /></span><div><h2 id="rw-upload-title">Informe de ventas</h2><p>Excel de Manager · .xlsx · Hasta 10 MB</p></div></div>
        <div class="rw-upload-selection"><input ref="input" id="rw-manager-file" type="file" accept=".xlsx" hidden :disabled="busy" @change="choose(($event.target as HTMLInputElement).files?.[0] ?? null)" /><button type="button" class="rw-button rw-button-outlined" :disabled="busy" @click="input?.click()"><FolderOpen :size="18" />{{ file ? 'Cambiar archivo' : 'Seleccionar Excel' }}</button><div v-if="file" class="rw-selected-file"><FileSpreadsheet :size="20" /><span :title="file.name">{{ file.name }}</span><button type="button" class="rw-icon-button" :disabled="busy" aria-label="Quitar archivo seleccionado" @click="choose(null); if (input) input.value = ''"><X :size="17" /></button></div><span v-else class="rw-upload-placeholder">También puedes arrastrarlo aquí</span></div>
        <p v-if="fileError" class="rw-error" role="alert">{{ fileError }}</p>
        <div class="rw-prepare-action"><button type="button" class="rw-button rw-button-primary" :disabled="!file || busy || !!fileError" @click="prepare">{{ busy ? 'Preparando reporte…' : 'Preparar reporte' }}<ArrowRight v-if="!busy" :size="17" /></button><div v-if="busy" class="rw-preparing" role="status"><progress aria-label="Preparando el reporte" />Estamos preparando la tabla final. Espera un momento.</div></div>
      </section>
    </div>
  </AppLayout>
</template>
