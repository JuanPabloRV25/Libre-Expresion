<script setup lang="ts">
import { ref, shallowRef, useTemplateRef } from 'vue'
import { activity, type MailEntry, type MailTarget, type PreparedEmail } from './activity'
import { cartera, errorText, money, saveFile } from './cartera'

const props = defineProps<{ cutId: string; canExport: boolean }>()
const emit = defineEmits<{ finished: [result: MailEntry] }>()
const panel = useTemplateRef('panel')
const prepared = shallowRef<PreparedEmail>()
const result = shallowRef<MailEntry>()
const target = shallowRef<MailTarget>({})
const to = ref('')
const copy = ref('')
const subject = ref('')
const body = ref('')
const pdf = shallowRef<File>()
const busy = ref(false)
const error = ref('')

async function open(selection: MailTarget) {
  target.value = selection
  prepared.value = undefined
  result.value = undefined
  to.value = ''
  copy.value = ''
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

async function send() {
  if (!prepared.value || busy.value || result.value) return
  busy.value = true
  error.value = ''
  try {
    result.value = await activity.send(props.cutId, { ...target.value, requestId: prepared.value.requestId,
      to: to.value, copy: copy.value, subject: subject.value, body: body.value }, pdf.value)
    emit('finished', result.value)
  } catch (failure) { error.value = errorText(failure) }
  finally { busy.value = false }
}

async function download() {
  const message = prepared.value
  if (!message || busy.value) return
  error.value = ''
  try {
    const params: Record<string, string> = target.value.nit ? { nit: target.value.nit } : { advisorId: target.value.advisorId ?? '' }
    saveFile(await cartera.excel(props.cutId, params), message.attachment)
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
      <label v-if="target.advisorId">Copia a Jefe Comercial<input v-model.trim="copy" type="email" maxlength="254" required :disabled="busy" /></label>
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
