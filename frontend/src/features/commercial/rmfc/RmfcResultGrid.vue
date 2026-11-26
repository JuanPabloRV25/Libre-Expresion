<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { Pencil, Search, X } from '@lucide/vue'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import { formatNumber } from '../../../utils/numberFormat'
import type { RmfcRow } from './types'
import { documentNumber, documentPairs, pageOf, pageSize, reportCells } from './presentation'
const props = defineProps<{ rows: RmfcRow[]; editable: boolean; busy: boolean; highlighted: string; disabled: boolean }>()
const emit = defineEmits<{ edit: [rowId: string] }>()
const page = ref(1), search = ref(''), searchInput = ref<HTMLInputElement | null>(null)
const normalize = (value: string) => value.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLocaleLowerCase('es-CO').trim().replace(/\s+/g, ' ')
const indexed = computed(() => props.rows.map(row => ({ row, values: [
  row.client, row.product, row.productCode, row.op, row.documentType, row.documentNumber, documentNumber(row.documentNumber),
  ...documentPairs(row).flatMap(doc => [doc.documentType, doc.documentNumber, documentNumber(doc.documentNumber)]),
].map(normalize) })))
const terms = computed(() => normalize(search.value).split(' ').filter(Boolean))
const filtered = computed(() => terms.value.length
  ? indexed.value.filter(({ values }) => terms.value.every(term => values.some(value => value.includes(term)))).map(({ row }) => row)
  : props.rows)
const visible = computed(() => pageOf(filtered.value, page.value))
const headers = ['FECHA', 'CLIENTE', 'REFERENCIA PRODUCTO', 'OP', 'TIPO DOCUMENTO', 'NUMERO DOCUMENTO', 'ENTREGA PARCIAL O TOTAL', 'VALOR PARCIAL O TOTAL', 'SALDO X ENTREGAR']
watch(search, () => { page.value = 1 }, { flush: 'sync' })
watch(filtered, rows => { page.value = Math.min(page.value, Math.max(1, Math.ceil(rows.length / pageSize))) })
watch([() => props.highlighted, () => props.rows], ([id]) => {
  if (!id) return
  let index = filtered.value.findIndex(row => row.id === id)
  if (index < 0 && props.rows.some(row => row.id === id)) { search.value = ''; index = filtered.value.findIndex(row => row.id === id) }
  if (index >= 0) page.value = Math.floor(index / pageSize) + 1
})
function clearSearch() { search.value = ''; searchInput.value?.focus() }
</script>
<template>
  <div class="rmfc-result-search">
    <label for="rmfc-result-search">Buscar en el resultado</label>
    <div class="rmfc-search-control"><Search :size="18" aria-hidden="true" /><input id="rmfc-result-search" ref="searchInput" v-model="search" type="search" placeholder="Documento, OP, cliente o producto" aria-describedby="rmfc-search-count" /><button v-if="search" type="button" aria-label="Limpiar búsqueda" @click="clearSearch"><X :size="16" aria-hidden="true" />Limpiar</button></div>
    <p id="rmfc-search-count" class="rmfc-muted" role="status">{{ terms.length ? `${formatNumber(filtered.length)} ${filtered.length === 1 ? 'resultado' : 'resultados'} de ${formatNumber(rows.length)} registros` : `${formatNumber(rows.length)} registros` }}</p>
  </div>
  <p v-if="!filtered.length" class="rmfc-search-empty" role="status">{{ terms.length ? 'No hay registros que coincidan con tu búsqueda.' : 'Este informe no tiene registros.' }}</p>
  <table v-if="filtered.length" class="rmfc-table" aria-label="Previsualización del informe RMFC">
    <thead><tr><th v-for="header in headers" :key="header" scope="col">{{ header }}</th><th scope="col">Acciones</th></tr></thead>
    <tbody><tr v-for="row in visible" :key="row.id" :class="{ 'rmfc-highlight': highlighted === row.id }" :data-row-id="row.id">
      <td v-for="(value, index) in reportCells(row)" :key="index"><span v-if="index === 4 || index === 5" class="rmfc-document-lines"><span v-for="(doc, d) in documentPairs(row)" :key="d" :class="{ 'rmfc-muted': !(index === 4 ? doc.documentType : doc.documentNumber) }">{{ (index === 4 ? doc.documentType : documentNumber(doc.documentNumber)) || (d === 1 ? 'Sin documento vinculado' : 'Sin dato') }}</span></span><span v-else class="rmfc-value">{{ value || (index === 8 ? 'Sin completar' : '') }}</span></td>
      <td class="rmfc-actions-cell"><div class="rmfc-row-actions" role="group" :aria-label="`Acciones del documento ${documentNumber(row.documentNumber) || 'sin número'}`">
        <button v-if="editable" type="button" class="rmfc-row-action" aria-haspopup="dialog" aria-label="Editar" title="Editar" :disabled="busy || disabled" @click="emit('edit', row.id)"><Pencil :size="17" aria-hidden="true" /></button>
      </div></td>
    </tr></tbody>
  </table>
  <div class="rmfc-card-results"><article v-for="row in visible" :key="row.id" class="rmfc-result-card" :class="{ 'rmfc-highlight': highlighted === row.id }" :data-row-id="row.id">
    <header><strong>{{ row.documentType || 'Documento' }} {{ documentNumber(row.documentNumber) || 'Por verificar' }}</strong></header>
    <dl><div v-for="(value, index) in reportCells(row)" :key="index" :class="{ 'rmfc-wide': index === 2 || index === 8 }"><dt>{{ index === 8 ? 'Saldo pendiente' : headers[index] }}</dt><dd><span v-if="index === 4 || index === 5" class="rmfc-document-lines"><span v-for="(doc, d) in documentPairs(row)" :key="d">{{ (index === 4 ? doc.documentType : documentNumber(doc.documentNumber)) || (d === 1 ? 'Sin documento vinculado' : 'Sin dato') }}</span></span><span v-else>{{ value || (index === 8 ? 'Sin completar' : '') }}</span></dd></div></dl>
    <footer class="rmfc-card-actions"><h3>Acciones</h3><div class="rmfc-row-actions" role="group" :aria-label="`Acciones del documento ${documentNumber(row.documentNumber) || 'sin número'}`">
      <button v-if="editable" type="button" class="rmfc-row-action" aria-haspopup="dialog" aria-label="Editar" title="Editar" :disabled="busy || disabled" @click="emit('edit', row.id)"><Pencil :size="17" aria-hidden="true" /></button>
    </div></footer>
  </article></div>
  <WorkspacePagination v-model="page" :total="filtered.length" label="Páginas del resultado RMFC" />
</template>

<style scoped>
.rmfc-document-lines { display: grid; gap: 8px; }
.rmfc-document-lines > span { display: block; min-height: 24px; line-height: 24px; overflow-wrap: anywhere; }
.rmfc-result-search { display: grid; gap: 9px; padding: 0 24px 20px; }
.rmfc-result-search > label { font-size: .85rem; font-weight: 650; }
.rmfc-search-control { display: flex; align-items: center; gap: 10px; min-width: 0; max-width: 680px; padding: 0 12px; border: 1px solid var(--line); border-radius: 9px; background: white; color: var(--muted); }
.rmfc-search-control:focus-within { border-color: var(--orange); box-shadow: 0 0 0 2px var(--orange-soft); }
.rmfc-search-control > svg { flex-shrink: 0; }
.rmfc-search-control input { min-width: 0; width: 100%; min-height: 44px; padding: 10px 0; border: 0; background: transparent; color: var(--charcoal); font: inherit; font-size: .88rem; }
.rmfc-search-control input:focus-visible { outline: 0; }
.rmfc-search-control input::-webkit-search-cancel-button { display: none; }
.rmfc-search-control button { display: inline-flex; align-items: center; justify-content: center; gap: 4px; flex-shrink: 0; min-height: 40px; padding: 0 2px; border: 0; background: transparent; color: var(--orange-dark); font-size: .8rem; cursor: pointer; }
.rmfc-result-search > p { margin: 0; }
.rmfc-search-empty { padding: 10px 24px 24px; color: var(--muted); font-size: .9rem; }
@media (max-width: 600px) {
  .rmfc-result-search { padding: 0 17px 18px; }
  .rmfc-search-control { gap: 7px; padding: 0 9px; }
  .rmfc-search-empty { padding: 8px 17px 18px; }
}
</style>
