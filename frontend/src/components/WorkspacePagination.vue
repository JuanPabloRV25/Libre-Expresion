<script setup lang="ts">
import { computed } from 'vue'
import { ChevronLeft, ChevronRight } from '@lucide/vue'
import './workspace-pagination.css'
const props = withDefaults(defineProps<{ modelValue: number; total: number; label?: string; pageSize?: number; disabled?: boolean }>(), { pageSize: 5, disabled: false })
const emit = defineEmits<{ 'update:modelValue': [value: number] }>()
const pages = computed(() => Math.max(1, Math.ceil(props.total / props.pageSize)))
const range = computed(() => props.total ? `${(props.modelValue - 1) * props.pageSize + 1}–${Math.min(props.modelValue * props.pageSize, props.total)} de ${props.total}` : '0 registros')
function go(value: number) { if (!props.disabled) emit('update:modelValue', Number.isFinite(value) ? Math.max(1, Math.min(pages.value, Math.floor(value))) : 1) }
</script>
<template>
  <nav class="rw-pagination" :aria-label="label || 'Páginas del reporte'">
    <span class="rw-range" aria-live="polite">{{ range }}<small>{{ pageSize }} filas por página</small></span>
    <div class="rw-page-controls">
      <button type="button" class="rw-page-direction" :disabled="disabled || modelValue <= 1" aria-label="Página anterior" @click="go(modelValue - 1)"><ChevronLeft :size="17" aria-hidden="true" /><span>Anterior</span></button>
      <label class="rw-page-selector"><span>Página</span><input :value="modelValue" type="number" min="1" :max="pages" :disabled="disabled" aria-label="Ir a la página" @change="go(Number(($event.target as HTMLInputElement).value) || 1)" /><span>de {{ pages }}</span></label>
      <button type="button" class="rw-page-direction" :disabled="disabled || modelValue >= pages" aria-label="Página siguiente" @click="go(modelValue + 1)"><span>Siguiente</span><ChevronRight :size="17" aria-hidden="true" /></button>
    </div>
  </nav>
</template>
