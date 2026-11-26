<script setup lang="ts">
import { ref } from 'vue'
import { ArrowRight, FileSpreadsheet, Trash2 } from '@lucide/vue'
import AppLayout from '../../../layouts/AppLayout.vue'
import PageHeader from '../../../components/PageHeader.vue'
import { useAuthStore } from '../../../stores/auth'
import { reportService } from './reportService'
import { monthlyReportDate, monthlyReportTitle } from './monthlyReportIdentity'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import TrashManager from './TrashManager.vue'
import type { ReportSummary } from './types'
import { useRemotePage } from '../../../composables/useRemotePage'
import './workspace.css'

const auth = useAuthStore()
const search = ref('')
const trash = ref<InstanceType<typeof TrashManager> | null>(null)
function trashTarget(report: ReportSummary) { return { id: report.id, version: report.version, label: `${monthlyReportTitle(report)} · ${report.name}` } }
const { items: visible, total, page, loading, error, refresh: load } = useRemotePage<ReportSummary>({
  query: () => search.value,
  load: (currentPage, size, signal) => reportService.page(search.value, currentPage, size, signal),
})
</script>

<template>
  <AppLayout>
    <div class="rw-workspace">
      <PageHeader eyebrow="COMERCIAL · REPORTES" title="Informe mensual" description="Consulta el informe completo preparado desde Reporte de ventas." />
      <p v-if="error" class="rw-error" role="alert">{{ error }}</p>
      <TrashManager ref="trash" kind="reports" :targets="visible.map(trashTarget)" :disabled="loading" @changed="load" />
      <section class="rw-saved-surface" aria-labelledby="rw-monthly-title" :aria-busy="loading">
        <header>
          <h2 id="rw-monthly-title">Informes preparados</h2>
          <label class="rw-saved-search"><span class="sr-only">Buscar informe por nombre o número</span><input v-model="search" placeholder="Buscar por nombre o número" /></label>
        </header>
        <p v-if="loading" role="status" class="rw-empty">Cargando informes…</p>
        <div v-else-if="error" class="rw-empty"><button type="button" class="rw-button rw-button-outlined" @click="load">Volver a intentar</button></div>
        <div v-else-if="!visible.length" class="rw-empty">
          <p>{{ search ? 'No hay informes con ese nombre o número.' : 'Aquí aparecerá el informe completo cuando prepares un reporte de ventas.' }}</p>
          <RouterLink v-if="!search && auth.hasPermission('commercial.reports.edit')" class="rw-button rw-button-primary" to="/commercial/reports/sales">Preparar reporte de ventas<ArrowRight :size="17" /></RouterLink>
        </div>
        <div v-for="report in visible" :key="report.id" class="rw-monthly-entry"><RouterLink class="rw-saved-report rw-monthly-report" :to="`/commercial/reports/monthly/${report.id}`">
          <span class="rw-file-icon"><FileSpreadsheet :size="20" aria-hidden="true" /></span>
          <span class="rw-monthly-description">
            <strong>{{ monthlyReportTitle(report) }}</strong>
            <span class="rw-monthly-source">{{ report.name }}</span>
            <small class="rw-monthly-dates">
              <span v-if="monthlyReportDate(report.createdAt)">Creado <time :datetime="report.createdAt">{{ monthlyReportDate(report.createdAt) }}</time></span>
              <span v-if="monthlyReportDate(report.updatedAt)">Actualizado <time :datetime="report.updatedAt">{{ monthlyReportDate(report.updatedAt) }}</time></span>
            </small>
          </span>
          <ArrowRight :size="18" aria-hidden="true" />
        </RouterLink><button v-if="auth.hasPermission('commercial.reports.delete')" type="button" class="button secondary" :aria-label="`Eliminar ${monthlyReportTitle(report)}`" @click="trash?.openDelete([trashTarget(report)])"><Trash2 :size="17" /></button></div>
        <WorkspacePagination v-if="!error && total" v-model="page" :total="total" :disabled="loading" label="Páginas de informes preparados" />
      </section>
    </div>
  </AppLayout>
</template>

<style scoped>
.rw-monthly-entry { display: flex; align-items: center; gap: 12px; padding-right: 20px; }
.rw-monthly-entry .rw-saved-report { flex: 1; min-width: 0; }
.rw-monthly-report:focus-visible { outline: 2px solid var(--rw-accent); outline-offset: -3px; }
.rw-monthly-source { color: var(--rw-ink); font-size: .86rem; overflow-wrap: anywhere; }
.rw-monthly-dates { display: flex; flex-wrap: wrap; column-gap: 18px; row-gap: 5px; line-height: 1.5; }
.rw-monthly-dates > span { overflow-wrap: anywhere; }
@media (max-width: 600px) {
  .rw-monthly-dates { display: grid; gap: 3px; }
  .rw-monthly-source { font-size: .8rem; }
}
</style>
