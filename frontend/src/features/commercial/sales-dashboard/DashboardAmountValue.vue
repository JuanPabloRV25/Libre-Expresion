<script setup lang="ts">
import type { DashboardAmount } from './dashboardService'
import { dashboardNumber } from './dashboardPresentation'
defineProps<{ amount: DashboardAmount }>()
</script>

<template>
  <strong class="sd-amount">{{ dashboardNumber(amount.value ?? (amount.knownSubtotal !== 0 || (amount.knownCount ?? 0) > 0 ? amount.knownSubtotal : null)) }}</strong>
  <small v-if="!amount.complete && amount.missingCount > 0" class="sd-incomplete">Subtotal parcial · {{ amount.missingCount }} {{ amount.missingCount === 1 ? 'dato pendiente de revisión' : 'datos pendientes de revisión' }}</small>
</template>
