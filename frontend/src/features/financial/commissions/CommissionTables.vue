<script setup lang="ts">
import { computed } from 'vue'
import type { Band } from './commissions'

const props = defineProps<{ bands: Band[]; editable?: boolean }>()

const rates = ['onTime', 'early', 'late', 'final'] as const
const moneyPercent = new Intl.NumberFormat('es-CO', { maximumFractionDigits: 2 })
const lines = computed(() => [...new Set(props.bands.map(band => band.line))])
const ordered = (line: string, credit: boolean) => props.bands.filter(band => band.line === line && band.credit === credit)
  .sort((first, second) => second.minimum - first.minimum)
const groups = computed(() => {
  const grouped = new Map<string, string[]>()
  for (const line of lines.value) {
    const rows = [false, true].map(credit => ordered(line, credit).map(band => [band.minimum, ...rates.map(rate => band[rate])]))
    const signature = props.editable ? line : JSON.stringify(rows)
    grouped.set(signature, [...(grouped.get(signature) ?? []), line])
  }
  return [...grouped.values()].map(items => ({ label: items.join(', '), line: items[0]! }))
})
const columns = (credit: boolean) => credit
  ? ['Comisión sobre venta', '1–30 días', '31–60 días', '61 días o más']
  : ['Comisión sobre venta', '1–15 días', '16–30 días', '31 días o más']
</script>

<template>
  <details v-for="(group, index) in groups" :key="group.label" class="commission-matrix" :open="index === 0 || editable">
    <summary>{{ group.label }}</summary>
    <template v-for="credit in [false, true]" :key="credit.toString()">
      <section v-if="ordered(group.line, credit).length" class="commission-matrix-body">
        <h4>{{ credit ? 'Clientes a crédito' : 'Clientes de contado' }}</h4>
        <div class="commission-table">
          <table>
            <thead><tr><th scope="col">Cumplimiento de la meta</th>
              <th v-for="heading in columns(credit)" :key="heading" scope="col">{{ heading }}</th>
            </tr></thead>
            <tbody><tr v-for="band in ordered(group.line, credit)" :key="band.minimum">
              <th scope="row">{{ band.minimum === 75 ? '75 % – 100 %' : '50 % – 74,9 %' }}</th>
              <td v-for="(rate, position) in rates" :key="rate">
                <input v-if="editable" v-model.number="band[rate]" type="number" min="0" max="100" step="0.01" required
                  :aria-label="group.label + ' · ' + (credit ? 'Crédito' : 'Contado') + ' · ' + band.minimum + ' % · ' + columns(credit)[position]" />
                <template v-else>{{ moneyPercent.format(band[rate]) }} %</template>
              </td>
            </tr></tbody>
          </table>
        </div>
      </section>
    </template>
  </details>
</template>
