<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue'
import { Eye, Save, Search, X } from '@lucide/vue'
import type { OpRecord, SaleCorrection, SalesGroup, SalesReport } from './types'
import { reportService } from './reportService'
import { useRemotePage } from '../../../composables/useRemotePage'
import NumericInput from '../../../components/NumericInput.vue'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import { formatNumber, reportNumericValidity } from '../../../utils/numberFormat'

const props = defineProps<{ report: SalesReport; row: SalesGroup }>()
const emit = defineEmits<{ close: []; saved: [report: SalesReport]; dirty: [value: boolean] }>()
const dialog = ref<HTMLDialogElement | null>(null), working = ref(false), error = ref(''), dirty = ref(false)
const split = ref(false), reason = ref(''), search = ref(''), active = ref(0)
const sources = computed(() => props.report.data.details.filter(d => props.row.detailIds.includes(d.id)))
type Part = SaleCorrection['parts'][number] & { record: OpRecord | null }
const parts = ref<Part[]>([{ detailIds: [...props.row.detailIds], historyId: '', amount: props.row.amount, record: null }])
const partsPage = ref(1)
const visibleParts = computed(() => parts.value.map((part, index) => ({ part, index })).slice((partsPage.value - 1) * 5, partsPage.value * 5))
watch(partsPage, value => { active.value = (value - 1) * 5 })
const preview = ref<SalesReport | null>(null)
const previewRows = computed(() => preview.value?.groups.filter(r => r.detailIds.some(id => props.row.detailIds.includes(id))) ?? [])
const assignedTotal = computed(() => parts.value.some(p => p.amount === null) ? null : parts.value.reduce((sum, p) => sum + p.amount!, 0))
const { items, total, page, loading, error: historyError } = useRemotePage({
  query: () => [search.value, props.report.version],
  load: (page, size, signal) => reportService.historyPage(props.report, search.value, page, size, signal),
})
function changed() { dirty.value = true; preview.value = null; error.value = ''; emit('dirty', true) }
function toggleSplit() {
  parts.value = split.value
    ? sources.value.map(d => ({ detailIds: [d.id], historyId: '', amount: null, record: null }))
    : [{ detailIds: [...props.row.detailIds], historyId: '', amount: props.row.amount, record: null }]
  partsPage.value = 1; active.value = 0; changed()
}
function choose(record: OpRecord) {
  const part = parts.value[active.value]
  if (!part) return
  part.historyId = record.id; part.record = record; changed()
}
function request(): SaleCorrection | null {
  if (!reportNumericValidity(dialog.value)) return null
  if (parts.value.some(p => !p.historyId || p.amount === null)) { error.value = 'Selecciona la OP del Informe de OPs y escribe el valor bruto de cada venta.'; return null }
  if (split.value && new Set(parts.value.map(p => p.record?.number.trim().toUpperCase())).size !== parts.value.length) {
    error.value = 'Selecciona una OP diferente para cada venta separada.'; return null
  }
  return { key: props.row.key, reason: reason.value.trim(), parts: parts.value.map(({ detailIds, historyId, amount }) => ({ detailIds, historyId, amount })) }
}
async function showPreview() {
  const correction = request(); if (!correction || working.value) return
  working.value = true; error.value = ''
  try { preview.value = await reportService.previewSaleCorrection(props.report, correction) }
  catch (e) { error.value = e instanceof Error ? e.message : 'No fue posible previsualizar. Los cambios siguen aquí.' }
  finally { working.value = false }
}
async function save() {
  const correction = request(); if (!correction || !preview.value || working.value) return
  working.value = true; error.value = ''
  try { const updated = await reportService.saveSaleCorrection(props.report, correction); emit('dirty', false); emit('saved', updated) }
  catch (e) { error.value = e instanceof Error ? e.message : 'No fue posible guardar. Los cambios siguen aquí.' }
  finally { working.value = false }
}
function close() { if (!working.value) { emit('dirty', false); emit('close') } }
onMounted(async () => { await nextTick(); dialog.value?.showModal() })
onUnmounted(() => { dialog.value?.close(); emit('dirty', false) })
</script>
<template>
  <Teleport to="body"><dialog ref="dialog" class="rw-row-dialog sale-correction" aria-labelledby="sale-correction-title" @cancel.prevent="close">
    <header class="rw-editor-heading"><div><p>REPORTE DE VENTAS</p><h2 id="sale-correction-title">Corregir OP y valor bruto</h2><span>Venta {{ row.number || 'sin número' }} · {{ row.client }}</span></div><button type="button" class="rw-icon-button" aria-label="Cerrar corrección de venta" :disabled="working" @click="close"><X :size="21" /></button></header>
    <div class="rw-editor-body">
      <p class="rw-editor-note">Selecciona la OP del Informe de OPs y confirma el importe real de cada venta. El original de Manager se conserva. No se reparten ni se suman automáticamente los importes repetidos.</p>
      <p v-if="error" class="rw-error" role="alert">{{ error }}</p>
      <label v-if="sources.length > 1" class="split-choice"><input v-model="split" type="checkbox" :disabled="working" @change="toggleSplit" /><span>Son ventas diferentes: separar una venta por cada fila de Manager</span></label>
      <section class="correction-parts" aria-label="Ventas a corregir"><article v-for="{ part, index } in visibleParts" :key="part.detailIds.join(',')" :class="{ active: active === index }">
        <button type="button" class="rw-button rw-button-outlined" :aria-pressed="active === index" :disabled="working" @click="active = index">{{ split ? `Venta ${index + 1} · fila ${sources.find(d => d.id === part.detailIds[0])?.sourceRow}` : 'Venta completa' }} · Elegir OP</button>
        <p class="part-detail">{{ split ? sources.find(d => d.id === part.detailIds[0])?.detail : row.details.join('\n') }}</p>
        <p><strong>OP elegida: {{ part.record?.number || 'Pendiente' }}</strong><small v-if="part.record">{{ part.record.client }} · {{ part.record.data.cells[6] || part.record.product }}</small></p>
        <label :for="`corrected-amount-${index}`">Valor bruto · venta {{ index + 1 }}</label><NumericInput :id="`corrected-amount-${index}`" :model-value="part.amount" :aria-label="`Valor bruto venta ${index + 1}`" :max-fraction-digits="2" step="0.01" required :disabled="working" @update:model-value="part.amount = $event; changed()" @input="changed" />
      </article></section>
      <WorkspacePagination v-if="parts.length > 5" v-model="partsPage" :total="parts.length" :disabled="working" label="Páginas de ventas a corregir" />
      <section class="correction-history" :aria-label="`Informe de OPs para venta ${active + 1}`"><h3>Informe de OPs · venta {{ active + 1 }}</h3><p class="rw-small-note">Copia guardada al preparar este reporte. Busca por OP, cliente o referencia y selecciona la que corresponde.</p>
        <label class="rw-search"><Search :size="17" /><input v-model="search" aria-label="Buscar OP para corregir venta" placeholder="Buscar OP, cliente o referencia" :disabled="working" /></label>
        <p v-if="loading" role="status">Consultando OPs…</p><p v-else-if="historyError" class="rw-error" role="alert">{{ historyError }}</p><p v-else-if="!items.length" class="rw-small-note">No se encontraron OPs en la copia del histórico de este reporte.</p>
        <label v-for="record in items" :key="record.id" class="rw-history-option"><input type="radio" name="sale-correction-op" :checked="parts[active]?.historyId === record.id" :disabled="working || loading" @change="choose(record)" /><span><strong>OP {{ record.number }}</strong><small>{{ record.client || record.data.cells[5] }}</small><small>Referencia: {{ record.data.cells[6] || 'Sin informar' }}</small><small>Producto: {{ record.product || record.data.cells[9] || 'Sin informar' }}</small></span></label>
        <WorkspacePagination v-model="page" :total="total" :disabled="loading || working" label="Páginas del Informe de OPs para corrección" />
      </section>
      <label class="correction-reason">Motivo de la corrección (opcional)<textarea v-model="reason" aria-label="Motivo de la corrección de ventas" rows="3" maxlength="1000" :disabled="working" @input="changed" /></label>
      <p class="correction-total">Total asignado: <strong>{{ assignedTotal === null ? 'Sin completar' : formatNumber(assignedTotal, { maximumFractionDigits: 2 }) }}</strong></p>
      <section v-if="preview" class="correction-preview" aria-label="Vista previa de ventas corregidas"><h3>Así quedará el informe</h3><article v-for="result in previewRows" :key="result.key"><strong>OP {{ result.op }} · {{ formatNumber(result.amount!, { maximumFractionDigits: 2 }) }}</strong><p>{{ result.details.join('\n') }}</p></article><p class="rw-small-note">Guardar actualiza el informe y su Excel. Las demás incidencias conservan su revisión y la nueva versión requiere aprobación.</p></section>
    </div>
    <footer class="rw-editor-footer"><button type="button" class="rw-button rw-button-subtle" :disabled="working" @click="close">Cancelar</button><button type="button" class="rw-button rw-button-outlined" :disabled="working || !dirty" @click="showPreview"><Eye :size="17" />Previsualizar corrección</button><button type="button" class="rw-button rw-button-primary" :disabled="working || !preview" @click="save"><Save :size="17" />Guardar corrección</button></footer>
  </dialog></Teleport>
</template>
<style scoped>
.sale-correction { width: min(880px, calc(100vw - 24px)); }
.split-choice { display: flex; align-items: start; gap: 10px; line-height: 1.5; }
.split-choice input { width: 16px; height: 16px; flex: 0 0 16px; margin-top: 3px; }
.correction-parts { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 250px), 1fr)); gap: 12px; }
.correction-parts article { min-width: 0; padding: 14px; border: 1px solid var(--line); border-radius: 10px; }
.correction-parts article.active { border-color: var(--charcoal); }
.correction-parts p, .correction-preview p { white-space: pre-wrap; overflow-wrap: anywhere; line-height: 1.5; }
.correction-parts small { display: block; color: var(--muted); }
.correction-parts label, .correction-reason { display: grid; gap: 8px; font-weight: 600; }
.correction-history { border-top: 1px solid var(--line); padding-top: 16px; }
.correction-reason textarea { width: 100%; box-sizing: border-box; padding: 12px; font: inherit; border: 1px solid var(--line); border-radius: 8px; resize: vertical; }
.correction-preview { padding: 16px; background: var(--surface); border: 1px solid var(--line); border-radius: 10px; }
.correction-preview article + article { border-top: 1px solid var(--line); padding-top: 12px; }
.correction-total { font-size: 1.05rem; }
</style>
