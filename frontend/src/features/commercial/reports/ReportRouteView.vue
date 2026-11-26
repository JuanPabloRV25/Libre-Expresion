<script setup lang="ts">
import { computed, onUnmounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import AppLayout from '../../../layouts/AppLayout.vue'
import { reportService } from './reportService'
import ReportWorkspace from './ReportWorkspace.vue'
import SalesReportView from './SalesReportView.vue'
import type { SalesReport } from './types'
const props = withDefaults(defineProps<{ mode?: 'sales' | 'monthly' }>(), { mode: 'sales' })
const route = useRoute(), report = ref<SalesReport | null>(null), error = ref(''), loading = ref(true)
const listRoute = computed(() => `/commercial/reports/${props.mode === 'monthly' ? 'monthly' : 'sales'}`)
const listLabel = computed(() => props.mode === 'monthly' ? 'Informe mensual' : 'Reporte de ventas')
let loadEpoch = 0
let loadController: AbortController | undefined
onUnmounted(() => { loadEpoch++; loadController?.abort() })
watch(() => [String(route.params.id), props.mode] as const, async ([id]) => {
  const epoch = ++loadEpoch
  loadController?.abort(); loadController = new AbortController()
  loading.value = true; error.value = ''; report.value = null
  try { const loaded = await reportService.workspace(id, loadController.signal); if (epoch === loadEpoch) report.value = loaded }
  catch (e) { if (epoch === loadEpoch) error.value = e instanceof Error ? e.message : 'No fue posible abrir el reporte.' }
  finally { if (epoch === loadEpoch) loading.value = false }
}, { immediate: true })
</script>
<template>
  <AppLayout v-if="loading || error"><p v-if="loading" role="status">Abriendo reporte…</p><div v-if="error"><p class="form-error" role="alert">{{ error }}</p><RouterLink class="button secondary" :to="listRoute">Volver a {{ listLabel }}</RouterLink></div></AppLayout>
  <ReportWorkspace v-else-if="report?.data.preparation" :key="`${report.id}:${mode}`" :initial-report="report" :mode="mode" />
  <SalesReportView v-else-if="report" :key="`${report.id}:${mode}`" :mode="mode" />
</template>
