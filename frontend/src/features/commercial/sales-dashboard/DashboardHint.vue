<script setup lang="ts">
import { ref, useId } from 'vue'
import { Info } from '@lucide/vue'
defineProps<{ label: string; text: string }>()
const open = ref(false)
const id = useId()
</script>
<template><span class="qd-hint" @mouseenter="open = true" @mouseleave="open = false"><button type="button" class="qd-hint-button" :aria-label="label" :aria-expanded="open" :aria-describedby="open ? id : undefined" @focus="open = true" @blur="open = false" @click="open = true" @keydown.esc="open = false"><Info :size="17" /></button><span v-if="open" :id="id" class="qd-hint-content" role="tooltip">{{ text }}</span></span></template>
