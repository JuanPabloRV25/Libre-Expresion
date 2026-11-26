<script setup lang="ts">
import { ref } from 'vue'
import RmfcSidePanel from '../rmfc/RmfcSidePanel.vue'
import type { DashboardRead } from './dashboardService'
import { dashboardService } from './dashboardService'
import { dashboardMonthLabel, validateDashboardDraft, type DashboardDraft } from './dashboardPresentation'
const props = defineProps<{ month: string; data: DashboardRead }>()
const emit = defineEmits<{ close: []; saved: [] }>()
const targets = new Map(props.data.settings.sellerTargets.map(t => [t.seller, t.target]))
for (const row of props.data.view.sellers) if (!targets.has(row.name)) targets.set(row.name, null)
const draft = ref<DashboardDraft>({ version: props.data.settings.version, monthlyIds: [...props.data.settings.monthlyIds],
  sellerComplianceUsesTotalSales: props.data.settings.sellerComplianceUsesTotalSales ?? false,
  target: props.data.settings.target, sellerTargets: [...targets].map(([seller, target]) => ({ seller, target })), excludedLines: [...props.data.settings.excludedLines] })
const saving = ref(false), error = ref(''), newSeller = ref('')
const lines = [...new Set([...props.data.view.lines.map(l => l.name), ...draft.value.excludedLines])]
function amount(event: Event) { const value = (event.target as HTMLInputElement).value; return value === '' ? null : Number(value) }
const included = (name: string) => !draft.value.excludedLines.some(n => n.toLocaleUpperCase() === name.toLocaleUpperCase())
function toggle(name: string, selected: boolean) { draft.value.excludedLines = draft.value.excludedLines.filter(n => n.toLocaleUpperCase() !== name.toLocaleUpperCase()); if (!selected) draft.value.excludedLines.push(name) }
function addSeller() {
  const name = newSeller.value.trim()
  if (!name || name.length > 200 || draft.value.sellerTargets.some(s => s.seller.toLocaleUpperCase() === name.toLocaleUpperCase())) return
  draft.value.sellerTargets.push({ seller: name, target: null }); newSeller.value = ''
}
async function save() {
  if (saving.value) return
  error.value = validateDashboardDraft(draft.value) ?? ''
  if (error.value) return
  saving.value = true
  try { await dashboardService.save(props.month, draft.value); emit('saved') }
  catch (cause) { error.value = cause instanceof Error ? cause.message : String(cause) }
  finally { saving.value = false }
}
</script>
<template>
  <RmfcSidePanel title="Metas y base de cumplimiento" wide @close="!saving && emit('close')">
    <form class="sd-panel cd-settings" @submit.prevent="save">
      <p>{{ dashboardMonthLabel(month) }}. Las metas y exclusiones se guardan para este período.</p>
      <p v-if="data.settings.sourceConfigurationIssue" class="cd-quality">{{ data.settings.sourceConfigurationIssue }} Revisa la selección de líneas. Al guardar confirmas la base de cumplimiento del período.</p>
      <p v-if="error" class="rw-error" role="alert">{{ error }}</p>
      <label>Meta general (COP)<input type="number" min="0" step="0.01" :value="draft.target ?? ''" :disabled="saving" @input="draft.target = amount($event)" /></label>
      <fieldset :disabled="saving"><legend>Líneas que participan en cumplimiento</legend>
        <label v-for="name in lines" :key="name" class="cd-checkbox"><input type="checkbox" :checked="included(name)" @change="toggle(name, ($event.target as HTMLInputElement).checked)" />{{ name }}</label>
        <p>Las líneas nuevas participan por defecto. Puedes cambiar la selección; los nombres provienen de los informes.</p>
      </fieldset>
      <fieldset :disabled="saving"><legend>Metas por asesor (COP)</legend><label v-for="item in draft.sellerTargets" :key="item.seller">{{ item.seller }}<input type="number" min="0" step="0.01" :value="item.target ?? ''" @input="item.target = amount($event)" /></label></fieldset>
      <label>Base de las metas por asesor<select v-model="draft.sellerComplianceUsesTotalSales" :disabled="saving"><option :value="true">Ventas totales del asesor</option><option :value="false">Líneas incluidas en cumplimiento</option></select></label>
      <div class="cd-actions"><label>Agregar asesor<input v-model="newSeller" type="text" maxlength="200" :disabled="saving" /></label><button class="rw-button rw-button-outlined" type="button" :disabled="saving || !newSeller.trim()" @click="addSeller">Agregar</button></div>
      <p>Una meta vacía queda sin definir. Cero se conserva como valor registrado y no produce un porcentaje de cumplimiento.</p>
      <div class="cd-actions"><button type="submit" class="rw-button rw-button-primary" :disabled="saving">{{ saving ? 'Guardando…' : 'Guardar metas y cumplimiento' }}</button><button type="button" class="rw-button rw-button-outlined" :disabled="saving" @click="emit('close')">Cancelar</button></div>
    </form>
  </RmfcSidePanel>
</template>
