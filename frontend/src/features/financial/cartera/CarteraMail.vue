<script setup lang="ts">
import { computed, ref, shallowRef, useTemplateRef } from 'vue'
import { activity, type MailEntry, type MailTarget, type PreparedEmail } from './activity'
import { errorText, money, saveFile } from './cartera'

const props = defineProps<{ cutId: string; canExport: boolean }>()
const emit = defineEmits<{ finished: [result: MailEntry] }>()
const panel = useTemplateRef('panel')
const prepared = shallowRef<PreparedEmail>()
const result = shallowRef<MailEntry>()
const target = shallowRef<MailTarget>({})
const to = ref('')
const additionalTo = ref<string[]>([])
const recipientSearch = ref('')
const copy = ref('')
const copies = ref<string[]>([])
const subject = ref('')
const body = ref('')
const pdf = shallowRef<File>()
const busy = ref(false)
const error = ref('')
const savedMatches = computed(() => {
  const selected = new Set([to.value, ...additionalTo.value].map(address => address.toLowerCase()))
  const query = recipientSearch.value.toLowerCase()
  return (prepared.value?.savedRecipients ?? [])
    .filter(address => address.toLowerCase().includes(query) && !selected.has(address.toLowerCase()))
})

async function open(selection: MailTarget) {
  target.value = selection
  prepared.value = undefined
  result.value = undefined
  to.value = ''
  additionalTo.value = []
  recipientSearch.value = ''
  copy.value = ''
  copies.value = []
  pdf.value = undefined
  error.value = ''
  busy.value = true
  panel.value?.showModal()
  try {
    const message = await activity.preview(props.cutId, selection)
    prepared.value = message
    subject.value = message.subject
    body.value = message.body
  } catch (failure) { error.value = errorText(failure) }
  finally { busy.value = false }
}

function selectRecipient(address: string) {
  if (!to.value) {
    to.value = address
    return
  }
  const empty = additionalTo.value.indexOf('')
  if (empty >= 0) additionalTo.value[empty] = address
  else additionalTo.value.push(address)
}

async function send() {
  if (!prepared.value || busy.value || result.value) return
  busy.value = true
  error.value = ''
  try {
    result.value = await activity.send(props.cutId, { ...target.value, requestId: prepared.value.requestId,
      to: to.value, additionalTo: additionalTo.value, copy: copy.value, copies: copies.value,
      subject: subject.value, body: body.value }, pdf.value)
    emit('finished', result.value)
  } catch (failure) { error.value = errorText(failure) }
  finally { busy.value = false }
}

async function download() {
  const message = prepared.value
  if (!message || busy.value) return
  error.value = ''
  try {
    saveFile(await activity.attachment(props.cutId, target.value), message.attachment)
  } catch (failure) { error.value = errorText(failure) }
}

defineExpose({ open })
</script>

<template>
  <dialog ref="panel" class="cartera-panel" aria-labelledby="cartera-mail-title" @cancel="busy && $event.preventDefault()">
    <header class="cartera-bar">
      <h2 id="cartera-mail-title">Preparar correo</h2>
      <button type="button" class="button secondary" :disabled="busy" @click="panel?.close()">Cerrar</button>
    </header>
    <p v-if="error" class="cartera-error" role="alert">{{ error }}</p>
    <p v-if="result" role="status">{{ result.status }}</p>
    <p v-else-if="busy && !prepared" role="status">Preparando correo…</p>
    <form v-else-if="prepared" class="cartera-form" @submit.prevent="send">
      <strong>{{ prepared.target }}</strong>
      <label>Para<input v-model.trim="to" type="email" maxlength="254" required :disabled="busy" /></label>
      <div v-for="(_, index) in additionalTo" :key="index" class="cartera-bar">
        <label>Destinatario {{ index + 2 }}<input v-model.trim="additionalTo[index]" type="email" maxlength="254"
          required :disabled="busy" /></label>
        <button type="button" class="button secondary" :aria-label="'Quitar destinatario ' + (index + 2)"
          :disabled="busy" @click="additionalTo.splice(index, 1)">Quitar</button>
      </div>
      <div><button type="button" class="button secondary" :disabled="busy" @click="additionalTo.push('')">Agregar destinatario</button></div>
      <details v-if="prepared.savedRecipients?.length" class="cartera-history" open>
        <summary>Direcciones guardadas</summary>
        <label class="cartera-recipient-search">Buscar correo
          <input v-model.trim="recipientSearch" type="search" :disabled="busy" />
        </label>
        <ul v-if="savedMatches.length" class="cartera-recipient-list">
          <li v-for="address in savedMatches" :key="address">
            <button type="button" class="cartera-link" :disabled="busy" @click="selectRecipient(address)">{{ address }}</button>
          </li>
        </ul>
        <p v-else>Sin direcciones disponibles</p>
      </details>
      <label v-if="target.advisorId">Copia a Jefe Comercial<input v-model.trim="copy" type="email" maxlength="254" required :disabled="busy" /></label>
      <div v-for="(_, index) in copies" :key="index" class="cartera-bar">
        <label>Copia {{ index + 1 }}<input v-model.trim="copies[index]" type="email" maxlength="254" required :disabled="busy" /></label>
        <button type="button" class="button secondary" :aria-label="'Quitar copia ' + (index + 1)" :disabled="busy"
          @click="copies.splice(index, 1)">Quitar</button>
      </div>
      <div><button type="button" class="button secondary" :disabled="busy" @click="copies.push('')">Agregar copia</button></div>
      <label>Asunto<input v-model.trim="subject" maxlength="200" required :disabled="busy" /></label>
      <label>Mensaje<textarea v-model.trim="body" rows="6" maxlength="6000" required :disabled="busy" /></label>
      <dl class="cartera-form">
        <div><dt>Adjunto</dt><dd>{{ prepared.attachment }}</dd></div>
        <div><dt>Cartera adjunta</dt><dd>{{ money(prepared.amounts.total) }} · {{ prepared.amounts.count }} partidas</dd></div>
      </dl>
      <button v-if="canExport" type="button" class="button secondary" :disabled="busy" @click="download">Descargar adjunto</button>
      <label v-if="target.advisorId">PDF de Manager<input type="file" accept=".pdf,application/pdf" :disabled="busy"
        @change="pdf = ($event.target as HTMLInputElement).files?.[0]" /></label>
      <button type="submit" class="button primary" :disabled="busy">{{ busy ? 'Enviando…' : 'Enviar correo' }}</button>
    </form>
  </dialog>
</template>
