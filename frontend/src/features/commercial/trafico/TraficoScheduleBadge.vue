<script setup lang="ts">
import type { TraficoScheduleTiming } from './traficoService'
defineProps<{ schedule?: TraficoScheduleTiming | null }>()
</script>

<template>
  <span class="trafico-signal" :data-state="schedule?.state || 'unknown'"><span class="trafico-signal-dot" aria-hidden="true" />{{ schedule?.message || 'Sin cálculo disponible' }}</span>
</template>
