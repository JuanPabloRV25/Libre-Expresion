<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import { ArrowUpRight, CheckCircle2, Download, FileText, Mail, Paperclip, Plus, ShieldCheck, X } from '@lucide/vue'
import type { ExternalDeliveryPreview } from './types'
const props = defineProps<{ open: boolean; preview: ExternalDeliveryPreview | null; loading: boolean; loadError: string; submitError: string; busy: boolean; orderNumber: string; pdfUrl: string; excelUrl: string; revisionNumber?: number }>()
const emit = defineEmits<{ close: []; reload: []; number: [value: string]; confirm: [emails: string[], acknowledge: boolean] }>()
const recipients = ref([{ id: 0, email: '' }]), acknowledge = ref(false), dialog = ref<HTMLElement>(), form = ref<HTMLFormElement>()
let recipientId = 0
const duplicateEmails = computed(() => {
  const seen = new Set<string>(), duplicates = new Set<string>()
  for (const row of recipients.value) { const email = row.email.trim().toLowerCase(); if (email && seen.has(email)) duplicates.add(email); seen.add(email) }
  return duplicates
})
const retry = computed(() => !!props.preview?.delivery)
const uncertain = computed(() => props.preview?.delivery?.status === 'Uncertain')
const bytes = (n: number) => n < 1048576 ? `${Math.ceil(n / 1024)} KB` : `${(n / 1048576).toFixed(1)} MB`
const blocked = computed(() => props.busy || props.loading || !!props.loadError || !props.preview || !props.preview.emailEnabled || !!props.preview.missing.length || !props.orderNumber.trim() || duplicateEmails.value.size > 0 || (retry.value && !props.preview.delivery?.canRetry) || (uncertain.value && !acknowledge.value))
let previousFocus: HTMLElement | null = null
function resetRecipients() {
  const delivery = props.preview?.delivery
  const emails = delivery ? (delivery.recipients ?? delivery.recipient.split(', ')) : ['']
  recipients.value = emails.map(email => ({ id: ++recipientId, email }))
}
watch(() => props.open, async open => { if (open) { previousFocus = document.activeElement as HTMLElement; resetRecipients(); acknowledge.value = false; await nextTick(); dialog.value?.focus() } else previousFocus?.focus() })
watch(() => props.preview, preview => { if (preview?.delivery && recipients.value.every(row => !row.email)) resetRecipients() })
async function addRecipient() {
  if (props.busy || recipients.value.length >= 100) return
  const id = ++recipientId; recipients.value.push({ id, email: '' }); await nextTick()
  form.value?.querySelector<HTMLInputElement>(`input[data-recipient-id="${id}"]`)?.focus()
}
async function removeRecipient(index: number) {
  if (props.busy || recipients.value.length <= 1) return
  recipients.value.splice(index, 1); await nextTick()
  const row = recipients.value[Math.min(index, recipients.value.length - 1)]!
  form.value?.querySelector<HTMLInputElement>(`input[data-recipient-id="${row.id}"]`)?.focus()
}
function close() { if (!props.busy) emit('close') }
function submit() { if (!blocked.value && form.value?.reportValidity()) emit('confirm', recipients.value.map(row => row.email.trim()), acknowledge.value) }
function keydown(event: KeyboardEvent) {
  if (event.key === 'Escape') { event.preventDefault(); close() }
  if (event.key !== 'Tab') return
  const controls = Array.from(dialog.value?.querySelectorAll<HTMLElement>('button:not(:disabled), input:not(:disabled), a[href]') ?? [])
  const first = controls[0], last = controls.at(-1)
  if (event.shiftKey && (document.activeElement === first || document.activeElement === dialog.value)) { event.preventDefault(); last?.focus() }
  else if (!event.shiftKey && (document.activeElement === last || document.activeElement === dialog.value)) { event.preventDefault(); first?.focus() }
}
</script>
<template>
  <Teleport to="body">
    <div v-if="open" class="external-backdrop" @click.self="close">
      <section ref="dialog" class="external-dialog" role="dialog" aria-modal="true" aria-labelledby="external-title" tabindex="-1" :aria-busy="busy || loading" @keydown="keydown">
        <header class="external-heading"><div class="external-mail-icon"><Mail :size="25" /></div><button class="external-close" type="button" aria-label="Cerrar envío externo" :disabled="busy" @click="close"><X :size="21" /></button><p class="external-eyebrow">ORDEN DE PRODUCCIÓN · {{ preview?.code }} · V{{ revisionNumber ?? 1 }}</p><h2 id="external-title">{{ retry ? 'Reintentar envío al proveedor' : 'Enviar OP a proveedor externo' }}</h2><p>La OP completa y sus documentos llegarán a todos los correos que agregues.</p><span class="external-tag"><ArrowUpRight :size="14" /> Destino externo al portal</span></header>
        <div v-if="loading" class="external-body" role="status">Preparando la revisión del paquete…</div>
        <div v-else-if="loadError" class="external-body" role="alert"><p class="form-error">{{ loadError }}</p><button class="button secondary" type="button" @click="emit('reload')">Reintentar consulta</button></div>
        <form v-else-if="preview" ref="form" @submit.prevent="submit">
          <div class="external-body">
            <section class="external-section"><h3><span>1</span> Destino del correo</h3><div class="external-recipients">
              <div v-for="(row, index) in recipients" :key="row.id" class="external-recipient">
                <label class="external-field"><span>{{ index === 0 ? 'Correo del proveedor externo' : 'Correo adicional ' + (index + 1) }} <em>*</em></span>
                  <input v-model="row.email" :data-recipient-id="row.id" type="email" required maxlength="254" autocomplete="off" placeholder="produccion@proveedor.com" :disabled="busy" :aria-invalid="duplicateEmails.has(row.email.trim().toLowerCase()) || undefined" />
                </label>
                <button v-if="recipients.length > 1" class="external-remove" type="button" :aria-label="'Quitar correo ' + (index + 1)" :disabled="busy" @click="removeRecipient(index)"><X :size="17" /></button>
              </div>
              <p v-if="duplicateEmails.size" class="form-error" role="alert">Hay correos repetidos. Conserva cada dirección una sola vez.</p>
              <button class="external-add" type="button" :disabled="busy || recipients.length >= 100" @click="addRecipient"><Plus :size="16" /> Agregar correo</button>
              <small class="external-recipient-note">Todos recibirán la OP y sus adjuntos.{{ recipients.length >= 100 ? ' Máximo 100 destinatarios por envío.' : '' }}</small>
            </div><label class="external-field"><span>Número de orden de producción <em>*</em></span><input :value="orderNumber" required maxlength="100" :disabled="busy || retry" placeholder="Ejemplo: OP25863" @input="emit('number', ($event.target as HTMLInputElement).value)" /></label><div class="external-subject"><small>ASUNTO DEL CORREO</small><strong>Orden de producción {{ preview.code }} | Pedido {{ orderNumber || 'por asignar' }} | Versión {{ revisionNumber ?? 1 }}</strong></div></section>
            <section class="external-section"><h3><span>2</span> Paquete que recibirá el proveedor</h3><p class="external-muted">Información comercial, especificaciones, materiales, impresión, acabados y entrega en PDF y Excel con los datos aprobados, junto a sus documentos originales.</p><ul class="external-files"><li v-for="(file, index) in preview.files" :key="file.name"><div class="external-file-icon"><FileText v-if="index === 0" :size="22" /><Paperclip v-else :size="20" /></div><div><strong>{{ file.type }}</strong><small>{{ file.name }}</small></div><span>{{ bytes(file.size) }}</span></li></ul><p v-for="item in preview.notApplicable" :key="item" class="external-na"><CheckCircle2 :size="15" /> {{ item }}</p><p class="external-muted external-total">{{ preview.files.length }} archivos · {{ bytes(preview.totalBytes) }} · Máximo {{ bytes(preview.maximumBytes) }}</p></section>
            <div class="external-downloads"><a class="button secondary external-pdf-download" :href="pdfUrl"><Download :size="16" /> Descargar orden en PDF</a><a class="button secondary external-pdf-download" :href="excelUrl"><Download :size="16" /> Descargar orden en Excel</a></div>
            <div v-if="!preview.emailEnabled" class="external-alert" role="alert">El servicio de correo no está disponible. La OP se conserva sin aprobar ni enviar.</div><div v-if="preview.missing.length" class="external-alert" role="alert"><strong>Completa el paquete antes de enviar</strong><ul><li v-for="message in preview.missing" :key="message">{{ message }}</li></ul></div>
            <label v-if="uncertain" class="external-alert external-ack"><input v-model="acknowledge" type="checkbox" :disabled="busy" /> Verifiqué el envío anterior con el proveedor. Entiendo que, si ya recibió el correo, este reintento podría duplicarlo.</label>
            <div class="external-assurance"><ShieldCheck :size="19" /><p>Se registrarán los destinatarios, la fecha y el resultado. El proveedor podrá descargar los adjuntos desde su correo sin entrar al portal.</p></div><p v-if="submitError" class="form-error" role="alert">{{ submitError }}</p>
          </div>
          <footer class="external-footer"><button class="button secondary" type="button" :disabled="busy" @click="close">Cancelar</button><button class="button primary" type="submit" :disabled="blocked"><Mail :size="17" />{{ busy ? 'Registrando envío…' : retry ? 'Reintentar correo' : 'Aprobar y enviar correo' }}</button></footer>
        </form>
      </section>
    </div>
  </Teleport>
</template>
<style scoped>
.external-backdrop{position:fixed;inset:0;background:#151e2985;z-index:1500;display:flex;align-items:center;justify-content:center;padding:24px;backdrop-filter:blur(3px)}
.external-downloads{display:flex;flex-wrap:wrap;gap:10px}.external-pdf-download{display:inline-flex;align-items:center;gap:8px;max-width:100%;font-size:12px}
.external-dialog{width:720px;max-width:100%;max-height:92dvh;overflow:auto;background:#fff;border-radius:22px;box-shadow:0 28px 90px #16213338;outline:none;color:#273443}.external-heading{padding:28px 30px 24px;background:linear-gradient(120deg,#fff8f2,#fff1e5);position:relative;border-bottom:1px solid #f2e5da}.external-mail-icon{width:48px;height:48px;border-radius:14px;background:#ff781f;color:white;display:grid;place-items:center;margin-bottom:17px}.external-close{position:absolute;top:22px;right:22px;background:#ffffffb0;border:1px solid #eaded4;border-radius:50%;width:34px;height:34px;display:grid;place-items:center;cursor:pointer;color:#596675}.external-eyebrow{font-size:11px;font-weight:700;color:#c85414;letter-spacing:1.2px;margin:0 0 10px}.external-heading h2{font-size:25px;line-height:1.25;letter-spacing:-.7px;margin:0 0 10px}.external-heading>p:not(.external-eyebrow){color:#697584;font-size:14px;line-height:1.6;margin:0;max-width:550px}.external-tag{display:inline-flex;align-items:center;gap:5px;border:1px solid #efdbc9;background:#fffcf8;color:#985125;border-radius:20px;padding:5px 10px;font-size:11px;margin-top:15px}.external-body{padding:26px 30px}.external-section+.external-section{margin-top:28px;padding-top:25px;border-top:1px solid #edf0f3}.external-section h3{font-size:16px;margin:0 0 19px;display:flex;align-items:center;gap:10px}.external-section h3>span{background:#fff0e5;color:#d85e13;font-size:12px;width:25px;height:25px;display:grid;place-items:center;border-radius:8px}.external-field{display:flex;flex-direction:column;gap:8px;margin:0 0 17px;font-size:13px;font-weight:600}.external-field input{width:100%;box-sizing:border-box;border:1px solid #dbe0e6;border-radius:10px;padding:13px 14px;background:#fff;font:inherit;font-size:14px;color:#273443;min-width:0}.external-field input:focus{outline:3px solid #ff781f26;border-color:#ff781f}.external-field em{color:#dc641b;font-style:normal}.external-field small{font-weight:400;font-size:12px;color:#768290;line-height:1.5}.external-subject{border-radius:10px;background:#f6f8fa;padding:13px 15px;display:flex;flex-direction:column;gap:6px;overflow-wrap:anywhere}.external-subject small{font-size:10px;color:#7d8792;letter-spacing:1px}.external-subject strong{font-size:12px;line-height:1.5;font-weight:500}.external-muted{font-size:12px;color:#7a8592;line-height:1.7}.external-files{list-style:none;padding:0;margin:15px 0 12px;border:1px solid #e9edf1;border-radius:12px;overflow:hidden}.external-files li{padding:14px;display:flex;align-items:center;gap:12px}.external-files li+li{border-top:1px solid #edf0f3}.external-file-icon{width:38px;height:42px;background:#fff2e8;color:#df6b26;display:grid;place-items:center;border-radius:8px;flex-shrink:0}.external-files li>div:nth-child(2){display:flex;flex-direction:column;gap:5px;min-width:0;flex:1}.external-files strong{font-size:12px}.external-files small{color:#808a96;font-size:11px;overflow-wrap:anywhere;line-height:1.45}.external-files li>span{font-size:10px;color:#8893a0;flex-shrink:0}.external-na{display:flex;align-items:center;gap:7px;font-size:12px;color:#52816b;margin:10px 0}.external-total{text-align:right;font-size:10px}.external-assurance{display:flex;align-items:flex-start;gap:9px;background:#f5f8fa;border-radius:10px;padding:13px;color:#71808f;margin-top:20px}.external-assurance svg{flex-shrink:0}.external-assurance p{margin:0;font-size:11px;line-height:1.7}.external-footer{border-top:1px solid #e9edf1;padding:18px 30px;display:flex;justify-content:flex-end;gap:10px;background:white;position:sticky;bottom:0}.external-footer .button{display:inline-flex;align-items:center;justify-content:center;gap:8px}.external-alert{padding:14px;background:#fff4e5;color:#865318;border:1px solid #f2dfc0;border-radius:10px;margin-top:16px;font-size:12px;line-height:1.7}.external-alert ul{padding-left:18px;margin-bottom:0}.external-ack{display:flex;gap:9px;align-items:flex-start}.external-ack input{margin-top:4px}
.external-recipients{margin-bottom:22px}.external-recipient{display:flex;align-items:flex-end;gap:8px;margin-bottom:12px}.external-recipient .external-field{flex:1;min-width:0;margin:0}.external-remove{display:grid;place-items:center;flex-shrink:0;width:42px;height:45px;border:1px solid #e2e7ec;border-radius:10px;color:#697584;background:#fff;cursor:pointer}.external-add{display:inline-flex;align-items:center;gap:7px;padding:9px 0;border:0;background:transparent;color:#b84b0c;font:inherit;font-size:13px;font-weight:600;cursor:pointer}.external-add:disabled,.external-remove:disabled{opacity:.45;cursor:default}.external-recipient-note{display:block;font-size:12px;color:#768290;line-height:1.5}.external-remove:focus-visible,.external-add:focus-visible{outline:3px solid #ff781f55;outline-offset:2px}
@media(max-width:600px){.external-backdrop{padding:10px}.external-dialog{border-radius:16px;max-height:96dvh}.external-heading{padding:23px 20px}.external-heading h2{font-size:22px}.external-body{padding:21px 20px}.external-footer{padding:15px 20px;flex-direction:column-reverse}.external-footer .button{width:100%}.external-files li{padding:11px;gap:9px}}
</style>
