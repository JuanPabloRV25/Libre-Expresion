<script setup lang="ts">
import { computed, nextTick, onUnmounted, ref, watch } from 'vue'
import { RotateCcw, Trash2, X } from '@lucide/vue'
import { useAuthStore } from '../../../stores/auth'
import { formatNumber } from '../../../utils/numberFormat'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import { trashService, type TrashItem, type TrashKind, type TrashPreview, type TrashRequest, type TrashTarget } from './trashService'
import type { SalesReport } from './types'

const props = defineProps<{ kind: TrashKind; targets: TrashTarget[]; reportId?: string; disabled?: boolean }>()
const emit = defineEmits<{ changed: [report: SalesReport | null] }>()
const auth = useAuthStore()
const permission = computed(() => props.kind === 'orders' ? 'commercial.production_orders' : 'commercial.reports')
const canDelete = computed(() => auth.hasPermission(`${permission.value}.${props.kind === 'rows' ? 'delete_rows' : 'delete'}`))
const canRestore = computed(() => auth.hasPermission(`${permission.value}.${props.kind === 'rows' ? 'restore_rows' : 'restore'}`))
const noun = computed(() => props.kind === 'orders' ? 'OP' : props.kind === 'reports' ? 'informes' : 'filas')
const dialog = ref<HTMLDialogElement | null>(null), stage = ref<'select' | 'trash' | 'preview'>('select')
const candidates = ref<TrashTarget[]>([]), deleted = ref<TrashItem[]>([]), selected = ref<string[]>([])
const search = ref(''), page = ref(1), total = ref(0), loading = ref(false), working = ref(false), error = ref(''), notice = ref('')
const restoring = ref(false), reason = ref(''), preview = ref<TrashPreview | null>(null), command = ref<TrashRequest | null>(null)
let sequence = 0, disposed = false
const busy = computed(() => working.value || loading.value)
const choices = computed(() => restoring.value ? deleted.value : candidates.value)
function close() { if (!busy.value) { sequence++; dialog.value?.close(); error.value = ''; selected.value = []; preview.value = null } }
async function openDelete(targets?: TrashTarget[]) {
  if (!canDelete.value || props.disabled || busy.value) return
  sequence++; stage.value = 'select'; restoring.value = false; reason.value = ''; error.value = ''; preview.value = null
  candidates.value = targets ?? props.targets; selected.value = targets?.map(t => t.id) ?? []
  await nextTick(); dialog.value?.showModal()
}
async function loadTrash() {
  const ticket = ++sequence; loading.value = true; error.value = ''; deleted.value = []; selected.value = []
  try {
    const result = await trashService.list(props.kind, props.reportId, search.value, page.value)
    if (ticket !== sequence || disposed) return
    deleted.value = result.items; total.value = result.totalCount
    if (page.value > Math.max(1, result.totalPages)) { page.value = Math.max(1, result.totalPages); return }
  } catch (cause) { if (ticket === sequence && !disposed) error.value = cause instanceof Error ? cause.message : 'No fue posible consultar la papelera.' }
  finally { if (ticket === sequence && !disposed) loading.value = false }
}
async function openTrash() {
  if ((!canDelete.value && !canRestore.value) || props.disabled || busy.value) return
  stage.value = 'trash'; restoring.value = true; reason.value = ''; search.value = ''; error.value = ''; preview.value = null
  page.value = 1; await nextTick(); dialog.value?.showModal(); await loadTrash()
}
async function inspect() {
  if (busy.value || !selected.value.length || !reason.value.trim()) return
  working.value = true; error.value = ''
  const request: TrashRequest = { kind: props.kind, reportId: props.reportId, restore: restoring.value, reason: reason.value.trim(),
    items: choices.value.filter(t => selected.value.includes(t.id)).map(t => ({ id: t.id, version: t.version })) }
  try { preview.value = await trashService.preview(request); command.value = request; stage.value = 'preview' }
  catch (cause) { error.value = cause instanceof Error ? cause.message : 'No fue posible revisar la selección.' }
  finally { working.value = false }
}
async function confirm() {
  if (busy.value || !preview.value || !command.value) return
  working.value = true; error.value = ''
  try {
    const result = await trashService.apply({ ...command.value, token: preview.value.token })
    notice.value = result.affected ? `${restoring.value ? 'Restauración' : 'Eliminación'} completada: ${result.affected} registros.` : 'La selección ya estaba en ese estado.'
    dialog.value?.close(); selected.value = []; preview.value = null; emit('changed', result.report)
  } catch (cause) {
    error.value = cause instanceof Error ? cause.message : 'No fue posible aplicar la operación.'
    // A stale preview must be reviewed again; its token is never reused silently.
    preview.value = null; stage.value = restoring.value ? 'trash' : 'select'; selected.value = []
  } finally { working.value = false }
}
function back() { preview.value = null; stage.value = restoring.value ? 'trash' : 'select'; error.value = '' }
function amount(value: number | null) { return value === null ? 'Sin determinar' : formatNumber(value, { maximumFractionDigits: 2 }) }
function date(value?: string | null) { return value ? new Intl.DateTimeFormat('es-CO', { dateStyle: 'short', timeStyle: 'short', timeZone: 'America/Bogota' }).format(new Date(value)) : '' }
watch(page, () => { if (dialog.value?.open && restoring.value && stage.value === 'trash') void loadTrash() })
watch(() => props.reportId, () => { sequence++; dialog.value?.close(); selected.value = [] })
onUnmounted(() => { disposed = true; sequence++ })
defineExpose({ openDelete, openTrash })
</script>

<template>
  <div v-if="canDelete || canRestore" class="trash-manager">
    <button v-if="canDelete" type="button" class="button secondary" :disabled="disabled || !targets.length || busy" @click="openDelete()"><Trash2 :size="16" />Eliminar {{ noun }}</button>
    <button type="button" class="button secondary" :disabled="disabled || busy" @click="openTrash"><RotateCcw :size="16" />Papelera</button>
    <span v-if="notice" class="trash-notice" role="status">{{ notice }}</span>
    <dialog ref="dialog" class="trash-dialog" aria-label="Papelera comercial" @cancel="busy ? $event.preventDefault() : close()">
      <header><h2>{{ stage === 'preview' ? 'Revisar selección' : restoring ? `Papelera de ${noun}` : `Eliminar ${noun}` }}</h2><button type="button" class="button secondary" aria-label="Cerrar papelera" :disabled="busy" @click="close"><X :size="18" /></button></header>
      <p v-if="error" class="form-error" role="alert">{{ error }}</p>
      <template v-if="stage === 'preview' && preview">
        <p>{{ restoring ? 'Se restaurarán' : 'Se moverán a la papelera' }} {{ preview.affected }} registros.</p>
        <ul class="trash-preview-list"><li v-for="item in preview.items" :key="item.id">{{ item.label }}</li></ul>
        <ul class="trash-effects"><li v-for="effect in preview.effects" :key="effect">{{ effect }}</li></ul>
        <dl v-if="kind === 'rows'" class="trash-totals"><div><dt>Registros</dt><dd>{{ preview.rowsBefore }} → {{ preview.rowsAfter }}</dd></div><div><dt>Total VALOR_BRUT (COP)</dt><dd>{{ amount(preview.amountBefore) }} → {{ amount(preview.amountAfter) }}</dd></div></dl>
        <p><strong>Motivo:</strong> {{ command?.reason }}</p>
        <footer><button type="button" class="button secondary" :disabled="busy" @click="back">Volver</button><button type="button" :class="['button', restoring ? 'primary' : 'danger']" :disabled="busy" @click="confirm">{{ working ? 'Aplicando…' : restoring ? 'Confirmar restauración' : 'Confirmar eliminación' }}</button></footer>
      </template>
      <template v-else>
        <form v-if="restoring" class="trash-search" @submit.prevent="page === 1 ? loadTrash() : page = 1"><input v-model="search" aria-label="Buscar en papelera" placeholder="Buscar en papelera" :disabled="busy" /><button type="submit" class="button secondary" :disabled="busy">Buscar</button></form>
        <p v-if="loading" role="status">Cargando papelera…</p>
        <p v-else-if="!choices.length && !error">{{ restoring ? 'La papelera está vacía.' : 'No hay registros disponibles en esta página.' }}</p>
        <button v-if="restoring && error" type="button" class="button secondary" :disabled="busy" @click="loadTrash">Volver a intentar</button>
        <div class="trash-choices"><label v-for="item in choices" :key="item.id"><input v-model="selected" type="checkbox" :value="item.id" :disabled="busy || (restoring && !canRestore)" /><span><strong>{{ item.label }}</strong><small v-if="restoring && 'deletedAt' in item">{{ date((item as TrashItem).deletedAt) }} · {{ (item as TrashItem).reason }}</small></span></label></div>
        <WorkspacePagination v-if="restoring && total > 10" v-model="page" :total="total" :page-size="10" :disabled="busy" label="Páginas de papelera" />
        <template v-if="!restoring || canRestore"><label class="trash-reason">Motivo<textarea v-model="reason" maxlength="500" rows="3" :disabled="busy" /></label><footer><span>{{ selected.length }} seleccionados</span><button type="button" class="button secondary" :disabled="busy" @click="close">Cancelar</button><button type="button" class="button primary" :disabled="busy || !selected.length || !reason.trim()" @click="inspect">{{ working ? 'Revisando…' : restoring ? 'Revisar restauración' : 'Revisar eliminación' }}</button></footer></template>
      </template>
    </dialog>
  </div>
</template>

<style scoped>
.trash-manager{display:flex;align-items:center;gap:8px;flex-wrap:wrap}.trash-notice{font-size:.85rem;color:#387045}.trash-dialog{width:min(680px,calc(100vw - 24px));max-height:85vh;overflow:auto;border:1px solid #e5e1dc;border-radius:16px;padding:24px;color:#242424;background:#fff}.trash-dialog::backdrop{background:#17202d77}.trash-dialog header,.trash-dialog footer{display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap}.trash-dialog h2{margin:0;font-size:1.3rem}.trash-dialog p{line-height:1.5}.trash-dialog header{margin-bottom:20px}.trash-dialog footer{margin-top:20px}.trash-search{display:flex;gap:8px;margin:12px 0}.trash-search input{min-width:0;flex:1}.trash-choices{display:grid;gap:8px;max-height:35vh;overflow:auto;margin:16px 0}.trash-choices label{display:flex;gap:12px;align-items:flex-start;border:1px solid #e5e1dc;padding:12px;border-radius:10px;cursor:pointer}.trash-choices input{margin-top:4px;flex-shrink:0}.trash-choices span{min-width:0;overflow-wrap:anywhere}.trash-choices strong{font-weight:500}.trash-choices small{display:block;color:#6c727a;margin-top:4px}.trash-reason{display:grid;gap:8px}.trash-reason textarea{width:100%;box-sizing:border-box}.trash-effects{padding-left:20px;line-height:1.6}.trash-preview-list{padding-left:20px;max-height:28vh;overflow:auto;overflow-wrap:anywhere}.trash-totals{display:flex;flex-wrap:wrap;gap:24px;background:#faf7f4;padding:16px;border-radius:10px}.trash-totals dt{color:#686868;font-size:.8rem}.trash-totals dd{margin:6px 0 0;font-weight:600}@media(max-width:480px){.trash-dialog{padding:16px}.trash-dialog footer .button{flex:1}.trash-search{flex-wrap:wrap}}
.trash-choices input[type="checkbox"] { width: 16px; height: 16px; min-width: 16px; min-height: 16px !important; padding: 0; margin: 3px 0 0; flex: 0 0 16px; accent-color: var(--orange); }
.trash-choices label > span { flex: 1; display: grid; gap: 4px; line-height: 1.5; }
.trash-dialog { box-sizing: border-box; }
</style>
