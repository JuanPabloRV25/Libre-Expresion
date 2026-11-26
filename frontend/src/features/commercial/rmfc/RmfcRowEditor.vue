<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { Search } from '@lucide/vue'
import NumericInput from '../../../components/NumericInput.vue'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import { useRemotePage } from '../../../composables/useRemotePage'
import { reportNumericValidity } from '../../../utils/numberFormat'
import { rmfcService } from './rmfcService'
import { documentNumber, documentPairs } from './presentation'
import type { RmfcEditableRow, RmfcHistoryEntry, RmfcReport, RmfcRow, SaveRmfcRequest } from './types'

const props = defineProps<{ report: RmfcReport; row: RmfcRow; busy: boolean; disabled: boolean }>()
const emit = defineEmits<{ dirty: [value: boolean]; save: [request: Omit<SaveRmfcRequest, 'version'>, message: string, rowId: string]; cancel: [] }>()
const fields = ['date', 'client', 'product', 'op', 'documentType', 'documentNumber', 'quantity', 'partial', 'balance'] as const
const values = (r: RmfcRow): RmfcEditableRow => ({ date: r.date, client: r.client, product: r.product, op: r.op,
  selectedHistoryId: r.selectedHistoryId, documentType: r.documentType, documentNumber: documentNumber(r.documentNumber), quantity: r.quantity, partial: r.partial, balance: r.balance })
const form = reactive(values(props.row)), element = ref<HTMLFormElement>()
const relatedValues = (r: RmfcRow) => { const d = documentPairs(r)[1]!; return { rowId: r.id, linkedRowId: d.rowId, documentType: d.documentType, documentNumber: documentNumber(d.documentNumber) } }
const related = reactive(relatedValues(props.row)), documentSearch = ref('')
const relatedChanged = computed(() => JSON.stringify(related) !== JSON.stringify(relatedValues(props.row)))
const availableDocuments = computed(() => (props.report.unlinkedDocuments ?? []).filter(d => `${d.documentType} ${d.documentNumber}`.toLowerCase().includes(documentSearch.value.toLowerCase())).slice(0, 100))
function linkDocument(event: Event) {
  const id = (event.target as HTMLSelectElement).value
  const doc = props.report.unlinkedDocuments?.find(d => d.rowId === id)
  if (doc) Object.assign(related, { linkedRowId: doc.rowId, documentType: doc.documentType, documentNumber: documentNumber(doc.documentNumber) })
  else if (!id) related.linkedRowId = null
}
const showHistory = ref(false), search = ref(''), explicitOp = ref(false)
const invalidQuantity = ref(false), invalidPartial = ref(false)
const changed = computed(() => {
  const original = values(props.row)
  return fields.filter(f => form[f] !== original[f] || (f === 'op' && (explicitOp.value || form.selectedHistoryId !== original.selectedHistoryId)))
})
const dirty = computed(() => changed.value.length > 0 || relatedChanged.value || invalidQuantity.value || invalidPartial.value)
watch(dirty, value => emit('dirty', value))
watch(() => props.row, row => { Object.assign(form, values(row)); Object.assign(related, relatedValues(row)); explicitOp.value = false; invalidQuantity.value = false; invalidPartial.value = false; showHistory.value = false })
const { items: history, total, page, loading, error } = useRemotePage<RmfcHistoryEntry>({
  query: () => [props.report.id, props.report.version, showHistory.value, search.value],
  load: (page, size, signal) => showHistory.value ? rmfcService.historyPage(props.report, search.value, page, size, signal)
    : Promise.resolve({ items: [], page: 1, pageSize: size, totalCount: 0, totalPages: 0 }),
})
function selectOp(entry: RmfcHistoryEntry) {
  form.op = entry.op; form.selectedHistoryId = entry.id; explicitOp.value = true; showHistory.value = false
}
function save() {
  if (!dirty.value || props.busy || props.disabled || !reportNumericValidity(element.value)) return
  const rowValues = { ...form, date: form.date || null, documentNumber: documentNumber(form.documentNumber) }
  emit('save', { action: 'documents', rowId: props.row.id, rowValues, rowFields: [...changed.value], ...(relatedChanged.value ? { relatedDocument: { ...related, documentNumber: documentNumber(related.documentNumber) } } : {}) }, 'Registro guardado', props.row.id)
}
</script>

<template>
  <form ref="element" class="rmfc-row-editor" @submit.prevent="save">
    <fieldset :disabled="busy || disabled">
      <div class="rmfc-row-form-grid">
        <label class="rmfc-field">Fecha<input v-model="form.date" type="date" /></label>
        <label class="rmfc-field">Cliente<input v-model="form.client" maxlength="32767" /></label>
        <label class="rmfc-field rmfc-row-wide">Referencia producto<input v-model="form.product" maxlength="32767" /></label>
        <div class="rmfc-row-wide"><label class="rmfc-field">OP<input v-model="form.op" maxlength="100" autocomplete="off" @input="form.selectedHistoryId = null; explicitOp = true" /></label><button class="rmfc-button" type="button" :aria-expanded="showHistory" @click="showHistory = !showHistory"><Search :size="16" />Buscar OP en el histórico</button></div>
        <div class="rmfc-row-wide rmfc-document-pairs" role="group" aria-label="Documentos del registro">
          <div><label class="rmfc-field">Tipo documento 1<input v-model="form.documentType" placeholder="Sin verificar" maxlength="32767" /></label><label class="rmfc-field">Número documento 1<input v-model="form.documentNumber" placeholder="Sin verificar" inputmode="numeric" maxlength="32767" /></label></div>
          <div><label class="rmfc-field">Tipo documento 2<input v-model="related.documentType" placeholder="Sin verificar" maxlength="32767" /></label><label class="rmfc-field">Número documento 2<input v-model="related.documentNumber" placeholder="Sin verificar" inputmode="numeric" maxlength="32767" /></label></div>
          <details v-if="(report.unlinkedDocuments?.length ?? 0) || related.linkedRowId"><summary>Vincular factura del informe</summary>
            <label class="rmfc-field">Buscar documento<input v-model="documentSearch" type="search" /></label>
            <label class="rmfc-field">Factura<select aria-label="Factura" :value="related.linkedRowId ?? ''" @change="linkDocument"><option value="">Sin vincular</option><option v-if="related.linkedRowId" :value="related.linkedRowId">{{ related.documentType }} {{ related.documentNumber }}</option><option v-for="doc in availableDocuments" :key="doc.rowId!" :value="doc.rowId!">{{ doc.documentType || 'Sin verificar' }} {{ doc.documentNumber || 'Sin verificar' }}</option></select></label>
          </details>
        </div>
        <label class="rmfc-field">Entrega parcial o total<NumericInput v-model="form.quantity" step="any" @validity="invalidQuantity = !$event" /></label>
        <label class="rmfc-field">Valor parcial o total<NumericInput v-model="form.partial" step="any" @validity="invalidPartial = !$event" /></label>
        <label class="rmfc-field rmfc-row-wide">Saldo pendiente<input v-model="form.balance" maxlength="2000" /></label>
      </div>
      <section v-if="showHistory" class="rmfc-op-picker" aria-label="Buscar OP en el histórico">
        <label class="rmfc-field">Buscar OP, cliente o referencia<input v-model="search" type="search" /></label>
        <p v-if="error" class="rmfc-error" role="alert">{{ error }}</p>
        <p v-else-if="loading" role="status">Buscando OP…</p>
        <p v-else-if="!history.length" class="rmfc-muted">No se encontraron OP en el histórico del informe.</p>
        <ul v-else><li v-for="entry in history" :key="entry.id"><div><strong>{{ entry.op }}</strong><small>{{ entry.client }} · {{ entry.reference }}</small></div><button type="button" class="rmfc-button" @click="selectOp(entry)">Usar OP {{ entry.op }}</button></li></ul>
        <WorkspacePagination v-model="page" :total="total" :disabled="loading" label="Páginas de OP para editar RMFC" />
      </section>
    </fieldset>
    <div class="rmfc-actions"><button type="submit" class="rmfc-button primary" :disabled="busy || disabled || !dirty">{{ busy ? 'Guardando…' : 'Guardar cambios' }}</button><button type="button" class="rmfc-button" :disabled="busy" @click="emit('cancel')">Cancelar</button></div>
  </form>
</template>

<style scoped>
fieldset { border: 0; padding: 0; margin: 0; min-width: 0; }
.rmfc-row-form-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 0 16px; }
.rmfc-row-wide { grid-column: 1 / -1; }
.rmfc-row-wide > button { margin: -4px 0 16px; }
.rmfc-document-pairs > div { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 16px; }
.rmfc-document-pairs details { margin-bottom: 20px; }
.rmfc-document-pairs summary { cursor: pointer; margin-bottom: 12px; }
.rmfc-op-picker { border-top: 1px solid #e8e3de; padding-top: 16px; margin-bottom: 20px; }
.rmfc-op-picker ul { list-style: none; padding: 0; }
.rmfc-op-picker li { display: flex; align-items: center; justify-content: space-between; gap: 10px; padding: 12px 0; border-bottom: 1px solid #eee8e2; }
.rmfc-op-picker li > div { min-width: 0; overflow-wrap: anywhere; }
.rmfc-op-picker small { display: block; color: #756b64; margin-top: 4px; }
@media (max-width: 540px) { .rmfc-row-form-grid, .rmfc-document-pairs > div { grid-template-columns: minmax(0, 1fr); }.rmfc-op-picker li { align-items: flex-start; flex-direction: column; } }
</style>
