<script setup lang="ts">
import { computed, ref } from 'vue'
import { dashboardNumber, dashboardPercent } from './dashboardPresentation'
const props = defineProps<{ days: { date: string; count: number }[]; month: string }>()
defineEmits<{ select: [date: string] }>()
const active = ref<string | null>(null)
const count = computed(() => new Date(Date.UTC(Number(props.month.slice(0, 4)), Number(props.month.slice(5, 7)), 0)).getUTCDate())
const maximum = computed(() => Math.max(4, Math.ceil(Math.max(0, ...props.days.map(d => d.count)) / 4) * 4))
const values = computed(() => Array.from({ length: count.value }, (_, index) => { const date = `${props.month}-${String(index + 1).padStart(2, '0')}`; return { date, count: props.days.find(d => d.date === date)?.count ?? 0, index } }))
const total = computed(() => props.days.reduce((sum, day) => sum + day.count, 0))
const selected = computed(() => values.value.find(d => d.date === active.value))
const label = (date: string) => new Date(`${date}T12:00:00Z`).toLocaleDateString('es-CO', { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC' })
</script>
<template>
  <div class="qd-daily" role="group" :aria-label="`Cotizaciones registradas por día en ${month}`">
    <div class="qd-daily-plot" @mouseleave="active = null">
      <div v-if="selected" class="qd-daily-tooltip" role="tooltip" :style="{ left: `clamp(96px, ${6 + (selected.index + .5) / count * 92}%, calc(100% - 96px))` }"><span>{{ label(selected.date) }}</span><strong>{{ dashboardNumber(selected.count) }} {{ selected.count === 1 ? 'cotización' : 'cotizaciones' }}</strong><small>{{ dashboardPercent(total ? selected.count / total : 0) }} del mes · {{ dashboardNumber(total) }} en total</small></div>
      <svg viewBox="0 0 850 220">
        <g v-for="step in [0, 1, 2, 3, 4]" :key="step"><line x1="35" x2="840" :y1="165 - step * 36" :y2="165 - step * 36" stroke="#e9e5e0" /><text x="27" :y="169 - step * 36" text-anchor="end">{{ Math.ceil(maximum * step / 4) }}</text></g>
        <g v-for="day in values" :key="day.date" role="button" tabindex="0" :aria-label="`${label(day.date)}: ${day.count} cotizaciones. Ver detalle`" @mouseenter="active = day.date" @focus="active = day.date" @blur="active = null" @click="$emit('select', day.date)" @keydown.enter.prevent="$emit('select', day.date)" @keydown.space.prevent="$emit('select', day.date)">
          <rect :x="40 + day.index * 795 / count" y="20" :width="795 / count" height="150" fill="transparent" class="qd-day-target" /><rect :x="43 + day.index * 795 / count" :y="165 - day.count / maximum * 144" :width="Math.max(5, 795 / count - 6)" :height="day.count / maximum * 144" rx="3" :fill="active === day.date ? '#b65022' : '#ec814d'" class="qd-day-bar" /><text v-if="day.index % 5 === 0 || day.index === count - 1" :x="47 + day.index * 795 / count" y="189" text-anchor="middle">{{ day.index + 1 }}</text>
        </g>
        <text x="35" y="215">Día del mes</text><text x="840" y="215" text-anchor="end">Cotizaciones registradas</text>
      </svg>
    </div>
  </div>
</template>
