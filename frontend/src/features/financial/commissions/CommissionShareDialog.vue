<script setup lang="ts">
import { ref } from 'vue'
import { commissions, monthLabel, type CommissionRecipient } from './commissions'
import { displayAdvisor } from './commissionPresets'

const props = defineProps<{ month: string; version: string }>()
const dialog = ref<HTMLDialogElement>()
const recipients = ref<CommissionRecipient[]>([])
const selected = ref<string[]>([])
const confirmed = ref<CommissionRecipient[]>([])
const busy = ref(false)
const error = ref('')

async function open() {
  const month = props.month
  selected.value = []
  recipients.value = []
  confirmed.value = []
  busy.value = true
  error.value = ''
  dialog.value?.showModal()
  try {
    const options = await commissions.recipients(month)
    if (props.month === month) recipients.value = options
  } catch (cause) {
    error.value = cause instanceof Error ? cause.message : 'No se pudieron consultar los asesores.'
  } finally {
    busy.value = false
  }
}
async function submit() {
  if (!selected.value.length || busy.value) return
  busy.value = true
  error.value = ''
  try {
    confirmed.value = await commissions.deliver(props.month, props.version, selected.value)
  } catch (cause) {
    error.value = cause instanceof Error ? cause.message : 'No se pudo enviar el resultado.'
  } finally {
    busy.value = false
  }
}
defineExpose({ open })
</script>

<template>
  <dialog ref="dialog" class="commission-dialog" aria-labelledby="commission-share-title" @cancel="busy && $event.preventDefault()">
    <h2 id="commission-share-title">Enviar resultados a asesores</h2>
    <p class="commission-muted">{{ monthLabel(month) }}</p>
    <div v-if="confirmed.length" class="commission-form">
      <p class="commission-upload-success" role="status">Resultados enviados al portal de los asesores seleccionados.</p>
      <ul class="commission-file-list"><li v-for="recipient in confirmed" :key="recipient.userId">{{ displayAdvisor(recipient.advisor) }}</li></ul>
      <button type="button" class="button primary" @click="dialog?.close()">Cerrar</button>
    </div>
    <form v-else class="commission-form" @submit.prevent="submit">
      <p v-if="error" class="commission-error" role="alert">{{ error }}</p>
      <p v-else-if="busy && !recipients.length" role="status">Consultando asesores…</p>
      <p v-else-if="!recipients.length">No hay asesores de esta liquidación con una cuenta comercial vinculada.</p>
      <fieldset v-if="recipients.length" class="commission-recipient-list" :disabled="busy">
        <legend>Asesores disponibles</legend>
        <label v-for="recipient in recipients" :key="recipient.userId" class="commission-check">
          <input v-model="selected" type="checkbox" :value="recipient.userId" :disabled="recipient.delivered" />
          <span>{{ displayAdvisor(recipient.advisor) }} <small v-if="recipient.delivered">Enviado</small></span>
        </label>
      </fieldset>
      <div class="commission-actions">
        <button type="button" class="button secondary" :disabled="busy" @click="dialog?.close()">Cancelar</button>
        <button type="submit" class="button primary" :disabled="busy || !selected.length">Enviar resultados</button>
      </div>
    </form>
  </dialog>
</template>
