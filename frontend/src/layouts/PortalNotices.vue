<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { Bell } from '@lucide/vue'
import { useRouter } from 'vue-router'
import { useAuthStore } from '../stores/auth'
import CommissionTables from '../features/financial/commissions/CommissionTables.vue'
import { commissionInbox, commissionReviewChanged, commissions, monthLabel, type CommissionNotice, type PersonalResult } from '../features/financial/commissions/commissions'
import { displayAdvisor } from '../features/financial/commissions/commissionPresets'

const auth = useAuthStore()
const router = useRouter()
const advisor = computed(() => auth.activeRoles.some(role => ['Agente Comercial', 'Asesor Comercial'].includes(role.name)))
const reviewer = computed(() => auth.hasPermission('financial.commissions.view') && auth.hasPermission('financial.commissions.approve'))
const enabled = computed(() => advisor.value || reviewer.value)
const dialog = ref<HTMLDialogElement>()
const list = ref<CommissionNotice[]>([])
const reviews = ref<string[]>([])
const selected = ref<CommissionNotice>()
const detail = ref<PersonalResult>()
const tab = ref<'resumen' | 'facturas' | 'ventas' | 'tabla'>('resumen')
const page = ref(1)
const pageSize = 20
const pending = computed(() => reviews.value.length + list.value.filter(notice => !notice.read).length)
const entries = computed(() => tab.value === 'facturas' ? detail.value?.invoices.length : detail.value?.sales.length)
const pages = computed(() => Math.max(1, Math.ceil((entries.value ?? 0) / pageSize)))
const from = computed(() => (page.value - 1) * pageSize)
const loading = ref(false)
const detailLoading = ref(false)
const listError = ref('')
const detailError = ref('')
let listRequest: AbortController | undefined
let detailRequest: AbortController | undefined
let timer: number | undefined

const currency = new Intl.NumberFormat('es-CO', { style: 'currency', currency: 'COP', maximumFractionDigits: 2 })
const percentages = new Intl.NumberFormat('es-CO', { style: 'percent', maximumFractionDigits: 2 })
const money = (amount: number | null) => amount === null ? '—' : currency.format(amount)
const percent = (ratio: number | null) => ratio === null ? '—' : percentages.format(ratio)
const day = (value: string | null) => value ? value.slice(0, 10).split('-').reverse().join('/') : '—'

async function refresh() {
  listRequest?.abort()
  if (!enabled.value) return
  const request = new AbortController()
  listRequest = request
  loading.value = true
  const [personal, review] = await Promise.allSettled([
    advisor.value ? commissionInbox.list(request.signal) : Promise.resolve([]),
    reviewer.value ? commissions.pendingReviews(request.signal) : Promise.resolve([]),
  ])
  if (request.signal.aborted) return
  list.value = personal.status === 'fulfilled' ? personal.value : []
  reviews.value = review.status === 'fulfilled' ? review.value : []
  listError.value = personal.status === 'rejected' || review.status === 'rejected' ? 'No se pudieron consultar todos los avisos.' : ''
  loading.value = false
}

function showList() {
  detailRequest?.abort()
  selected.value = undefined
  detail.value = undefined
  detailLoading.value = false
}
function openList() {
  showList()
  dialog.value?.showModal()
  void refresh()
}
function openReview(month: string) {
  dialog.value?.close()
  void router.push({ name: 'commissions', query: { periodo: month } })
}
async function openPersonal(notice: CommissionNotice) {
  detailRequest?.abort()
  const request = new AbortController()
  detailRequest = request
  selected.value = notice
  detail.value = undefined
  detailError.value = ''
  detailLoading.value = true
  tab.value = 'resumen'
  try {
    const result = await commissionInbox.detail(notice.id, request.signal)
    if (request.signal.aborted) return
    detail.value = result
    if (!notice.read) void commissionInbox.read(notice.id).then(() => {
      if (!request.signal.aborted) list.value = list.value.map(item => item.id === notice.id ? { ...item, read: true } : item)
    }).catch(() => undefined)
  } catch (cause) {
    if (!request.signal.aborted) detailError.value = cause instanceof Error ? cause.message : 'No se pudo abrir el resultado.'
  } finally {
    if (!request.signal.aborted) detailLoading.value = false
  }
}

watch(tab, () => { page.value = 1 })
watch([advisor, reviewer, () => auth.currentUser?.id], () => {
  dialog.value?.close()
  showList()
  list.value = []
  reviews.value = []
  void refresh()
})
onMounted(() => {
  void refresh()
  timer = window.setInterval(() => { if (!document.hidden) void refresh() }, 30_000)
  window.addEventListener('focus', refresh)
  window.addEventListener(commissionReviewChanged, refresh)
})
onUnmounted(() => {
  listRequest?.abort()
  detailRequest?.abort()
  window.clearInterval(timer)
  window.removeEventListener('focus', refresh)
  window.removeEventListener(commissionReviewChanged, refresh)
})
</script>

<template>
  <template v-if="enabled">
    <button class="portal-notices-trigger" type="button" :aria-label="pending ? 'Avisos pendientes (' + pending + ')' : 'Avisos'" @click="openList">
      <Bell :size="18" aria-hidden="true" /><span v-if="pending">{{ pending }}</span>
    </button>
    <dialog ref="dialog" class="commission-dialog portal-notices" aria-labelledby="portal-notices-title" @close="showList">
      <template v-if="!selected">
        <h2 id="portal-notices-title">Avisos</h2>
        <p v-if="listError" class="commission-error" role="alert">{{ listError }}</p>
        <p v-else-if="loading && !pending && !list.length" role="status">Consultando avisos…</p>
        <p v-else-if="!reviews.length && !list.length">No tienes avisos.</p>
        <ul class="portal-notices-list">
          <li v-for="month in reviews" :key="month">
            <button type="button" @click="openReview(month)">Liquidación por revisar · {{ monthLabel(month) }}</button>
          </li>
          <li v-for="notice in list" :key="notice.id">
            <button type="button" @click="openPersonal(notice)">
              Resultados y metas de {{ monthLabel(notice.month).toLowerCase() }}
              <small v-if="!notice.read">Nuevo</small>
            </button>
          </li>
        </ul>
      </template>

      <template v-else>
        <button type="button" class="commission-link portal-notices-back" @click="showList">‹ Volver a avisos</button>
        <h2 id="portal-notices-title">Resultados y metas de {{ monthLabel(selected.month).toLowerCase() }}</h2>
        <p v-if="detailLoading" role="status">Consultando resultado…</p>
        <p v-if="detailError" class="commission-error" role="alert">{{ detailError }}</p>
        <template v-if="detail">
          <p>{{ displayAdvisor(detail.summary.advisor) }}</p>
          <nav class="commission-tabs" aria-label="Resultado individual">
            <button v-for="[key, label] in [['resumen', 'Resumen'], ['facturas', 'Facturas'], ['ventas', 'Ventas'], ['tabla', 'Tabla de comisión']] as const"
              :key="key" type="button" :aria-pressed="tab === key" @click="tab = key">{{ label }}</button>
          </nav>
          <dl v-if="tab === 'resumen'" class="commission-summary">
            <div><dt>Meta del mes</dt><dd>{{ money(detail.summary.target) }}</dd></div>
            <div><dt>Ventas netas</dt><dd>{{ money(detail.summary.sales) }}</dd></div>
            <div><dt>Cumplimiento</dt><dd>{{ percent(detail.summary.attainment) }}</dd></div>
            <div><dt>Recaudado</dt><dd>{{ money(detail.summary.collections) }}</dd></div>
            <div><dt>Comisión</dt><dd>{{ money(detail.summary.commission) }}</dd></div>
          </dl>
          <div v-else-if="tab === 'facturas'" class="commission-table">
            <table v-if="detail.invoices.length">
              <thead><tr><th>Factura</th><th>Cliente</th><th>Pago total</th><th>Recaudado</th><th>Tasa</th><th>Comisión</th><th>Estado</th></tr></thead>
              <tbody><tr v-for="(invoice, index) in detail.invoices.slice(from, from + pageSize)" :key="index">
                <td>{{ invoice.invoice }}</td><td>{{ invoice.customer }}</td><td>{{ day(invoice.paidOn) }}</td>
                <td>{{ money(invoice.collected) }}</td><td>{{ percent(invoice.rate === null ? null : invoice.rate / 100) }}</td>
                <td>{{ money(invoice.commission) }}</td><td>{{ invoice.state }}</td>
              </tr></tbody>
            </table>
            <p v-else>Sin facturas en esta liquidación.</p>
          </div>
          <div v-else-if="tab === 'ventas'" class="commission-table">
            <table v-if="detail.sales.length">
              <thead><tr><th>Documento</th><th>Fecha</th><th>Cliente</th><th>Línea</th><th>Venta neta</th><th>Estado</th></tr></thead>
              <tbody><tr v-for="(sale, index) in detail.sales.slice(from, from + pageSize)" :key="index">
                <td>{{ sale.document }}</td><td>{{ day(sale.day) }}</td><td>{{ sale.customer }}</td><td>{{ sale.line ?? '—' }}</td>
                <td>{{ money(sale.net) }}</td><td>{{ sale.state }}</td>
              </tr></tbody>
            </table>
            <p v-else>Sin ventas en esta liquidación.</p>
          </div>
          <template v-else>
            <CommissionTables v-if="detail.bands.length" :bands="detail.bands" />
            <p v-else>Sin tabla configurada para este período.</p>
          </template>
          <div v-if="(tab === 'facturas' || tab === 'ventas') && pages > 1" class="commission-actions">
            <button type="button" class="button secondary" :disabled="page <= 1" @click="page--">Anterior</button>
            <span>{{ page }} de {{ pages }}</span>
            <button type="button" class="button secondary" :disabled="page >= pages" @click="page++">Siguiente</button>
          </div>
        </template>
      </template>
      <button class="button secondary" type="button" @click="dialog?.close()">Cerrar</button>
    </dialog>
  </template>
</template>

<style scoped>
.portal-notices-trigger { display: inline-flex; gap: .4rem; align-items: center; border: 1px solid var(--line); border-radius: .6rem; min-height: 35px; background: white; color: #96390e; padding: .35rem .55rem; cursor: pointer; }
.portal-notices-trigger span { font-size: .82rem; font-weight: 700; }
.portal-notices { width: min(56rem, calc(100% - 1.5rem)); max-inline-size: min(56rem, calc(100% - 1.5rem)); }
.portal-notices-list { display: grid; gap: .35rem; margin: 0; padding: 0; list-style: none; }
.portal-notices-list button { display: flex; align-items: center; justify-content: space-between; width: 100%; padding: .65rem; border: 1px solid var(--line); border-radius: .55rem; background: white; text-align: left; cursor: pointer; }
.portal-notices-list button:hover { background: var(--orange-soft); }
.portal-notices-back { margin-bottom: .65rem; }
.portal-notices .commission-table, .portal-notices .commission-matrix { margin-top: .6rem; }
</style>
