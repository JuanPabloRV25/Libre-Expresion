<script setup lang="ts">
import { onUnmounted, ref, watch } from 'vue'
import { Download, History, Paperclip } from '@lucide/vue'
import { productionOrdersService } from './productionOrdersService'
import type { ProductionOrderRevision } from './types'

const props = defineProps<{ orderId: string; currentRevision: number; deliveryStatus?: string }>()
const versions = ref<ProductionOrderRevision[]>([])
const error = ref('')
let generation = 0
let timer: ReturnType<typeof setTimeout> | undefined
const states: Record<string, string> = { Pending: 'Envío pendiente', Sending: 'Enviando', Sent: 'Correo aceptado', Failed: 'Envío fallido', Uncertain: 'Envío por confirmar' }
const date = (value: string) => new Intl.DateTimeFormat('es-CO', { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(value))
async function load() {
  const request = ++generation
  clearTimeout(timer)
  try {
    const result = await productionOrdersService.revisions(props.orderId)
    if (request !== generation) return
    versions.value = result
    error.value = ''
    if (result.some(v => ['Pending', 'Sending'].includes(v.delivery.status))) timer = setTimeout(load, 5000)
  } catch {
    if (request === generation) error.value = 'No fue posible cargar las versiones anteriores.'
  }
}
watch(() => [props.orderId, props.currentRevision, props.deliveryStatus], load, { immediate: true })
onUnmounted(() => { generation++; clearTimeout(timer) })
</script>

<template>
  <section class="panel versions-panel" aria-label="Versiones de la OP">
    <header><History :size="20" /><h2>Versiones de la OP</h2><span>Actual: V{{ currentRevision }}</span></header>
    <p v-if="error" class="form-error" role="alert">{{ error }} <button class="button secondary compact" type="button" @click="load">Reintentar</button></p>
    <article v-for="version in versions" :key="version.revisionNumber" class="approved-version">
      <div class="version-summary"><div><strong>Versión {{ version.revisionNumber }}</strong><small>Aprobada por {{ version.approvedBy }} · {{ date(version.approvedAt) }}</small></div><span class="version-state" :class="version.delivery.status">{{ states[version.delivery.status] }}</span></div>
      <p class="version-recipients">{{ version.delivery.recipient }}</p>
      <p v-if="version.delivery.sentAt" class="version-date">Enviada: {{ date(version.delivery.sentAt) }}</p>
      <div class="version-downloads"><a class="button secondary compact" :href="productionOrdersService.revisionPdfUrl(orderId, version.revisionNumber)"><Download :size="15" /> PDF V{{ version.revisionNumber }}</a><a class="button secondary compact" :href="productionOrdersService.revisionExcelUrl(orderId, version.revisionNumber)"><Download :size="15" /> Excel V{{ version.revisionNumber }}</a></div>
      <details v-if="version.files.length"><summary>Documentos originales · {{ version.files.length }}</summary><ul><li v-for="file in version.files" :key="file.id"><a :href="productionOrdersService.revisionDocumentUrl(orderId, version.revisionNumber, file.id)"><Paperclip :size="14" />{{ file.name }}</a></li></ul></details>
    </article>
    <p v-if="currentRevision > 1 && !versions.some(v => v.revisionNumber === currentRevision)" class="current-version-note">La versión {{ currentRevision }} está en preparación. Las aprobadas conservan sus datos y documentos originales.</p>
  </section>
</template>

<style scoped>
.versions-panel { padding: 1.25rem; margin: 1rem 0; }
header, .version-summary, .version-downloads { display: flex; align-items: center; gap: .65rem; flex-wrap: wrap; }
header h2 { margin: 0; font-size: 1.05rem; }
header > span { margin-left: auto; color: #756b64; font-size: .8rem; }
.approved-version { padding: 1rem 0; border-top: 1px solid #eee8e2; margin-top: 1rem; }
.version-summary { justify-content: space-between; }
.version-summary small { display: block; margin-top: .3rem; color: #756b64; line-height: 1.6; }
.version-state { background: #f3efeb; color: #705c4c; padding: .25rem .5rem; border-radius: 6px; font-size: .75rem; }
.version-state.Sent { background: #eaf5ee; color: #31704a; }
.version-state.Failed, .version-state.Uncertain { background: #fff1e2; color: #915520; }
.version-recipients { overflow-wrap: anywhere; color: #655e58; font-size: .85rem; }
.version-date, .current-version-note { color: #756b64; font-size: .8rem; }
details { margin-top: .9rem; font-size: .8rem; }
summary { cursor: pointer; color: #705c4c; }
ul { list-style: none; padding: 0; }
li a { display: inline-flex; align-items: center; gap: .35rem; margin: .3rem 0; overflow-wrap: anywhere; max-width: 100%; color: #805b3d; }
li svg { flex-shrink: 0; }
</style>
