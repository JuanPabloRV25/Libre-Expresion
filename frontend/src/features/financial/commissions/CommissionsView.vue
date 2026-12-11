<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { ApiError } from '../../../api/httpClient'
import PageHeader from '../../../components/PageHeader.vue'
import AppLayout from '../../../layouts/AppLayout.vue'
import { useAuthStore } from '../../../stores/auth'
import { commissions, type Decision, type Invoice, type Origin, type Period, type Review, type Settings } from './commissions'
import CommissionRules from './CommissionRules.vue'
import './commissions.css'

const auth = useAuthStore()
const canPrepare = computed(() => auth.hasPermission('financial.commissions.prepare'))
const canRules = computed(() => auth.hasPermission('financial.commissions.rules'))
const canApprove = computed(() => auth.hasPermission('financial.commissions.approve'))
const canExport = computed(() => auth.hasPermission('financial.commissions.export'))
const month = ref(new Intl.DateTimeFormat('sv-SE', { timeZone: 'America/Bogota', year: 'numeric', month: '2-digit' }).format(new Date()))
const savedPeriods = ref<string[] | null>(null)
const data = ref<Period | null>(null)
const busy = ref(false)
const error = ref('')
const input = ref<HTMLInputElement>()
const files = ref<File[]>([])
const panel = ref<'archivos' | 'metas' | 'resultados'>('archivos')
const filter = ref('')
const disposition = ref('')
const table = ref<'facturas' | 'ventas' | 'novedades'>('facturas')
const page = ref(1)
const size = 35
const report = computed(() => data.value?.calculation)
const hasDetail = computed(() => Boolean(report.value?.lines.length || report.value?.sales.length || report.value?.reviews.length))
const hasResults = computed(() => Boolean(report.value?.totals.length || hasDetail.value))
const canDownloadApproved = computed(() => Boolean(report.value && canExport.value && data.value?.status === 'Aprobada'))
const editable = computed(() => data.value && ['Sin archivos', 'Borrador', 'Devuelta'].includes(data.value.status))
const period = computed(() => data.value?.month.slice(0, 7) ?? '')
const selectedReview = ref<Review>()
const reviewDialog = ref<HTMLDialogElement>()
const decision = ref<Decision>({ key: '', action: '', reason: '' })
const invoiceDialog = ref<HTMLDialogElement>()
const invoice = ref<Invoice>()
const approvalDialog = ref<HTMLDialogElement>()
const approval = ref<'approve' | 'return'>('approve')
const observation = ref('')

const moneyFormat = new Intl.NumberFormat('es-CO', { style: 'currency', currency: 'COP', maximumFractionDigits: 2 })
const pctFormat = new Intl.NumberFormat('es-CO', { style: 'percent', maximumFractionDigits: 2 })
function money(value: number | null) { return value === null ? '—' : moneyFormat.format(value) }
function percent(value: number | null) { return value === null ? '—' : pctFormat.format(value) }
function labelDate(value: string | null) { return value ? value.slice(0, 10).split('-').reverse().join('/') : '—' }
function source(origin: Origin) {
  const files = report.value?.sources ?? data.value?.files ?? []
  return (files.find(file => file.id === origin.fileId)?.name ?? 'Excel de origen') + ' · ' + origin.sheet + ' · fila ' + origin.row
}
function normalize(value: string) { return value.normalize('NFD').replace(/\p{M}/gu, '').toLocaleLowerCase('es-CO') }
const invoices = computed(() => {
  const needle = normalize(filter.value.trim())
  return (report.value?.lines ?? []).filter(row => (!disposition.value || row.state === disposition.value) &&
    normalize([row.invoice, row.customer, row.advisor, row.line].join(' ')).includes(needle))
})
const sales = computed(() => {
  const needle = normalize(filter.value.trim())
  return (report.value?.sales ?? []).filter(row => normalize([row.sale.number, row.sale.customer, row.sale.project, row.advisor].join(' ')).includes(needle))
})
const notices = computed(() => {
  const needle = normalize(filter.value.trim())
  return [...(report.value?.reviews ?? [])]
    .filter(row => normalize([row.kind, row.label, row.detail, row.decision?.reason].join(' ')).includes(needle))
    .sort((left, right) => Number(right.blocking) - Number(left.blocking))
})
const maxPage = computed(() => Math.max(1, Math.ceil((table.value === 'facturas' ? invoices.value.length
  : table.value === 'ventas' ? sales.value.length : notices.value.length) / size)))
const rangeFrom = computed(() => (page.value - 1) * size)
const rangeTo = computed(() => page.value * size)
const pending = computed(() => report.value?.reviews.filter(row => row.blocking).length ?? 0)
const total = computed(() => (report.value?.totals ?? []).reduce((sum, row) => sum + row.commission + row.chiefCommission, 0))
watch([table, filter, disposition], () => { page.value = 1 })
watch(maxPage, (max) => { page.value = Math.min(page.value, max) })

async function run(action: () => Promise<void>, errorMessage?: (cause: unknown) => string) {
  if (busy.value) return
  busy.value = true
  error.value = ''
  try { await action() } catch (cause) {
    error.value = errorMessage?.(cause) ?? (cause instanceof Error ? cause.message : 'No fue posible completar la operación.')
  } finally { busy.value = false }
}
function openPeriod(selectLatest = false) {
  return run(async () => {
    if (savedPeriods.value === null) {
      try {
        savedPeriods.value = await commissions.periods()
      } catch (cause) {
        if (selectLatest) throw cause
      }
    }
    if (selectLatest) month.value = savedPeriods.value?.[0] ?? month.value
    data.value = await commissions.period(month.value)
    panel.value = 'archivos'
    files.value = []
    if (input.value) input.value.value = ''
    page.value = 1
  }, (cause) => cause instanceof ApiError && cause.status < 500
    ? cause.message
    : 'No fue posible abrir el período. Inténtalo de nuevo.')
}
onMounted(() => openPeriod(true))

function update(next: Period) {
  data.value = next
  if (panel.value === 'resultados' && !hasResults.value) panel.value = next.files.length ? 'metas' : 'archivos'
}
function upload() {
  if (!data.value || files.value.length === 0) return
  const current = data.value
  return run(async () => {
    update(await commissions.upload(period.value, current.version, files.value))
    const history = savedPeriods.value ?? []
    if (!history.includes(period.value)) savedPeriods.value = [period.value, ...history].sort().reverse()
    files.value = []
    if (input.value) input.value.value = ''
  })
}
function saveRules(settings: Settings) {
  if (!data.value) return
  const current = data.value
  return run(async () => update(await commissions.rules(period.value, current.version, settings)))
}
function command(action: 'calculate' | 'submit' | 'approve' | 'return', reason?: string) {
  if (!data.value) return
  const current = data.value
  return run(async () => {
    update(await commissions.command(period.value, current.version, action, reason))
    if (action === 'calculate' && hasResults.value) panel.value = 'resultados'
    if (action === 'approve' || action === 'return') approvalDialog.value?.close()
  })
}
function openInvoice(item: Invoice) { invoice.value = item; invoiceDialog.value?.showModal() }
function actionOptions(value: Review): { id: string; label: string }[] {
  if (value.kind === 'Recaudo') return [
    { id: 'confirmar', label: 'Confirmar o ajustar recaudo' }, { id: 'pendiente', label: 'Dejar como pago pendiente' },
    { id: 'excluir', label: 'Excluir de la liquidación' }, { id: 'aceptar', label: 'Aceptar datos de origen' },
  ]
  if (value.kind === 'Venta') return [
    { id: 'asignar', label: 'Asignar asesor' }, { id: 'aceptar', label: 'Conservar movimiento' },
    { id: 'excluir', label: 'Excluir movimiento' },
  ]
  return value.kind === 'Origen' ? [{ id: 'excluir', label: 'Excluir partida revisada' }]
    : value.kind === 'Conciliación' ? [{ id: 'aceptar', label: 'Aceptar diferencia conciliada' }] : []
}
function openReview(item: Review) {
  selectedReview.value = item
  decision.value = item.decision ? { ...item.decision } : { key: item.key, action: actionOptions(item)[0]?.id ?? '', reason: '' }
  reviewDialog.value?.showModal()
}
function saveReview() {
  if (!data.value) return
  const current = data.value
  return run(async () => {
    const value = { ...decision.value }
    if (value.action !== 'confirmar') {
      delete value.receivable
      delete value.adjustedCollection
      delete value.settledOn
      delete value.credit
    }
    if (value.action !== 'asignar' && value.action !== 'confirmar') {
      delete value.advisor
      delete value.line
    }
    if (!value.settledOn) delete value.settledOn
    if (typeof value.receivable !== 'number') delete value.receivable
    if (typeof value.adjustedCollection !== 'number') delete value.adjustedCollection
    update(await commissions.review(period.value, current.version, value))
    reviewDialog.value?.close()
  })
}
function openDecision(value: 'approve' | 'return') {
  approval.value = value
  observation.value = ''
  approvalDialog.value?.showModal()
}
function download(advisor?: string) {
  if (!canDownloadApproved.value) return
  return run(async () => {
    const blob = await commissions.excel(period.value, advisor)
    const url = URL.createObjectURL(blob)
    const link = document.createElement('a')
    link.href = url
    link.download = 'Comisiones-' + period.value + '.xlsx'
    link.click()
    setTimeout(() => URL.revokeObjectURL(url), 1000)
  })
}
</script>

<template>
  <AppLayout>
    <section class="commissions">
      <PageHeader title="Comisiones">
        <button v-if="canDownloadApproved" class="button secondary" type="button" :disabled="busy" @click="download()">
          Descargar Excel aprobado
        </button>
      </PageHeader>
      <form class="commission-card commission-period" @submit.prevent="openPeriod()">
        <div class="commission-period-fields">
          <label>Período <input v-model="month" type="month" required min="2000-01" max="2100-12" :disabled="busy" /></label>
          <label v-if="savedPeriods?.length">Historial
            <select v-model="month" :disabled="busy"><option v-for="saved in savedPeriods" :key="saved" :value="saved">{{ saved }}</option></select>
          </label>
          <button class="button secondary" type="submit" :disabled="busy">Abrir período</button>
        </div>
        <span v-if="busy && !data" class="commission-muted" role="status">Abriendo período…</span>
        <span v-if="data" class="commission-status" :data-status="data.status">{{ period }} · {{ data.status === 'Sin archivos' ? 'Pendiente de carga' : data.status }}</span>
      </form>
      <p v-if="error" class="commission-error" role="alert">{{ error }}</p>
      <template v-if="data">
        <nav v-if="data.files.length || hasResults" class="commission-tabs" aria-label="Preparación de comisiones">
          <button class="button secondary" type="button" :aria-pressed="panel === 'archivos'" @click="panel = 'archivos'">Archivos del período</button>
          <button v-if="data.files.length" class="button secondary" type="button" :aria-pressed="panel === 'metas'" @click="panel = 'metas'">Metas y tablas de comisión</button>
          <button v-if="hasResults" class="button secondary" type="button" :aria-pressed="panel === 'resultados'" @click="panel = 'resultados'">Resultados</button>
        </nav>
        <section v-show="panel === 'archivos'" class="commission-card" aria-labelledby="commission-files-title">
          <h2 id="commission-files-title">Archivos del período</h2>
          <form v-if="canPrepare && editable" class="commission-inline" @submit.prevent="upload">
            <label>Adjuntar Excel <input ref="input" type="file" accept=".xlsx" multiple @change="files = Array.from(($event.target as HTMLInputElement).files ?? [])" /></label>
            <button type="submit" class="button secondary" :disabled="busy || !files.length">{{ data.files.length ? 'Reemplazar archivos' : 'Cargar y revisar' }}</button>
          </form>
          <p v-if="!data.complete" class="commission-muted">Se requieren Cuenta 4, COM003 e Informe de Ventas y Costos. Ventas Mes se puede adjuntar para la conciliación.</p>
        </section>

        <CommissionRules v-if="data.files.length" v-show="panel === 'metas'" :key="period"
          :initial="data.settings" :editable="!!editable && canRules" :busy="busy" @save="saveRules" />

        <div v-if="panel !== 'archivos' && ((canPrepare && editable) || (canApprove && data.status === 'En revisión'))" class="commission-actions">
          <button v-if="canPrepare && editable" class="button primary" type="button" :disabled="busy || !data.complete" @click="command('calculate')">Calcular preliminar</button>
          <button v-if="canPrepare && editable && report" class="button secondary" type="button" :disabled="busy || !report.ready" @click="command('submit')">Enviar a revisión</button>
          <template v-if="canApprove && data.status === 'En revisión'">
            <button class="button secondary" type="button" :disabled="busy" @click="openDecision('return')">Devolver</button>
            <button class="button primary" type="button" :disabled="busy" @click="openDecision('approve')">Aprobar liquidación</button>
          </template>
        </div>

        <template v-if="panel === 'resultados' && report && hasResults">
          <div class="commission-totals">
            <div><span>Ventas netas</span><strong>{{ money(report.totals.reduce((sum, row) => sum + row.sales, 0)) }}</strong></div>
            <div><span>Comisión total</span><strong>{{ money(total) }}</strong></div>
            <div><span>Novedades pendientes</span><strong>{{ pending }}</strong></div>
          </div>
          <section v-if="report.totals.length" class="commission-card">
            <h2>Resumen por asesor</h2>
            <div class="commission-table">
              <table>
                <thead><tr><th>Asesor</th><th>Venta neta</th><th>Ventas Mes</th><th>Meta</th><th>Cumplimiento</th><th>Recaudado</th><th>Comisión</th><th>Comisión Jefatura</th><th v-if="canDownloadApproved">Excel</th></tr></thead>
                <tbody><tr v-for="row in report.totals" :key="row.advisor">
                  <td>{{ row.advisor }}</td><td>{{ money(row.sales) }}</td><td>{{ money(row.commercialSales) }}</td>
                  <td>{{ money(row.target) }}</td><td>{{ percent(row.attainment) }}</td><td>{{ money(row.collections) }}</td>
                  <td>{{ money(row.commission) }}</td><td>{{ money(row.chiefCommission) }}</td>
                  <td v-if="canDownloadApproved"><button class="button secondary" type="button" :disabled="busy" @click="download(row.advisor)">Descargar</button></td>
                </tr></tbody>
              </table>
            </div>
          </section>

          <section v-if="hasDetail" class="commission-card">
            <div class="commission-toolbar">
              <div class="commission-tabs" aria-label="Detalle de liquidación">
                <button v-for="option in [['facturas', 'Facturas'], ['ventas', 'Ventas'], ['novedades', 'Novedades']] as const"
                  :key="option[0]" type="button" class="button secondary" :aria-pressed="table === option[0]" @click="table = option[0]">{{ option[1] }}</button>
              </div>
              <label>Buscar <input v-model="filter" type="search" placeholder="Factura, cliente o asesor" /></label>
              <label v-if="table === 'facturas'">Estado
                <select v-model="disposition"><option value="">Todos</option><option v-for="status in [...new Set(report.lines.map(line => line.state))]" :key="status">{{ status }}</option></select>
              </label>
            </div>
            <div class="commission-table">
              <table v-if="table === 'facturas' && report.lines.length">
                <thead><tr><th>Factura</th><th>Cliente</th><th>Asesor</th><th>Línea</th><th>Pago total</th><th>Recaudado</th><th>Tasa</th><th>Comisión</th><th>Estado</th></tr></thead>
                <tbody>
                  <tr v-for="row in invoices.slice(rangeFrom, rangeTo)" :key="row.invoiceKey">
                    <td><button type="button" class="commission-link" @click="openInvoice(row)">{{ row.invoice }}</button></td>
                    <td>{{ row.customer }}</td><td>{{ row.advisor ?? '—' }}</td><td>{{ row.line ?? '—' }}</td>
                    <td>{{ labelDate(row.paidOn) }}</td><td>{{ money(row.collected) }}</td>
                    <td>{{ percent(row.rate === null ? null : row.rate / 100) }}</td><td>{{ money(row.commission + row.chiefCommission) }}</td><td>{{ row.state }}</td>
                  </tr>
                  <tr v-if="!invoices.length"><td colspan="9">No hay facturas para estos filtros.</td></tr>
                </tbody>
              </table>
              <table v-else-if="table === 'ventas' && report.sales.length">
                <thead><tr><th>Documento</th><th>Proyecto</th><th>Asesor</th><th>Débitos</th><th>Créditos</th><th>Estado</th><th>Origen</th></tr></thead>
                <tbody>
                  <tr v-for="row in sales.slice(rangeFrom, rangeTo)" :key="source(row.sale.origin)">
                    <td>{{ row.sale.type }} {{ row.sale.number }}</td><td>{{ row.sale.project }}</td><td>{{ row.advisor ?? '—' }}</td>
                    <td>{{ money(row.sale.debits) }}</td><td>{{ money(row.sale.credits) }}</td><td>{{ row.state }}</td><td>{{ source(row.sale.origin) }}</td>
                  </tr>
                  <tr v-if="!sales.length"><td colspan="7">No hay ventas para esta búsqueda.</td></tr>
                </tbody>
              </table>
              <table v-else-if="table === 'novedades' && report.reviews.length">
                <thead><tr><th>Referencia</th><th>Detalle</th><th>Estado</th><th>Acción</th></tr></thead>
                <tbody>
                  <tr v-for="row in notices.slice(rangeFrom, rangeTo)" :key="row.key">
                    <td>{{ row.kind }} · {{ row.label }}</td><td>{{ row.detail }}<small v-if="row.decision">{{ row.decision.reason }}</small></td>
                    <td>{{ row.blocking ? 'Pendiente' : 'Revisada' }}</td>
                    <td><button type="button" class="button secondary" @click="openReview(row)">Ver novedad</button></td>
                  </tr>
                  <tr v-if="!notices.length"><td colspan="4">No hay novedades para esta búsqueda.</td></tr>
                </tbody>
              </table>
              <p v-else class="commission-muted">No hay {{ table }} en este período.</p>
            </div>
            <nav v-if="maxPage > 1" class="commission-actions" aria-label="Páginas del detalle">
              <button type="button" class="button secondary" :disabled="page <= 1" @click="page--">Anterior</button>
              <span>{{ page }} de {{ maxPage }}</span>
              <button type="button" class="button secondary" :disabled="page >= maxPage" @click="page++">Siguiente</button>
            </nav>
          </section>
        </template>

      </template>
      <dialog ref="invoiceDialog" class="commission-dialog" aria-labelledby="commission-invoice-title">
        <template v-if="invoice">
          <h2 id="commission-invoice-title">Factura {{ invoice.invoice }}</h2>
          <dl class="commission-summary">
            <div><dt>Cliente</dt><dd>{{ invoice.customer }}</dd></div><div><dt>Asesor</dt><dd>{{ invoice.advisor ?? '—' }}</dd></div>
            <div><dt>Vencimiento</dt><dd>{{ labelDate(invoice.due) }}</dd></div><div><dt>Plazo</dt><dd>{{ invoice.term }} días</dd></div>
            <div><dt>Pago total</dt><dd>{{ labelDate(invoice.paidOn) }}</dd></div><div><dt>Días de mora</dt><dd>{{ invoice.daysLate ?? '—' }}</dd></div>
            <div><dt>Valor venta</dt><dd>{{ money(invoice.sale) }}</dd></div><div><dt>IVA informado</dt><dd>{{ money(invoice.tax) }}</dd></div><div><dt>Total recaudado</dt><dd>{{ money(invoice.collected) }}</dd></div>
            <div><dt>Total exigible</dt><dd>{{ money(invoice.receivable) }}</dd></div><div><dt>Saldo a facturar</dt><dd :class="{ 'commission-negative': (invoice.balance ?? 0) < 0 }">{{ money(invoice.balance) }}</dd></div>
            <div><dt>Comisión asesor</dt><dd>{{ money(invoice.commission) }}</dd></div><div><dt>Comisión Jefatura</dt><dd>{{ money(invoice.chiefCommission) }}</dd></div>
          </dl>
          <p v-if="invoice.rule">{{ invoice.rule }}</p>
          <h3>Recaudos de origen</h3>
          <ul><li v-for="receipt in invoice.receipts" :key="source(receipt.origin)">
            {{ receipt.receipt }} · {{ labelDate(receipt.collected) }} · {{ money(receipt.amount) }}
            <small>{{ receipt.receiptDetail }} · {{ source(receipt.origin) }}</small>
          </li></ul>
          <button class="button secondary" type="button" @click="invoiceDialog?.close()">Cerrar</button>
        </template>
      </dialog>
      <dialog ref="reviewDialog" class="commission-dialog" aria-labelledby="commission-review-title">
        <template v-if="selectedReview">
          <h2 id="commission-review-title">{{ selectedReview.kind }} · {{ selectedReview.label }}</h2>
          <p>{{ selectedReview.detail }}</p>
          <ul><li v-for="origin in selectedReview.origins" :key="source(origin)">{{ source(origin) }}</li></ul>
          <p v-if="error" class="commission-error" role="alert">{{ error }}</p>
          <form v-if="canPrepare && editable && actionOptions(selectedReview).length" class="commission-form" @submit.prevent="saveReview">
            <label>Resolución <select v-model="decision.action"><option v-for="option in actionOptions(selectedReview)" :key="option.id" :value="option.id">{{ option.label }}</option></select></label>
            <div v-if="['asignar', 'confirmar'].includes(decision.action)" class="commission-form-grid">
              <label>Asesor <input v-model.trim="decision.advisor" :required="decision.action === 'asignar'" maxlength="160" /></label>
              <label>Línea <input v-model.trim="decision.line" maxlength="120" /></label>
            </div>
            <div v-if="decision.action === 'confirmar'" class="commission-form-grid">
              <label>Condición <select v-model="decision.credit">
                <option :value="undefined">Según el Excel</option><option :value="false">Contado</option><option :value="true">Crédito</option>
              </select></label>
              <label>Total exigible <input v-model.number="decision.receivable" type="number" min="0.01" step="0.01" /></label>
              <label>Recaudo ajustado <input v-model.number="decision.adjustedCollection" type="number" min="0" step="0.01" /></label>
              <label>Fecha de pago total si ajustas el recaudo <input v-model="decision.settledOn" type="date" /></label>
            </div>
            <label>Motivo <textarea v-model.trim="decision.reason" required maxlength="1000" rows="3" /></label>
            <button type="submit" class="button primary" :disabled="busy">Guardar revisión</button>
          </form>
          <button type="button" class="button secondary" @click="reviewDialog?.close()">Cerrar</button>
        </template>
      </dialog>
      <dialog ref="approvalDialog" class="commission-dialog" aria-labelledby="commission-approval-title">
        <h2 id="commission-approval-title">{{ approval === 'approve' ? 'Aprobar liquidación' : 'Devolver liquidación' }}</h2>
        <form class="commission-form" @submit.prevent="command(approval, observation)">
          <p v-if="error" class="commission-error" role="alert">{{ error }}</p>
          <p v-if="approval === 'approve'">{{ period }} · {{ money(total) }}</p>
          <label v-else>Observación <textarea v-model.trim="observation" required maxlength="1000" rows="3" /></label>
          <div class="commission-actions">
            <button class="button secondary" type="button" @click="approvalDialog?.close()">Cancelar</button>
            <button class="button primary" type="submit" :disabled="busy">{{ approval === 'approve' ? 'Confirmar aprobación' : 'Devolver con observación' }}</button>
          </div>
        </form>
      </dialog>
    </section>
  </AppLayout>
</template>
