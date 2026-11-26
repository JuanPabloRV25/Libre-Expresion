<script setup lang="ts">
import { computed } from 'vue'
import type { QuoteBreakdown } from './quotationDashboardService'
import { dashboardNumber } from './dashboardPresentation'
const props = defineProps<{ rows: QuoteBreakdown[]; label: string; total?: number }>()
defineEmits<{ select: [name: string] }>()
const maximum = computed(() => Math.max(1, ...props.rows.map(r => r.count)))
</script>
<template><div class="dr-bars" :aria-label="label"><button v-for="row in rows.slice(0, 5)" :key="row.name" type="button" class="dr-bar-row" :aria-label="`Ver cotizaciones de ${row.name}`" :title="`${row.name}: ${row.count} cotizaciones${total ? ' de ' + total : ''}`" @click="$emit('select', row.name)"><span class="dr-bar-heading"><span>{{ row.name }}</span><strong>{{ dashboardNumber(row.count) }}<small v-if="total"> · {{ dashboardNumber(row.count / total * 100) }} %</small></strong></span><span class="dr-bar-track" aria-hidden="true"><span :style="{ width: `${row.count / maximum * 100}%`, left: '0%' }"></span></span></button><p v-if="!rows.length" class="dr-empty">Sin registros en este desglose.</p><p v-else-if="rows.length > 5" class="dr-caption">Cinco grupos con más cotizaciones · {{ rows.length }} grupos en total</p></div></template>
