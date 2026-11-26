<script setup lang="ts">
import { computed, ref } from 'vue'
import type { DashboardRead } from './dashboardService'
import { dashboardNumber as number, dashboardPercent as percent } from './dashboardPresentation'
const props = defineProps<{ data: DashboardRead }>()
defineEmits<{ select: [seller: string, line: string] }>()
const seller = ref(''), line = ref('')
const columns = computed(() => props.data.view.lines.filter(r => !line.value || r.name === line.value))
const rows = computed(() => props.data.view.sellers.filter(r => !seller.value || r.name === seller.value))
const key = (advisor: string, product: string) => JSON.stringify([advisor.toLocaleUpperCase(), product.toLocaleUpperCase()])
const cells = computed(() => new Map(props.data.view.matrix?.map(c => [key(c.seller, c.line), c]) ?? []))
const amount = (item: import('./dashboardService').DashboardAmount | undefined) => item ? number(item.value ?? (item.knownSubtotal !== 0 ? item.knownSubtotal : null)) : '—'
const excluded = (name: string) => props.data.settings.excludedLines.some(l => l.toLocaleUpperCase() === name.toLocaleUpperCase())
</script>
<template>
  <section class="dr-chart-card"><header><div><h2>Ventas por asesor y línea</h2><p>Importes netos en COP. Selecciona un valor para consultar los documentos que lo forman.</p></div></header>
    <div class="cd-filters"><label>Asesor<select v-model="seller" aria-label="Filtrar matriz por asesor"><option value="">Todos</option><option v-for="item in data.view.sellers" :key="item.name">{{ item.name }}</option></select></label><label>Línea<select v-model="line" aria-label="Filtrar matriz por línea"><option value="">Todas</option><option v-for="item in data.view.lines" :key="item.name">{{ item.name }}</option></select></label><button v-if="seller || line" class="rw-button rw-button-subtle" type="button" @click="seller = ''; line = ''">Limpiar filtros</button></div>
    <p v-if="seller || line" class="dr-caption">Desglose filtrado. Las tarjetas y las metas conservan el total del período completo.</p>
    <div class="cd-matrix"><table v-if="data.view.sellers.length"><caption>Ventas y cumplimiento por asesor · {{ data.view.month }}</caption><thead><tr><th scope="col">Asesor</th><th v-for="column in columns" :key="column.name" scope="col">{{ column.name }}<small v-if="excluded(column.name)">Fuera de cumplimiento</small></th><th scope="col">Ventas totales</th><th scope="col">Base de cumplimiento</th><th scope="col">Meta</th><th scope="col">Cumplimiento<small>{{ data.settings.sellerComplianceUsesTotalSales ? 'Ventas totales / meta' : 'Base de cumplimiento / meta' }}</small></th></tr></thead><tbody><tr v-for="row in rows" :key="row.name"><th scope="row"><button type="button" @click="$emit('select', row.name, '')">{{ row.name }}</button></th><td v-for="column in columns" :key="column.name"><button v-if="cells.has(key(row.name, column.name))" type="button" @click="$emit('select', row.name, column.name)">{{ amount(cells.get(key(row.name, column.name))?.salesTotal) }}<small v-if="!cells.get(key(row.name, column.name))?.salesTotal.complete">Parcial</small></button><span v-else>—</span></td><td>{{ amount(row.salesTotal) }}<small v-if="!row.salesTotal.complete">Subtotal parcial</small></td><td>{{ data.settings.sourceConfigurationIssue ? 'Revisar base' : amount(row.complianceBase) }}<small v-if="!data.settings.sourceConfigurationIssue && !row.complianceBase.complete">Subtotal parcial</small></td><td>{{ row.target === null ? 'Sin meta' : number(row.target) }}</td><td>{{ row.target === null ? 'Sin meta' : row.target === 0 ? 'No aplica' : row.compliance === null ? 'Pendiente de revisión' : percent(row.compliance) }}</td></tr></tbody></table><p v-else class="dr-empty">No hay movimientos disponibles para este mes.</p></div>
  </section>
</template>
