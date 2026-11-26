<script setup lang="ts">
import { computed, ref, useTemplateRef } from 'vue'
import { cartera, errorText, type Advisor, type AdvisorChange } from './cartera'

const emit = defineEmits<{ changed: [] }>()
const panel = useTemplateRef('panel')
const advisors = ref<Advisor[]>([])
const showDisabled = ref(false)
const selectedId = ref<string>()
const change = ref<AdvisorChange>()
const busy = ref(false)
const error = ref('')
const groups = computed(() => {
  const active = { id: 'activos', label: 'Activos', rows: advisors.value.filter(item => item.isActive) }
  if (!showDisabled.value) return [active]
  const disabled = { id: 'deshabilitados', label: 'Deshabilitados', rows: advisors.value.filter(item => !item.isActive) }
  return [active, disabled].filter(group => group.rows.length)
})

async function load(save = false) {
  busy.value = true
  error.value = ''
  try {
    if (save && change.value) {
      await cartera.saveAdvisor(change.value, selectedId.value)
      change.value = undefined
      emit('changed')
    }
    advisors.value = await cartera.advisors(showDisabled.value)
  } catch (reason) { error.value = errorText(reason) }
  finally { busy.value = false }
}

function open() {
  showDisabled.value = false
  change.value = undefined
  advisors.value = []
  panel.value?.showModal()
  void load()
}

function edit(advisor?: Advisor) {
  selectedId.value = advisor?.id
  change.value = { name: advisor?.name ?? '', managerCode: advisor?.managerCode ?? '',
    isActive: advisor?.isActive ?? true, version: advisor?.version ?? null }
}

defineExpose({ open })
</script>

<template>
  <dialog ref="panel" class="cartera-panel" aria-labelledby="cartera-advisors-title">
    <header class="cartera-bar">
      <h2 id="cartera-advisors-title">Asesores</h2>
      <button type="button" class="button secondary" @click="panel?.close()">Cerrar</button>
    </header>
    <p v-if="error" class="cartera-error" role="alert">{{ error }}</p>
    <form v-if="change" class="cartera-form" @submit.prevent="load(true)">
      <label>Nombre<input v-model="change.name" required maxlength="160" /></label>
      <label>Código de Manager<input v-model="change.managerCode" maxlength="32" /></label>
      <label class="cartera-check cartera-active-check">
        <span>Activo</span>
        <input v-model="change.isActive" type="checkbox" />
      </label>
      <div class="cartera-bar">
        <button type="submit" class="button primary" :disabled="busy">Guardar</button>
        <button type="button" class="button secondary" :disabled="busy" @click="change = undefined">Cancelar</button>
      </div>
    </form>
    <template v-else>
      <div class="cartera-bar">
        <label class="cartera-check"><input v-model="showDisabled" type="checkbox" :disabled="busy" @change="load()" /> Mostrar deshabilitados</label>
        <button type="button" class="button secondary" :disabled="busy" @click="edit()">Nuevo asesor</button>
      </div>
      <section v-for="group in groups" :key="group.id" class="cartera-advisor-group"
        :class="{ 'cartera-advisor-group-disabled': group.id === 'deshabilitados' }"
        :aria-labelledby="showDisabled ? 'cartera-asesores-' + group.id : undefined">
        <h3 v-if="showDisabled" :id="'cartera-asesores-' + group.id">{{ group.label }}</h3>
        <ul class="cartera-advisor-list">
          <li v-for="advisor in group.rows" :key="advisor.id">
            <span><strong>{{ advisor.name }}</strong><small v-if="advisor.managerCode">{{ advisor.managerCode }}</small></span>
            <button type="button" class="button secondary" :disabled="busy" @click="edit(advisor)">Editar</button>
          </li>
        </ul>
      </section>
    </template>
  </dialog>
</template>
