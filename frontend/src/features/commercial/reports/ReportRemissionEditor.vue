<script setup lang="ts">
import { nextTick, onMounted, onUnmounted, ref } from 'vue'
import { Plus, X } from '@lucide/vue'
import { finalFields, type RowDraft } from './preparedReport'
import { reportService } from './reportService'
import NumericInput from '../../../components/NumericInput.vue'
import type { SalesReport } from './types'

const props = defineProps<{ report: SalesReport }>()
const emit = defineEmits<{ close: []; saved: [report: SalesReport]; dirty: [value: boolean]; working: [value: boolean] }>()
const dialog = ref<HTMLDialogElement | null>(null), form = ref<HTMLFormElement | null>(null)
const draft = ref<RowDraft>({ op: '', factura: '', number: '', date: '', client: '', term: '', amount: null, detail: '', line: '', seller: '' })
const working = ref(false), error = ref('')

function changed() { error.value = ''; emit('dirty', true) }
async function save() {
  if (working.value || !form.value?.reportValidity()) return
  const missing = finalFields.find(({ key }) => key === 'amount'
    ? draft.value.amount === null || !Number.isFinite(draft.value.amount)
    : !draft.value[key].trim())
  if (missing) {
    error.value = `Completa ${missing.label}. Todos los campos son obligatorios.`
    dialog.value?.querySelector<HTMLElement>(`#rw-remission-${missing.key}`)?.focus()
    return
  }
  working.value = true; emit('working', true); error.value = ''
  try {
    const saved = await reportService.addRemission(props.report, { ...draft.value })
    emit('dirty', false); emit('saved', saved)
  } catch (e) {
    error.value = e instanceof Error ? e.message : 'No fue posible agregar la remisión. Los datos siguen aquí.'
  } finally { working.value = false; emit('working', false) }
}
function close() { if (!working.value) { emit('dirty', false); emit('close') } }
onMounted(async () => { await nextTick(); dialog.value?.showModal(); dialog.value?.querySelector<HTMLInputElement>('input')?.focus() })
onUnmounted(() => dialog.value?.close())
</script>

<template>
  <Teleport to="body">
    <dialog ref="dialog" class="rw-row-dialog" aria-labelledby="rw-remission-title" aria-describedby="rw-remission-help" @cancel.prevent="close">
      <header class="rw-editor-heading">
        <div><p>VENTAS MES</p><h2 id="rw-remission-title">Agregar remisión</h2></div>
        <button class="rw-icon-button" type="button" aria-label="Cancelar y cerrar remisión" :disabled="working" @click="close"><X :size="21" /></button>
      </header>
      <form id="rw-remission-form" ref="form" class="rw-editor-body" @submit.prevent="save">
        <p v-if="error" class="rw-error" role="alert">{{ error }}</p>
        <p id="rw-remission-help" class="rw-editor-note">Completa todos los campos de la tabla. Al guardar, la remisión se agrega al informe y se incluye en el total.</p>
        <div class="rw-edit-fields">
          <div v-for="field in finalFields" :key="field.key" class="rw-edit-field" :class="{ wide: field.key === 'detail' || field.key === 'op' }">
            <label :for="`rw-remission-${field.key}`">{{ field.label }}</label>
            <textarea v-if="field.key === 'detail'" :id="`rw-remission-${field.key}`" v-model="draft.detail" rows="5" maxlength="32767" required :disabled="working" @input="changed" />
            <NumericInput v-else-if="field.key === 'amount'" :id="`rw-remission-${field.key}`" v-model="draft.amount" :max-fraction-digits="2" step="0.01" required :disabled="working" @input="changed" />
            <input v-else :id="`rw-remission-${field.key}`" v-model="draft[field.key]" :type="field.key === 'date' ? 'date' : 'text'" :max="field.key === 'date' ? '9999-12-31' : undefined" maxlength="32767" required :disabled="working" @input="changed" />
          </div>
        </div>
      </form>
      <footer class="rw-editor-footer">
        <button type="button" class="rw-button rw-button-subtle" :disabled="working" @click="close">Cancelar</button>
        <button type="submit" form="rw-remission-form" class="rw-button rw-button-primary" :disabled="working"><Plus :size="17" />{{ working ? 'Guardando…' : 'Agregar remisión' }}</button>
      </footer>
    </dialog>
  </Teleport>
</template>
