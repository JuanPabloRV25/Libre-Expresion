<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import type { Advisor, Band, Settings } from './commissions'
import { advisorKey, commissionPresets, displayAdvisor, sourceAdvisorKey } from './commissionPresets'
import CommissionTables from './CommissionTables.vue'

const props = defineProps<{ initial: Settings; suggestions: string[]; editable: boolean; busy: boolean }>()
const emit = defineEmits<{ save: [settings: Settings]; dirty: [] }>()

type Draft = Omit<Advisor, 'target'> & { target: number | null }
const advisors = ref<Draft[]>([])
const selected = ref(0)
const editing = ref(false)
const addDialog = ref<HTMLDialogElement>()
const newAdvisor = ref('')
const newTemplate = ref('')
const addError = ref('')
const line = ref('')
const condition = ref(false)
const minimum = ref(75)
const lineError = ref('')
const current = computed(() => advisors.value[selected.value])
const hasTargets = computed(() => advisors.value.some(advisor => typeof advisor.target === 'number'))
const currency = new Intl.NumberFormat('es-CO', { style: 'currency', currency: 'COP', maximumFractionDigits: 2 })

function copyBands(bands: Band[]) { return bands.map(band => ({ ...band })) }
function copy(advisor: Advisor): Draft { return { ...advisor, aliases: [...advisor.aliases], bands: copyBands(advisor.bands) } }

watch(() => props.initial, (settings) => {
  const previousName = current.value?.name
  const saved = settings.advisors.map(copy)
  const matched = new Set<Draft>()
  const presets = commissionPresets.map((preset): Draft | null => {
    const names = new Set([preset.name, ...preset.aliases].map(advisorKey))
    const candidates = saved.filter(advisor => [advisor.name, ...advisor.aliases].some(name => names.has(advisorKey(name))))
    const existing = candidates.length === 1 ? candidates[0] : undefined
    if (!existing) return props.editable && !candidates.length ? { ...copy(preset), target: null } : null
    matched.add(existing)
    if (props.editable) {
      const present = new Set([existing.name, ...existing.aliases].map(sourceAdvisorKey))
      existing.aliases = [...existing.aliases, ...[preset.name, ...preset.aliases].filter(alias => !present.has(sourceAdvisorKey(alias)))].slice(0, 25)
    }
    return existing
  }).filter((advisor): advisor is Draft => advisor !== null)
  advisors.value = [...presets, ...saved.filter(advisor => !matched.has(advisor))]
  selected.value = Math.max(0, advisors.value.findIndex(advisor => advisor.name === previousName))
  editing.value = false
}, { immediate: true })
watch(() => props.editable, value => { if (!value) editing.value = false })

const available = computed(() => {
  const used = new Set(advisors.value.flatMap(advisor => [advisor.name, ...advisor.aliases]).map(advisorKey))
  return props.suggestions.filter(name => !used.has(advisorKey(name)))
})

function select(index: number) {
  selected.value = index
  editing.value = false
  lineError.value = ''
}
function openAdd() {
  newAdvisor.value = ''
  newTemplate.value = ''
  addError.value = ''
  addDialog.value?.showModal()
}
function add() {
  const name = newAdvisor.value.trim()
  if (!name || advisors.value.some(advisor => [advisor.name, ...advisor.aliases].some(alias => advisorKey(alias) === advisorKey(name)))) {
    addError.value = 'Elige un nombre que aún no esté en esta liquidación.'
    return
  }
  const template = commissionPresets.find(preset => preset.name === newTemplate.value)
  advisors.value.push({ name, aliases: [], target: null, chief: false, bands: copyBands(template?.bands ?? []) })
  select(advisors.value.length - 1)
  editing.value = !template
  emit('dirty')
  addDialog.value?.close()
}
function addLine(advisor: Draft) {
  const name = line.value.trim()
  if (!name || advisor.bands.some(band => advisorKey(band.line) === advisorKey(name) &&
    band.credit === condition.value && band.minimum === minimum.value)) {
    lineError.value = 'Indica una línea y una condición que aún no estén configuradas.'
    return
  }
  advisor.bands.push({ line: name, credit: condition.value, minimum: minimum.value, onTime: 0, early: 0, late: 0, final: 0 })
  line.value = ''
  lineError.value = ''
  emit('dirty')
}
function setChief(advisor: Draft, value: boolean) {
  for (const item of advisors.value) item.chief = item === advisor && value
  emit('dirty')
}
function save() {
  const selected = advisors.value.flatMap((advisor): Advisor[] =>
    typeof advisor.target === 'number' ? [{ ...advisor, target: advisor.target }] : [])
  if (selected.length) emit('save', { advisors: selected })
}
</script>

<template>
  <div class="commission-rules-workspace">
    <section class="commission-card" aria-labelledby="commission-advisors-title">
      <h2 id="commission-advisors-title">Asesores</h2>
      <div class="commission-advisor-list">
        <button v-for="(advisor, index) in advisors" :key="advisor.name" class="commission-advisor" type="button"
          :aria-pressed="index === selected" @click="select(index)">
          <strong>{{ displayAdvisor(advisor.name) }}</strong>
          <small>{{ typeof advisor.target === 'number' ? currency.format(advisor.target) : 'Meta pendiente' }}</small>
        </button>
      </div>
      <button v-if="editable" class="commission-link" type="button" :disabled="busy" @click="openAdd">+ Agregar asesor</button>
    </section>

    <form v-if="current" class="commission-form" @submit.prevent="save" @input="emit('dirty')">
      <section class="commission-card commission-form">
        <div class="commission-card-heading">
          <h2>{{ displayAdvisor(current.name) }}</h2>
          <button v-if="editable" class="button secondary" type="button" :disabled="busy" @click="editing = !editing">
            {{ editing ? 'Listo' : 'Editar comisión' }}
          </button>
        </div>
        <label class="commission-target">Meta del mes en COP
          <input v-model.number="current.target" :disabled="busy" :readonly="!editable" type="number" min="0" step=".01" />
        </label>
        <div v-if="editing" class="commission-form-grid">
          <label>Otros nombres en los Excel
            <input :value="current.aliases.join('; ')" placeholder="Separados por punto y coma"
              @change="current.aliases = ($event.target as HTMLInputElement).value.split(';').map(name => name.trim()).filter(Boolean)" />
          </label>
          <label class="commission-check"><input type="checkbox" :checked="current.chief"
            @change="setChief(current, ($event.target as HTMLInputElement).checked)" /> Jefatura Comercial</label>
        </div>
        <CommissionTables :bands="current.bands" :editable="editing && editable" />
        <div v-if="editing" class="commission-inline">
          <label>Línea <input v-model="line" maxlength="120" /></label>
          <label>Condición <select v-model="condition"><option :value="false">Contado</option><option :value="true">Crédito</option></select></label>
          <label>Cumplimiento <select v-model="minimum"><option :value="50">Desde 50 %</option><option :value="75">Desde 75 %</option></select></label>
          <button class="button secondary" type="button" @click="addLine(current)">Agregar regla</button>
        </div>
        <p v-if="editing && lineError" class="commission-error" role="alert">{{ lineError }}</p>
      </section>
      <div v-if="editable" class="commission-actions">
        <button class="button secondary" type="submit" :disabled="busy || !hasTargets">Guardar metas y tablas</button>
      </div>
    </form>
    <p v-else class="commission-muted">Sin metas configuradas.</p>

    <dialog ref="addDialog" class="commission-dialog" aria-labelledby="commission-add-title">
      <form class="commission-form" @submit.prevent="add">
        <h2 id="commission-add-title">Agregar asesor</h2>
        <label>Nombre del asesor <input v-model.trim="newAdvisor" list="commission-advisor-options" required maxlength="160" /></label>
        <datalist id="commission-advisor-options"><option v-for="name in available" :key="name" :value="name" /></datalist>
        <label>Tabla de comisión
          <select v-model="newTemplate"><option value="">Configurar porcentajes</option>
            <option v-for="preset in commissionPresets" :key="preset.name">{{ preset.name }}</option>
          </select>
        </label>
        <p v-if="addError" class="commission-error" role="alert">{{ addError }}</p>
        <div class="commission-actions">
          <button class="button secondary" type="button" @click="addDialog?.close()">Cancelar</button>
          <button class="button primary" type="submit">Agregar asesor</button>
        </div>
      </form>
    </dialog>
  </div>
</template>
