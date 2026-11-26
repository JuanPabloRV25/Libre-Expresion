<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { Search, X } from '@lucide/vue'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import NumericInput from '../../../components/NumericInput.vue'
import { reportNumericValidity } from '../../../utils/numberFormat'
import { displayDate, displayNumber, displayOriginalCell, documentNumber, documentPairs, pageOf, relevantSources } from './presentation'
import { rmfcService } from './rmfcService'
import { useRemotePage } from '../../../composables/useRemotePage'
import type { RmfcFinding, RmfcReport, RmfcSourceRow, SaveRmfcRequest } from './types'
const props = defineProps<{ report: RmfcReport; editable: boolean; busy: boolean; disabled: boolean; requestedRowId: string; embedded?: boolean }>()
const emit = defineEmits<{ dirty: [value: boolean]; save: [request: Omit<SaveRmfcRequest, 'version'>, message: string, rowId: string]; close: [] }>()
const page = ref(1), selectedId = ref(''), sourcePage = ref(1)
const incidenceSearch = ref(''), incidenceInput = ref<HTMLInputElement | null>(null)
const selectedHistory = ref(''), quantity = ref<number | null>(null), allHistory = ref(false), search = ref(''), validation = ref('')
const numericDirty = ref(false), numericEpoch = ref(0), panel = ref<HTMLElement | null>(null)
const editedSource = ref<RmfcSourceRow | null>(null), sourceOriginal = ref('')
const fieldLabels: Record<string, string> = { op: 'OP', quantity: 'Cantidad de entrega', balance: 'Saldo pendiente', productCode: 'Código de producto', product: 'Referencia del producto', client: 'Cliente', documentNumber: 'Número de documento', documentType: 'Tipo de documento', date: 'Fecha', partial: 'Valor parcial o total' }
const normalize = (value: string) => value.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLocaleLowerCase('es-CO').trim().replace(/\s+/g, ' ')
const rowsById = computed(() => new Map(props.report.rows.map(value => [value.id, value])))
const sourcesById = computed(() => new Map(props.report.sourceRows.map(value => [value.id, value])))
const indexedFindings = computed(() => props.report.findings.map(finding => {
  const current = rowsById.value.get(finding.rowId)
  const previous = props.report.retainedDecisions.find(value => value.id === finding.retainedId)
  const values = [fieldLabels[finding.field] ?? finding.field, finding.message, previous?.value ?? '']
  if (current) values.push(current.client, current.product, current.productCode, current.op, current.documentType, current.documentNumber,
    ...documentPairs(current).flatMap(doc => [doc.documentType, doc.documentNumber, documentNumber(doc.documentNumber)]))
  else for (const id of finding.sourceRowIds) {
    const source = sourcesById.value.get(id)
    if (source) values.push(source.vinNombre ?? '', source.proNombre ?? '', source.mcnProduct ?? '', source.mcnTipoDoc ?? '', documentNumber(source.mcnNumeDoc ?? ''))
  }
  return { finding, values: values.map(normalize) }
}))
const terms = computed(() => normalize(incidenceSearch.value).split(' ').filter(Boolean))
const filteredFindings = computed(() => terms.value.length
  ? indexedFindings.value.filter(({ values }) => terms.value.every(term => values.some(value => value.includes(term)))).map(({ finding }) => finding)
  : props.report.findings)
const active = computed(() => filteredFindings.value.find(finding => finding.id === selectedId.value))
const row = computed(() => props.report.rows.find(value => value.id === active.value?.rowId))
const activeDocuments = computed(() => row.value ? documentPairs(row.value).filter(doc => doc.documentType || doc.documentNumber) : [])
const findings = computed(() => pageOf(filteredFindings.value, page.value))
const sources = computed(() => relevantSources(props.report.sourceRows, active.value?.sourceRowIds ?? []))
const visibleSources = computed(() => pageOf(sources.value, sourcePage.value))
const { items: visibleCandidates, total: candidateTotal, page: candidatePage, loading: candidateLoading, error: candidateError } = useRemotePage({
  query: () => [props.report.version, active.value?.id, row.value?.id, allHistory.value, search.value],
  load: (page, size, signal) => !row.value || active.value?.field !== 'op' || (!allHistory.value && !row.value.candidateIds.length)
    ? Promise.resolve({ items: [], page: 1, pageSize: size, totalCount: 0, totalPages: 1 })
    : rmfcService.historyPage(props.report, search.value, page, size, signal, undefined, allHistory.value ? undefined : row.value.id),
})
const quantityCase = computed(() => active.value?.field === 'quantity' && active.value.code === 'confirmation_required')
const opCase = computed(() => active.value?.field === 'op')
const retainedCase = computed(() => active.value?.code === 'retained_decision')
const retainedItem = computed(() => props.report.retainedDecisions.find(value => value.id === active.value?.retainedId))
const dirty = computed(() => numericDirty.value || !!selectedHistory.value || quantity.value !== null || (!!editedSource.value && JSON.stringify(editedSource.value) !== sourceOriginal.value))
const retained = computed(() => props.report.retainedDecisions.filter(value => value.rowId === row.value?.id && value.field === active.value?.field))
function originalCells(source: RmfcSourceRow) {
  const labels: Record<string, string> = { MCNVINCULA: 'Identificación del cliente', VINNOMBRE: 'Cliente', MCNPRODUCT: 'Código de producto', PRONOMBRE: 'Referencia del producto', MCNFECHA: 'Fecha', MCNTIPODOC: 'Tipo de documento', MCNNUMEDOC: 'Número de documento', MCNCANTID: 'Cantidad', MCNPARCI_O: 'Valor parcial' }
  return Object.entries(source.sourceCells).filter(([key]) => key in labels).map(([key, value]) => ({ label: labels[key], value: displayOriginalCell(key, value) }))
}
watch(dirty, value => emit('dirty', value))
function numericValidity(valid: boolean) { if (!valid) numericDirty.value = true }
function clear() { selectedHistory.value = ''; quantity.value = null; numericDirty.value = false; numericEpoch.value++; editedSource.value = null; sourceOriginal.value = ''; sourcePage.value = 1; candidatePage.value = 1; allHistory.value = false; search.value = ''; validation.value = '' }
function choose(finding: RmfcFinding) {
  if (dirty.value && !window.confirm('Hay una corrección sin guardar. ¿Descartar ese cambio?')) return
  selectedId.value = finding.id; clear()
}
function selectRequested() {
  const target = filteredFindings.value.find(finding => finding.rowId === props.requestedRowId) ?? filteredFindings.value[0]
  if (target) { selectedId.value = target.id; page.value = Math.floor(filteredFindings.value.indexOf(target) / 5) + 1 }
  else selectedId.value = ''
  clear()
}
watch(() => props.requestedRowId, selectRequested, { immediate: true })
watch(incidenceSearch, () => { page.value = 1; selectedId.value = filteredFindings.value[0]?.id ?? ''; clear() }, { flush: 'sync' })
watch(() => props.report, () => {
  const same = filteredFindings.value.find(value => value.id === selectedId.value)
  page.value = Math.min(page.value, Math.max(1, Math.ceil(filteredFindings.value.length / 5)))
  selectedId.value = same?.id ?? filteredFindings.value[(page.value - 1) * 5]?.id ?? ''
  clear()
})
function clearIncidenceSearch() { if (!props.busy && !dirty.value) { incidenceSearch.value = ''; incidenceInput.value?.focus() } }
function editSource(source: RmfcSourceRow) {
  if (dirty.value && !window.confirm('Hay una corrección sin guardar. ¿Descartar ese cambio?')) return
  clear(); editedSource.value = JSON.parse(JSON.stringify(source)) as RmfcSourceRow; sourceOriginal.value = JSON.stringify(editedSource.value)
}
function save() {
  if (!active.value || !props.editable || props.busy || props.disabled) return
  if (!reportNumericValidity(panel.value)) return
  validation.value = ''
  if (retainedCase.value && retainedItem.value) { emit('save', { action: 'dismissRetained', retainedId: retainedItem.value.id }, 'Dato anterior revisado sin aplicarlo al nuevo resultado', ''); return }
  if (!row.value) return
  const doc = row.value.documentNumber || 'sin número'
  if (opCase.value) {
    if (!selectedHistory.value) { validation.value = 'Selecciona la OP del histórico que corresponda a este documento.'; return }
    emit('save', { action: 'op', rowId: row.value.id, historyId: selectedHistory.value }, `OP guardada para el documento ${doc}`, row.value.id)
  } else if (quantityCase.value) {
    const value = quantity.value
    if (value === null || !Number.isFinite(value)) { validation.value = 'Escribe la cantidad final que confirmas para este grupo.'; return }
    emit('save', { action: 'quantity', rowId: row.value.id, quantity: value }, `Cantidad guardada para el documento ${doc}`, row.value.id)
  } else if (editedSource.value) {
    const source = JSON.parse(JSON.stringify(editedSource.value)) as RmfcSourceRow
    source.mcnFecha = source.mcnFecha || null
    if ([source.mcnCantid, source.mcnParciO].some(value => value !== null && !Number.isFinite(value))) { validation.value = 'Revisa los valores numéricos de esta partida.'; return }
    const before = JSON.parse(sourceOriginal.value) as RmfcSourceRow
    const editableFields = ['mcnVincula', 'vinNombre', 'mcnProduct', 'proNombre', 'mcnFecha', 'mcnTipoDoc', 'mcnNumeDoc', 'mcnCantid', 'mcnParciO'] as const
    const sourceFields = editableFields.filter(field => source[field] !== before[field])
    if (!sourceFields.length) { validation.value = 'Modifica el campo que necesitas corregir antes de guardar.'; return }
    emit('save', { action: 'source', sourceRowId: source.id, sourceValues: source, sourceFields }, `Corrección guardada para la partida ${source.excelRow}`, row.value.id)
  } else validation.value = 'Abre la partida que necesitas corregir.'
}
function close() { if (dirty.value && !window.confirm('Hay una corrección sin guardar. ¿Descartar ese cambio?')) return; emit('dirty', false); emit('close') }
</script>
<template>
  <section ref="panel" class="rmfc-reviews" :class="{ 'rmfc-panel': !embedded }" aria-labelledby="rmfc-reviews-title">
    <div class="rmfc-section-heading"><div><h2 id="rmfc-reviews-title">{{ embedded ? 'Incidencias de OP' : 'Resolver incidencias de OP' }} <span class="rmfc-count">{{ displayNumber(report.totalPending) }}</span></h2><p class="rmfc-muted">Abre un caso y guarda la corrección del campo indicado.</p></div><button type="button" class="rmfc-button" :disabled="busy" @click="close">Cerrar revisión</button></div>
    <p v-if="!report.findings.length" class="rmfc-empty">Todas las incidencias de OP están resueltas. Puedes consultar el resultado actualizado.</p>
    <div v-else class="rmfc-review-layout">
      <aside aria-label="Incidencias pendientes">
        <div class="rmfc-incidence-search">
          <label for="rmfc-incidence-search">Buscar incidencias</label>
          <div class="rmfc-incidence-control"><Search :size="17" aria-hidden="true" /><input id="rmfc-incidence-search" ref="incidenceInput" v-model="incidenceSearch" type="search" placeholder="Documento, cliente o producto" aria-describedby="rmfc-incidence-search-count" :disabled="busy || dirty" /><button v-if="incidenceSearch" type="button" aria-label="Limpiar búsqueda de incidencias" :disabled="busy || dirty" @click="clearIncidenceSearch"><X :size="16" aria-hidden="true" /></button></div>
          <p id="rmfc-incidence-search-count" class="rmfc-muted" role="status">{{ terms.length ? `${displayNumber(filteredFindings.length)} ${filteredFindings.length === 1 ? 'coincidencia' : 'coincidencias'} de ${displayNumber(report.findings.length)} incidencias` : `${displayNumber(report.findings.length)} incidencias pendientes` }}</p>
        </div>
        <p v-if="!filteredFindings.length" class="rmfc-muted" role="status">No hay incidencias pendientes que coincidan con esta búsqueda.</p>
        <div class="rmfc-case-list"><button v-for="finding in findings" :key="finding.id" :data-finding-id="finding.id" type="button" class="rmfc-case" :class="{ selected: selectedId === finding.id }" :disabled="busy" :aria-pressed="selectedId === finding.id" @click="choose(finding)"><strong>{{ fieldLabels[finding.field] ?? finding.field }} · {{ rowsById.get(finding.rowId)?.documentNumber || 'Documento sin número' }}</strong><span>{{ finding.message }}</span></button></div><WorkspacePagination v-model="page" :total="filteredFindings.length" label="Páginas de incidencias RMFC" :disabled="busy || dirty" />
      </aside>
      <article v-if="active && (row || retainedCase)" class="rmfc-case-content" :aria-busy="busy">
        <h3>{{ fieldLabels[active.field] ?? active.field }}</h3><p class="rmfc-muted">{{ active.message }}</p>
        <dl v-if="row" class="rmfc-case-context"><div><dt>Documentos</dt><dd class="rmfc-case-documents"><span v-for="(doc, index) in activeDocuments" :key="index">{{ doc.documentType }} {{ documentNumber(doc.documentNumber) || 'Por verificar' }}</span><span v-if="!activeDocuments.length">Por verificar</span></dd></div><div><dt>Producto</dt><dd>{{ row.product || row.productCode || 'Por identificar' }}</dd></div><div><dt>Cliente</dt><dd>{{ row.client || 'Por identificar' }}</dd></div><div><dt>Valor parcial o total</dt><dd>{{ displayNumber(row.partial) }}</dd></div></dl>
        <div v-for="(retainedValue, index) in retained" :key="index" class="rmfc-reconfirm"><strong>Dato anterior conservado: {{ (retainedValue.field === 'quantity' ? displayOriginalCell('MCNCANTID', retainedValue.value) : retainedValue.value) || '(vacío)' }}</strong><p>{{ retainedValue.reason }}</p></div>
        <div v-if="retainedCase && retainedItem" class="rmfc-reconfirm"><strong>Dato anterior: {{ (retainedItem.field === 'quantity' ? displayOriginalCell('MCNCANTID', retainedItem.value) : retainedItem.value) || '(vacío)' }}</strong><p>{{ retainedItem.reason }}</p><p>Las partidas cambiaron de grupo. Este dato se conserva para revisión y no se copia al nuevo resultado.</p></div>
        <template v-else-if="opCase">
          <p class="rmfc-muted">El cruce compara cliente y referencia juntos. Revisa la incidencia y selecciona la OP que pertenece a este documento.</p>
          <div class="rmfc-actions"><button type="button" class="rmfc-button" :aria-pressed="allHistory" :disabled="busy" @click="allHistory = !allHistory">{{ allHistory ? 'Ver candidatas por cliente y referencia' : 'Consultar todo el histórico' }}</button></div>
          <label v-if="allHistory" class="rmfc-field" style="margin-top: 14px">Buscar en el histórico<input v-model="search" placeholder="Número OP, cliente o producto" /></label>
          <p v-if="candidateLoading" class="rmfc-muted" role="status">Consultando el histórico utilizado…</p><p v-else-if="candidateError" class="rmfc-error" role="alert">{{ candidateError }}</p><p v-else-if="!candidateTotal" class="rmfc-muted" style="margin-top: 14px">{{ allHistory ? 'No hay OP con esos datos en el histórico utilizado.' : 'No hay candidatas con el mismo cliente y referencia. Puedes consultar el histórico.' }}</p>
          <label v-for="candidate in visibleCandidates" :key="candidate.id" class="rmfc-candidate"><input v-model="selectedHistory" type="radio" name="rmfc-history" :value="candidate.id" :disabled="!editable || busy || disabled || candidateLoading || !!candidateError" /><span><strong>OP {{ candidate.op }}</strong><span>{{ candidate.product || candidate.reference || candidate.productCode }}</span><small>{{ candidate.client || 'Cliente no informado' }} · {{ candidate.productCode || 'Sin código de producto' }}<br />Referencia: {{ candidate.reference || 'Sin referencia' }}</small></span></label>
          <WorkspacePagination v-if="candidateTotal" v-model="candidatePage" :total="candidateTotal" :disabled="candidateLoading" label="Páginas de OP del histórico" />
        </template>
        <label v-else-if="quantityCase" class="rmfc-field">Cantidad final de entrega<NumericInput :key="numericEpoch" v-model="quantity" step="any" :disabled="!editable || busy || disabled" placeholder="Escribe la cantidad que confirmas" @validity="numericValidity" /></label>
        <template v-else>
          <p class="rmfc-muted">Selecciona la partida de origen que necesita corrección.</p>
          <div v-for="source in visibleSources" :key="source.id" class="rmfc-source-card"><header><span>{{ source.sheet }} · Fila {{ source.excelRow }}</span><button v-if="editable" type="button" class="rmfc-button text" :disabled="busy || disabled" @click="editSource(source)">Corregir partida</button></header><dl><div><dt>Producto</dt><dd>{{ source.mcnProduct || 'Sin código' }} · {{ source.proNombre || 'Sin referencia' }}</dd></div><div><dt>Cliente</dt><dd>{{ source.vinNombre || 'Sin cliente' }}</dd></div><div><dt>Documento</dt><dd>{{ source.mcnTipoDoc }} {{ source.mcnNumeDoc }}</dd></div></dl></div>
          <WorkspacePagination v-if="sources.length" v-model="sourcePage" :total="sources.length" label="Páginas de partidas que requieren corrección" />
          <form v-if="editedSource" :key="`${editedSource.id}:${numericEpoch}`" class="rmfc-source-form" style="margin-top: 18px" @submit.prevent="save"><h3>Corregir fila {{ editedSource.excelRow }}</h3><label class="rmfc-field">Código del producto<input v-model="editedSource.mcnProduct" :disabled="busy || disabled" /></label><label class="rmfc-field">Referencia del producto<input v-model="editedSource.proNombre" :disabled="busy || disabled" /></label><label class="rmfc-field">Identificación del cliente<input v-model="editedSource.mcnVincula" :disabled="busy || disabled" /></label><label class="rmfc-field">Cliente<input v-model="editedSource.vinNombre" :disabled="busy || disabled" /></label><label class="rmfc-field">Fecha<input v-model="editedSource.mcnFecha" type="date" :disabled="busy || disabled" /></label><label class="rmfc-field">Tipo de documento<input v-model="editedSource.mcnTipoDoc" :disabled="busy || disabled" /></label><label class="rmfc-field">Número de documento<input v-model="editedSource.mcnNumeDoc" :disabled="busy || disabled" /></label><label class="rmfc-field">Cantidad de la partida<NumericInput v-model="editedSource.mcnCantid" step="any" :disabled="busy || disabled" @validity="numericValidity" /></label><label class="rmfc-field">Valor parcial de la partida<NumericInput v-model="editedSource.mcnParciO" step="any" :disabled="busy || disabled" @validity="numericValidity" /></label></form>
        </template>
        <p v-if="validation" class="rmfc-error" role="alert">{{ validation }}</p>
        <div v-if="editable" class="rmfc-actions" style="margin-top: 20px"><button type="button" class="rmfc-button primary" :disabled="busy || disabled" @click="save">{{ busy ? 'Guardando…' : retainedCase ? 'No aplicar este dato anterior' : opCase ? 'Guardar OP' : quantityCase ? 'Guardar cantidad' : 'Guardar corrección' }}</button><button v-if="dirty" type="button" class="rmfc-button" :disabled="busy" @click="clear">Cancelar edición</button></div>
        <details class="rmfc-evidence"><summary>Consultar filas de origen</summary><div v-for="source in visibleSources" :key="source.id" class="rmfc-source-card"><header><span>{{ source.sheet }} · Fila {{ source.excelRow }}</span></header><dl><div><dt>Producto</dt><dd>{{ source.mcnProduct || 'Sin código' }} · {{ source.proNombre || 'Sin referencia' }}</dd></div><div><dt>Cliente</dt><dd>{{ source.vinNombre || 'Sin cliente' }}</dd></div><div><dt>Fecha</dt><dd>{{ displayDate(source.mcnFecha) }}</dd></div><div><dt>Documento</dt><dd>{{ source.mcnTipoDoc }} {{ source.mcnNumeDoc }}</dd></div><div><dt>Cantidad</dt><dd>{{ displayNumber(source.mcnCantid) }}</dd></div><div><dt>Valor parcial</dt><dd>{{ displayNumber(source.mcnParciO) }}</dd></div></dl><details v-if="originalCells(source).length" class="rmfc-evidence"><summary>Datos originales del Excel</summary><dl style="margin-top: 12px"><div v-for="cell in originalCells(source)" :key="cell.label"><dt>{{ cell.label }}</dt><dd>{{ cell.value || '(vacío)' }}</dd></div></dl></details></div><WorkspacePagination v-if="sources.length" v-model="sourcePage" :total="sources.length" label="Páginas de evidencia de origen" /></details>
      </article>
    </div>
  </section>
</template>

<style scoped>
.rmfc-incidence-search { display: grid; gap: 8px; margin-bottom: 14px; min-width: 0; }
.rmfc-incidence-search > label { font-size: .85rem; font-weight: 650; }
.rmfc-incidence-search > p { margin: 0; font-size: .78rem; }
.rmfc-incidence-control { display: flex; gap: 7px; align-items: center; min-width: 0; padding: 0 9px; border: 1px solid var(--line); border-radius: 9px; background: white; color: var(--muted); }
.rmfc-incidence-control:focus-within { border-color: var(--orange); box-shadow: 0 0 0 2px var(--orange-soft); }
.rmfc-incidence-control > svg { flex-shrink: 0; }
.rmfc-incidence-control input { min-width: 0; width: 100%; min-height: 44px; padding: 10px 0; border: 0; background: transparent; font: inherit; font-size: .83rem; }
.rmfc-incidence-control input:focus-visible { outline: 0; }
.rmfc-incidence-control input::-webkit-search-cancel-button { display: none; }
.rmfc-incidence-control button { display: inline-flex; align-items: center; justify-content: center; flex-shrink: 0; min-width: 32px; min-height: 40px; border: 0; background: transparent; color: var(--orange-dark); cursor: pointer; }
.rmfc-case-documents { display: grid; gap: 4px; }
</style>
