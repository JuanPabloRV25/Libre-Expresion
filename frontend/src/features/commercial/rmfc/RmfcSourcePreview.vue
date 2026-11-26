<script setup lang="ts">
import { computed, ref } from 'vue'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import { displayDate, displayNumber, pageOf, relevantSources } from './presentation'
import type { RmfcRow, RmfcSourceRow } from './types'
const props = defineProps<{ row: RmfcRow; sources: RmfcSourceRow[] }>()
const page = ref(1)
const parts = computed(() => relevantSources(props.sources, props.row.sourceRowIds))
const visible = computed(() => pageOf(parts.value, page.value))
</script>
<template>
  <section class="rmfc-source-preview" aria-label="Filas de origen del registro">
    <div class="rmfc-section-heading"><div><h3>Documento {{ row.documentNumber || 'por verificar' }}</h3><p class="rmfc-muted">{{ displayNumber(parts.length) }} {{ parts.length === 1 ? 'fila de origen' : 'filas de origen' }} · Valor parcial o total: <strong>{{ displayNumber(row.partial) }}</strong></p></div></div>
    <div v-for="source in visible" :key="source.id" class="rmfc-source-card"><header><strong>{{ source.sheet }} · Fila {{ source.excelRow }}</strong></header><dl><div><dt>Producto</dt><dd>{{ source.mcnProduct || 'Sin código' }} · {{ source.proNombre || 'Sin referencia' }}</dd></div><div><dt>Cliente</dt><dd>{{ source.vinNombre || 'Sin cliente' }}</dd></div><div><dt>Identificación del cliente</dt><dd>{{ source.mcnVincula || 'Sin informar' }}</dd></div><div><dt>Fecha</dt><dd>{{ displayDate(source.mcnFecha) }}</dd></div><div><dt>Documento</dt><dd>{{ source.mcnTipoDoc }} {{ source.mcnNumeDoc }}</dd></div><div><dt>Cantidad</dt><dd>{{ displayNumber(source.mcnCantid) }}</dd></div><div><dt>Valor parcial de la fila</dt><dd>{{ displayNumber(source.mcnParciO) }}</dd></div></dl></div>
    <WorkspacePagination :model-value="page" :total="parts.length" label="Páginas de filas de origen" @update:model-value="page = $event" />
  </section>
</template>
