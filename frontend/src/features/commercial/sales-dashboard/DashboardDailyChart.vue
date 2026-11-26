<script setup lang="ts">
import { computed } from 'vue'
import type { DashboardDay } from './dashboardService'
import { dashboardNumber } from './dashboardPresentation'
defineEmits<{ select: [day: string] }>()
const props = defineProps<{ days: DashboardDay[]; month: string }>()
const maximum = computed(() => Math.max(0, ...props.days.map(day => Math.abs(day.amount.value ?? 0))))
const signed = computed(() => props.days.some(day => (day.amount.value ?? 0) < 0))
const zero = computed(() => signed.value ? 87 : 153)
const range = computed(() => signed.value ? 65 : 130)
const calendarDays = computed(() => new Date(Date.UTC(Number(props.month.slice(0, 4)), Number(props.month.slice(5, 7)), 0)).getUTCDate())
const y = (value: number) => zero.value - (maximum.value ? value / maximum.value * range.value : 0)
</script>
<template>
  <figure class="dr-daily">
    <svg v-if="days.length" viewBox="0 0 720 188" role="group" aria-label="Facturación neta registrada por día del mes; selecciona un día para ver documentos">
      <text x="0" y="17" class="dr-axis">{{ dashboardNumber(maximum) }}</text>
      <line x1="86" :y1="zero - range" x2="710" :y2="zero - range" class="dr-gridline" />
      <line x1="86" :y1="zero" x2="710" :y2="zero" class="dr-zero-line" /><text x="76" :y="zero + 4" text-anchor="end" class="dr-axis">0</text>
      <g v-for="day in days" :key="day.date" class="dr-daily-day" role="button" tabindex="0" :aria-label="`Ver documentos del ${day.date}`" @click="$emit('select', day.date)" @keydown.enter.prevent="$emit('select', day.date)" @keydown.space.prevent="$emit('select', day.date)">
        <rect v-if="day.amount.value !== null" :x="90 + (Number(day.date.slice(8)) - 1) / calendarDays * 610" :y="Math.min(zero, y(day.amount.value))" :width="Math.max(5, 610 / calendarDays - 5)" :height="Math.max(1, Math.abs(y(day.amount.value) - zero))" rx="3" :class="{ 'dr-daily-negative': day.amount.value < 0 }"><title>{{ day.date.split('-').reverse().join('/') }} · {{ dashboardNumber(day.amount.value) }}</title></rect>
        <text v-else :x="95 + (Number(day.date.slice(8)) - 1) / calendarDays * 610" :y="zero - 6" class="dr-axis">?</text>
      </g>
      <text v-for="tick in [1, 10, 20, calendarDays]" :key="tick" :x="90 + (tick - 1) / calendarDays * 610" y="181" class="dr-axis">{{ tick }}</text>
      <text v-if="signed" x="0" y="155" class="dr-axis">−{{ dashboardNumber(maximum) }}</text>
    </svg>
    <p v-else class="dr-empty">No hay facturación final registrada en este mes.</p>
    <figcaption>Haz clic en una barra para ver sus documentos. Importes netos en COP · días del mes. Los días sin registros no aportan barras; «?» indica un importe sin determinar.</figcaption>
  </figure>
</template>
