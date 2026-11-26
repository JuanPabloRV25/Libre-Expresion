<script setup lang="ts">
import { computed } from 'vue'
import type { DashboardBreakdown } from './dashboardService'
import { dashboardNumber } from './dashboardPresentation'
const props = defineProps<{ rows: DashboardBreakdown[]; label: string }>()
defineEmits<{ select: [row: DashboardBreakdown] }>()
const shown = (row: DashboardBreakdown) => row.salesTotal.value ?? (row.salesTotal.knownSubtotal !== 0 ? row.salesTotal.knownSubtotal : null)
const sorted = computed(() => [...props.rows].sort((a, b) => Math.abs(shown(b) ?? 0) - Math.abs(shown(a) ?? 0)))
const maximum = computed(() => Math.max(0, ...props.rows.map(row => Math.abs(shown(row) ?? 0))))
const signed = computed(() => props.rows.some(row => (shown(row) ?? 0) < 0))
function bar(value: number | null) {
  const width = value === null || !maximum.value ? 0 : Math.abs(value) / maximum.value * (signed.value ? 50 : 100)
  return { width: `${width}%`, left: `${signed.value ? (value !== null && value < 0 ? 50 - width : 50) : 0}%` }
}
</script>
<template>
  <div class="dr-bars" :aria-label="label"><p class="dr-chart-instruction">Haz clic en una barra para ver sus documentos.</p>
    <button v-for="row in sorted.slice(0, 5)" :key="row.name" class="dr-bar-row" type="button" :aria-label="`Ver ventas de ${row.name}`" @click="$emit('select', row)">
      <span class="dr-bar-heading"><span>{{ row.name || 'Sin asignar' }}</span><strong>{{ dashboardNumber(shown(row)) }}</strong></span>
      <span class="dr-bar-track" :class="{ 'dr-signed': signed }" aria-hidden="true"><span :class="{ 'dr-negative-bar': (shown(row) ?? 0) < 0 }" :style="bar(shown(row))"></span></span>
      <small v-if="!row.salesTotal.complete">Subtotal parcial · {{ row.salesTotal.missingCount }} sin determinar</small>
    </button>
    <p v-if="!rows.length" class="dr-empty">Sin movimientos disponibles para este mes.</p>
    <p v-if="rows.length > 5" class="dr-caption">Los cinco importes de mayor magnitud · {{ rows.length }} {{ label.toLowerCase() }} en total</p>
  </div>
</template>
