<script setup lang="ts">
import { computed } from 'vue'
import { reportJobActive, type ReportJob } from './reportJobsService'
const props = defineProps<{ job: ReportJob | null; working: boolean }>()
const emit = defineEmits<{ resume: []; cancel: []; download: [] }>()
const active = computed(() => reportJobActive(props.job))
const labels = { Pending: 'En espera', Running: 'En proceso', Completed: 'Completado', Failed: 'No se pudo completar', Cancelled: 'Cancelado' }
</script>
<template>
  <div v-if="job" class="report-job-status" role="status" aria-live="polite">
    <strong>{{ labels[job.status] }}</strong>
    <template v-if="active"><progress aria-label="Proceso en curso" /><span>El proceso continúa aunque salgas de esta página.</span><div><button v-if="!working" type="button" class="rw-button rw-button-outlined" @click="emit('resume')">Consultar progreso</button><button type="button" class="rw-button rw-button-subtle" @click="emit('cancel')">Cancelar proceso</button></div></template>
    <span v-else-if="job.status === 'Completed'">{{ job.message || 'El resultado está listo.' }}</span>
    <button v-if="job.status === 'Completed' && job.downloadUrl" type="button" class="rw-button rw-button-outlined" :disabled="working" @click="emit('download')">Descargar resultado</button>
    <span v-else-if="job.status === 'Failed'">{{ job.error }}</span>
  </div>
</template>
<style scoped>
.report-job-status { display: grid; gap: 10px; padding: 16px; margin: 14px 0; border: 1px solid var(--line); border-radius: 10px; color: var(--charcoal); font-size: .9rem; }
.report-job-status progress { width: 100%; accent-color: var(--green); }.report-job-status > div { display: flex; gap: 8px; flex-wrap: wrap; }
</style>
