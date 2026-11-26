<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { ApiError } from '../../../api/httpClient'
import { formatNumber } from '../../../utils/numberFormat'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import { pageOf } from './presentation'
import { rmfcService } from './rmfcService'
import type { RmfcReconciliationPlan, RmfcReport } from './types'
const props = defineProps<{ report: RmfcReport; disabled: boolean }>()
const emit = defineEmits<{ busy: [value: boolean]; applied: [report: RmfcReport]; reload: [] }>()
const file = ref<File | null>(null), plan = ref<RmfcReconciliationPlan | null>(null)
const sourceId = ref(props.report.referenceSources?.at(-1)?.id ?? '')
const working = ref(false), error = ref(''), stale = ref(false), search = ref(''), page = ref(1)
const tab = ref<'ops' | 'documents' | 'pendingOps' | 'pendingDocuments'>('ops')
const validFile = computed(() => file.value && file.value.name.toLowerCase().endsWith('.xlsx') && file.value.size <= 10 * 1024 * 1024)
const source = computed(() => sourceId.value || (validFile.value ? file.value : null))
type PreviewRecord = RmfcReconciliationPlan['links'][number] | RmfcReconciliationPlan['unresolved'][number] | NonNullable<RmfcReconciliationPlan['ops']>['links'][number]
const records = computed<PreviewRecord[]>(() => {
  const query = search.value.trim().toLocaleLowerCase('es-CO')
  const all: PreviewRecord[] = tab.value === 'ops' ? plan.value?.ops?.links ?? [] : tab.value === 'documents' ? plan.value?.links ?? []
    : tab.value === 'pendingOps' ? plan.value?.ops?.unresolved ?? [] : plan.value?.unresolved ?? []
  return all.filter(r => ('reason' in r ? `${r.documentNumber} ${r.reason}`
    : 'op' in r ? `${r.documentType} ${r.documentNumber} ${r.op} ${r.client} ${r.product}`
      : `${r.documentType} ${r.documentNumber} ${r.relatedType} ${r.relatedNumber} ${r.client} ${r.product}`).toLocaleLowerCase('es-CO').includes(query))
})
const visible = computed(() => pageOf(records.value, page.value))
watch([search, tab], () => { page.value = 1 })
watch(() => props.report.version, () => { plan.value = null; search.value = ''; page.value = 1 })
watch(sourceId, () => { plan.value = null; error.value = ''; search.value = ''; page.value = 1 })
function choose(event: Event) {
  file.value = (event.target as HTMLInputElement).files?.[0] ?? null
  plan.value = null; error.value = ''; search.value = ''; page.value = 1
  if (file.value && (!file.value.name.toLowerCase().endsWith('.xlsx') || file.value.size > 10 * 1024 * 1024)) error.value = 'Selecciona un consolidado .xlsx de hasta 10 MB.'
}
function busy(value: boolean) { working.value = value; emit('busy', value) }
function failure(e: unknown) {
  error.value = e instanceof Error ? e.message : 'No fue posible conciliar los documentos y las OP.'
  stale.value = e instanceof ApiError && e.status === 409
  if (stale.value) plan.value = null
}
async function preview() {
  if (!source.value || working.value || props.disabled || stale.value) return
  busy(true); error.value = ''
  try { plan.value = await rmfcService.previewOpReconciliation(props.report.id, props.report.version, source.value); tab.value = plan.value.ops?.links.length ? 'ops' : 'documents'; page.value = 1 }
  catch (e) { failure(e) }
  finally { busy(false) }
}
async function apply() {
  if (!source.value || !plan.value || !plan.value.changedRows || working.value || props.disabled || plan.value.version !== props.report.version) return
  busy(true); error.value = ''
  try { const result = await rmfcService.reconcileOps(props.report.id, plan.value.version, plan.value.token, source.value); busy(false); emit('applied', result) }
  catch (e) { failure(e) }
  finally { busy(false) }
}
</script>
<template>
  <section class="rmfc-reconcile" aria-labelledby="rmfc-reconcile-title">
    <h3 id="rmfc-reconcile-title">Cruzar con el informe consolidado</h3>
    <p class="rmfc-muted">Comprueba los documentos y las OP con el consolidado y el Control guardados. Revisa las coincidencias antes de aplicarlas. Se conservan tus correcciones.</p>
    <label v-if="report.referenceSources?.length" class="rmfc-field">Consolidado para consultar<select v-model="sourceId" :disabled="working || disabled"><option v-for="stored in report.referenceSources" :key="stored.id" :value="stored.id">{{ stored.fileName }}</option><option value="">Adjuntar otro Excel</option></select></label>
    <input v-if="!sourceId" type="file" accept=".xlsx" aria-label="Consolidado para conciliar" :disabled="working || disabled" @change="choose" />
    <p v-if="!sourceId && file" class="rmfc-muted">{{ file.name }}</p>
    <div v-if="error" class="rmfc-error" role="alert">{{ error }}<button v-if="stale" type="button" class="rmfc-button" :disabled="working" @click="emit('reload')">Cargar última versión</button></div>
    <button type="button" class="rmfc-button" :disabled="!source || working || disabled || stale" @click="preview">{{ working && !plan ? 'Comprobando…' : 'Ver coincidencias' }}</button>
    <template v-if="plan">
      <p class="rmfc-reconcile-summary" role="status"><strong>{{ formatNumber(plan.matched) }} documentos para vincular · {{ formatNumber(plan.ops?.links.length ?? 0) }} OP para completar</strong><span>{{ formatNumber(plan.preserved) }} conservan sus documentos · {{ formatNumber(plan.ops?.unresolved.length ?? 0) }} incidencias OP siguen pendientes</span></p>
      <p v-if="plan.warnings.length" class="rmfc-muted">El consolidado contiene {{ formatNumber(plan.warnings.length) }} filas incompletas. Se conservan para revisión y no justifican vínculos automáticos.</p>
      <div class="rmfc-actions"><button type="button" class="rmfc-button" :aria-pressed="tab === 'ops'" @click="tab = 'ops'">OP</button><button type="button" class="rmfc-button" :aria-pressed="tab === 'documents'" @click="tab = 'documents'">Documentos</button><button type="button" class="rmfc-button" :aria-pressed="tab === 'pendingOps'" @click="tab = 'pendingOps'">OP pendientes</button><button type="button" class="rmfc-button" :aria-pressed="tab === 'pendingDocuments'" @click="tab = 'pendingDocuments'">Documentos pendientes</button></div>
      <label class="rmfc-field">Buscar en la vista previa<input v-model="search" type="search" placeholder="Documento, OP, cliente o producto" /></label>
      <div class="rmfc-reconcile-records">
        <article v-for="record in visible" :key="record.rowId" class="rmfc-result-card">
          <template v-if="'relatedNumber' in record"><strong>{{ record.documentType }} {{ record.documentNumber }} · {{ record.relatedType }} {{ record.relatedNumber }}</strong><p>{{ record.client }}</p><p class="rmfc-muted">{{ record.product }}</p></template>
          <template v-else-if="'op' in record"><strong>{{ record.documentType }} {{ record.documentNumber }} · OP {{ record.op }}</strong><p>{{ record.client }}</p><p class="rmfc-muted">{{ record.product }}</p></template>
          <template v-else><strong>Documento {{ record.documentNumber }}</strong><p class="rmfc-muted">{{ record.reason }}</p></template>
        </article>
        <p v-if="!records.length" class="rmfc-muted">No hay registros en esta selección.</p>
      </div>
      <WorkspacePagination v-model="page" :total="records.length" label="Páginas de la conciliación" />
      <button type="button" class="rmfc-button primary" :disabled="!plan.changedRows || working || disabled" @click="apply">{{ working ? 'Conciliando…' : 'Aplicar conciliación' }}</button>
    </template>
  </section>
</template>
<style scoped>
.rmfc-reconcile { display: grid; gap: 16px; min-width: 0; }
.rmfc-reconcile > p, .rmfc-reconcile h3 { margin: 0; }
.rmfc-reconcile > input { max-width: 100%; font: inherit; font-size: .85rem; }
.rmfc-reconcile > button { justify-self: start; }
.rmfc-reconcile-summary { display: grid; gap: 8px; padding: 15px; background: var(--orange-soft); border-radius: 9px; }
.rmfc-reconcile-summary > span { font-size: .83rem; }
.rmfc-reconcile-records { display: grid; gap: 10px; }
.rmfc-reconcile-records article { padding: 14px; border: 1px solid var(--line); border-radius: 9px; overflow-wrap: anywhere; }
.rmfc-reconcile-records p { margin: 7px 0 0; }
</style>
