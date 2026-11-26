<script setup lang="ts">
import { computed } from 'vue'
import { dashboardNumber } from './dashboardPresentation'
const props = defineProps<{ total: number; buckets: { code: string; name: string; orders: number }[]; colors: Record<string, string> }>()
defineEmits<{ select: [code: string]; all: [] }>()
const slices = computed(() => {
  let angle = -90
  return props.buckets.filter(b => b.orders > 0).map(bucket => {
    const start = angle; angle += bucket.orders / (props.total || 1) * 360
    const point = (radius: number, degrees: number) => { const rad = degrees * Math.PI / 180; return `${90 + radius * Math.cos(rad)},${90 + radius * Math.sin(rad)}` }
    const full = angle - start > 359.99, large = angle - start > 180 ? 1 : 0
    const d = full ? 'M90,12 A78,78 0 1 1 90,168 A78,78 0 1 1 90,12 M90,32 A58,58 0 1 0 90,148 A58,58 0 1 0 90,32'
      : `M${point(78, start)} A78,78 0 ${large} 1 ${point(78, angle)} L${point(58, angle)} A58,58 0 ${large} 0 ${point(58, start)} Z`
    return { ...bucket, d }
  })
})
</script>
<template>
  <div class="dr-donut dr-donut-interactive">
    <svg viewBox="0 0 180 180" role="group" aria-label="Estados de Tráfico; selecciona un segmento para consultar sus OP">
      <path v-for="slice in slices" :key="slice.code" :d="slice.d" :fill="colors[slice.code] ?? '#8c8580'" fill-rule="evenodd" role="button" tabindex="0" :aria-label="`Ver en el gráfico ${slice.name}: ${slice.orders} OP`" @click="$emit('select', slice.code)" @keydown.enter.prevent="$emit('select', slice.code)" @keydown.space.prevent="$emit('select', slice.code)"><title>{{ slice.name }} · {{ dashboardNumber(slice.orders) }} OP · clic para ver detalle</title></path>
    </svg>
    <button type="button" class="dr-donut-center" aria-label="Ver todas las OP de Tráfico" :disabled="!total" @click="$emit('all')"><strong>{{ dashboardNumber(total) }}</strong><span>OP en seguimiento</span><small>Ver detalle</small></button>
  </div>
</template>
