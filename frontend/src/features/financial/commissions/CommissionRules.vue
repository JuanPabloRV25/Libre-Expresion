<script setup lang="ts">
import { ref, watch } from 'vue'
import type { Advisor, Band, Settings } from './commissions'

const props = defineProps<{ initial: Settings; editable: boolean; busy: boolean }>()
const emit = defineEmits<{ save: [settings: Settings] }>()
const settings = ref<Settings>({ advisors: [] })
watch(() => props.initial, (value) => {
  settings.value = { advisors: value.advisors.map(advisor => ({
    ...advisor, aliases: [...advisor.aliases], bands: advisor.bands.map(band => ({ ...band })),
  })) }
}, { immediate: true })
function addAdvisor() { settings.value.advisors.push({ name: '', aliases: [], target: 0, chief: false, bands: [] }) }
function addBand(advisor: Advisor) {
  advisor.bands.push({ line: '', credit: false, minimum: 75, onTime: 0, early: 0, late: 0, final: 0 })
}
function copyAdvisor(advisor: Advisor) {
  settings.value.advisors.push({ name: '', aliases: [], target: 0, chief: false, bands: advisor.bands.map(band => ({ ...band })) })
}
function addCondition(advisor: Advisor, band: Band) {
  const next = { ...band, credit: !band.credit }
  if (!advisor.bands.some(row => row.line.trim().toUpperCase() === next.line.trim().toUpperCase()
    && row.minimum === next.minimum && row.credit === next.credit)) advisor.bands.push(next)
}
function setChief(advisor: Advisor, enabled: boolean) {
  settings.value.advisors.forEach(item => { item.chief = item === advisor && enabled })
}
const rateFields = ['onTime', 'early', 'late', 'final'] as const
const rateLabels = ['Al día', 'Primer tramo', 'Segundo tramo', 'Último tramo']
</script>

<template>
  <section class="commission-card" aria-labelledby="commission-rules-title">
    <h2 id="commission-rules-title">Metas y tablas de comisión</h2>
    <form class="commission-form" @submit.prevent="emit('save', settings)">
      <p v-if="!settings.advisors.length" class="commission-muted">
        {{ editable ? 'Registra la meta y la tabla de cada asesor del Excel. Identifica a Jefatura Comercial para liquidar sus ventas.' : 'Sin metas configuradas.' }}
      </p>
      <fieldset v-for="(advisor, index) in settings.advisors" :key="index" :disabled="!editable || busy" class="commission-rule">
        <div class="commission-form-grid">
          <label>Asesor <input v-model.trim="advisor.name" maxlength="160" required /></label>
          <label>Otros nombres en los Excel
            <input :value="advisor.aliases.join('; ')" placeholder="Separados por punto y coma"
              @change="advisor.aliases = ($event.target as HTMLInputElement).value.split(';').map(name => name.trim()).filter(Boolean)" />
          </label>
          <label>Meta del mes <input v-model.number="advisor.target" type="number" min="0" step="0.01" required /></label>
          <label class="commission-check"><input type="checkbox" :checked="advisor.chief" @change="setChief(advisor, ($event.target as HTMLInputElement).checked)" /> Jefatura Comercial</label>
        </div>
        <div v-if="advisor.bands.length" class="commission-table commission-rule-table">
          <table>
            <thead><tr><th>Línea</th><th>Condición</th><th>Banda desde</th><th v-for="label in rateLabels" :key="label">{{ label }} %</th><th v-if="editable">Acciones</th></tr></thead>
            <tbody>
              <tr v-for="(band, row) in advisor.bands" :key="row">
                <td><input v-model.trim="band.line" :aria-label="'Línea ' + (row + 1)" maxlength="120" required /></td>
                <td><select v-model="band.credit" :aria-label="'Condición ' + (row + 1)"><option :value="false">Contado</option><option :value="true">Crédito</option></select></td>
                <td><select v-model.number="band.minimum" :aria-label="'Banda ' + (row + 1)"><option :value="50">50 %</option><option :value="75">75 %</option></select></td>
                <td v-for="(key, position) in rateFields" :key="key">
                  <input v-model.number="band[key]" :aria-label="rateLabels[position] + ' de fila ' + (row + 1)" type="number" min="0" max="100" step="0.01" required />
                </td>
                <td v-if="editable">
                  <button class="commission-link" type="button" @click="addCondition(advisor, band)">Copiar condición</button>
                  <button class="commission-link" type="button" @click="advisor.bands.splice(row, 1)">Quitar</button>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
        <div v-if="editable" class="commission-actions">
          <button class="button secondary" type="button" @click="addBand(advisor)">Agregar tramo</button>
          <button class="button secondary" type="button" @click="copyAdvisor(advisor)">Copiar tabla a otro asesor</button>
          <button class="button secondary" type="button" @click="settings.advisors.splice(index, 1)">Quitar asesor de este mes</button>
        </div>
      </fieldset>
      <p v-if="settings.advisors.some(advisor => advisor.bands.length)" class="commission-muted">
        Contado 1–15, 16–30 y desde 31 días. Crédito 1–30, 31–60 y desde 61 días.
      </p>
      <div v-if="editable" class="commission-actions">
        <button class="button secondary" type="button" :disabled="busy" @click="addAdvisor">Agregar asesor a la tabla</button>
        <button class="button primary" type="submit" :disabled="busy || !settings.advisors.length">Guardar metas y tablas</button>
      </div>
    </form>
  </section>
</template>
