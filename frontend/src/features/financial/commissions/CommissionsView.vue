<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ApiError } from '../../../api/httpClient'
import PageHeader from '../../../components/PageHeader.vue'
import AppLayout from '../../../layouts/AppLayout.vue'
import { useAuthStore } from '../../../stores/auth'
import { commissionReviewChanged, commissions, monthLabel, periodLabel, type Decision, type Invoice, type Origin, type Period, type Review, type Settings, type UploadPreview } from './commissions'
import { displayAdvisor } from './commissionPresets'
import CommissionRules from './CommissionRules.vue'
import CommissionShareDialog from './CommissionShareDialog.vue'
import './commissions.css'

const auth = useAuthStore()
const route = useRoute()
const router = useRouter()
const linkedMonth = computed(() => {
  const month = route.query.periodo
  return typeof month === 'string' && /^(20\d{2}|2100)-(0[1-9]|1[0-2])$/.test(month) ? month : ''
})
const canPrepare = computed(() => auth.hasPermission('financial.commissions.prepare'))
const canRules = computed(() => auth.hasPermission('financial.commissions.rules'))
const canApprove = computed(() => auth.hasPermission('financial.commissions.approve'))
const canExport = computed(() => auth.hasPermission('financial.commissions.export'))
const workspace = ref<'nueva' | 'guardadas'>('guardadas')
const savedMonth = ref('')
const savedPeriods = ref<string[] | null>(null)
const savedYear = ref('')
const years = computed(() => [...new Set((savedPeriods.value ?? []).map(month => month.slice(0, 4)))])
const monthsInYear = computed(() => (savedPeriods.value ?? []).filter(month => month.startsWith(savedYear.value + '-')))
const data = ref<Period | null>(null)
const detailsOpen = ref(false)
const rulesDirty = ref(false)
const feedback = ref('')
const busy = ref(false)
const error = ref('')
const input = ref<HTMLInputElement>()
const files = ref<File[]>([])
const uploadStep = ref<'preview' | 'save'>()
const uploadPreview = ref<UploadPreview>()
const uploadFeedback = ref<{ success: boolean; message: string }>()
const advisorSuggestions = ref<string[]>([])
const panel = ref<'metas' | 'resultados'>('metas')
const filter = ref('')
const disposition = ref('')
const table = ref<'resumen' | 'facturas' | 'ventas' | 'novedades'>('resumen')
const page = ref(1)
const size = 35
const report = computed(() => data.value?.calculation)
const hasDetail = computed(() => Boolean(report.value?.lines.length || report.value?.sales.length || report.value?.reviews.length))
const hasResults = computed(() => report.value != null)
const canDownloadApproved = computed(() => Boolean(report.value && canExport.value && data.value?.status === 'Aprobada'))
const editable = computed(() => data.value && ['Sin archivos', 'Borrador', 'Devuelta'].includes(data.value.status))
const period = computed(() => data.value?.month.slice(0, 7) ?? '')
const previewCanSave = computed(() => uploadPreview.value && ['Sin archivos', 'Borrador', 'Devuelta'].includes(uploadPreview.value.status))
const advisorSuggestionPeriod = computed(() => detailsOpen.value && panel.value === 'metas' && canRules.value && editable.value ? period.value : '')
const selectedReview = ref<Review>()
const reviewDialog = ref<HTMLDialogElement>()
const decision = ref<Decision>({ key: '', action: '', reason: '' })
const invoiceDialog = ref<HTMLDialogElement>()
const invoice = ref<Invoice>()
const approvalDialog = ref<HTMLDialogElement>()
const approval = ref<'approve' | 'return'>('approve')
const observation = ref('')
const shareDialog = ref<InstanceType<typeof CommissionShareDialog>>()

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
watch(years, (choices) => { if (!choices.includes(savedYear.value)) savedYear.value = choices[0] ?? '' })
watch([advisorSuggestionPeriod, () => data.value?.version], async ([month], _, onCleanup) => {
  advisorSuggestions.value = []
  if (!month) return
  const request = new AbortController()
  onCleanup(() => request.abort())
  try {
    const names = await commissions.advisorSuggestions(month, request.signal)
    if (!request.signal.aborted) advisorSuggestions.value = names
  } catch {
    // Advisors can still be configured manually if suggestions are unavailable.
  }
})

async function run(action: () => Promise<void>, errorMessage?: (cause: unknown) => string) {
  if (busy.value) return
  busy.value = true
  error.value = ''
  try { await action() } catch (cause) {
    error.value = errorMessage?.(cause) ?? (cause instanceof Error ? cause.message : 'No fue posible completar la operación.')
  } finally { busy.value = false }
}
function loadPeriods() {
  return run(async () => { savedPeriods.value = await commissions.periods() })
}
function showWorkspace(view: 'nueva' | 'guardadas') {
  if (workspace.value === view) return
  if (view === 'nueva') clearPeriodLink()
  workspace.value = view
  detailsOpen.value = false
  feedback.value = ''
  resetSelectedFiles()
  uploadPreview.value = undefined
  uploadFeedback.value = undefined
  error.value = ''
  if (view === 'guardadas' && savedPeriods.value === null) loadPeriods()
}
function clearPeriodLink() {
  if (linkedMonth.value) void router.replace({ query: { ...route.query, periodo: undefined } })
}
function selectSavedPeriod(month: string) {
  clearPeriodLink()
  void openSavedPeriod(month)
}
function selectYear(year: string) {
  savedYear.value = year
  selectSavedPeriod('')
}
function openDetails() {
  detailsOpen.value = true
  panel.value = 'metas'
  feedback.value = ''
}
function closeDetails() {
  clearPeriodLink()
  detailsOpen.value = false
  feedback.value = ''
}
function openSavedPeriod(month: string, showResults = false) {
  savedMonth.value = month
  if (month) savedYear.value = month.slice(0, 4)
  detailsOpen.value = false
  rulesDirty.value = false
  feedback.value = ''
  uploadFeedback.value = undefined
  error.value = ''
  data.value = null
  if (!month) return
  return run(async () => {
    if (showResults && savedPeriods.value === null) savedPeriods.value = await commissions.periods()
    if (showResults && !savedPeriods.value?.includes(month)) {
      savedMonth.value = ''
      error.value = 'Este período ya no está disponible.'
      return
    }
    data.value = await commissions.period(month)
    detailsOpen.value = showResults
    panel.value = showResults && hasResults.value ? 'resultados' : 'metas'
    table.value = 'resumen'
    page.value = 1
  }, (cause) => cause instanceof ApiError && cause.status < 500
    ? cause.message
    : 'No fue posible abrir el período. Inténtalo de nuevo.')
}
let openedLink = ''
watch([linkedMonth, busy], ([month, loading]) => {
  if (!month) openedLink = ''
  if (!month || loading || openedLink === month) return
  openedLink = month
  workspace.value = 'guardadas'
  void openSavedPeriod(month, true)
}, { immediate: true })
onMounted(() => { if (!linkedMonth.value) void loadPeriods() })

function update(next: Period) {
  data.value = next
  if (panel.value === 'resultados' && !hasResults.value) panel.value = 'metas'
}
function resetSelectedFiles() {
  files.value = []
  if (input.value) input.value.value = ''
}
function selectFiles(event: Event) {
  files.value = Array.from((event.target as HTMLInputElement).files ?? [])
  uploadPreview.value = undefined
  uploadFeedback.value = undefined
}
function uploadErrorMessage(cause: unknown) {
  if (cause instanceof ApiError && cause.status === 413) {
    return 'Los Excel superan el tamaño permitido. El máximo es de 10 MB por archivo y 20 MB en total.'
  }
  if (cause instanceof ApiError && cause.status < 500) return cause.message
  return 'No se pudieron cargar los archivos. Vuelve a intentarlo.'
}
function previewUpload() {
  if (files.value.length === 0) return
  return run(async () => {
    uploadStep.value = 'preview'
    uploadFeedback.value = undefined
    uploadPreview.value = undefined
    try {
      uploadPreview.value = await commissions.previewUpload(files.value)
    } catch (cause) {
      uploadFeedback.value = { success: false, message: uploadErrorMessage(cause) }
    } finally {
      uploadStep.value = undefined
    }
  })
}
function confirmUpload() {
  const preview = uploadPreview.value
  if (!preview || !previewCanSave.value || files.value.length === 0) return
  return run(async () => {
    uploadStep.value = 'save'
    uploadFeedback.value = undefined
    try {
      const next = await commissions.upload(preview, files.value)
      update(next)
      const targetMonth = next.month.slice(0, 7)
      const history = savedPeriods.value
      if (history && !history.includes(targetMonth)) savedPeriods.value = [targetMonth, ...history].sort().reverse()
      resetSelectedFiles()
      uploadPreview.value = undefined
      savedMonth.value = targetMonth
      savedYear.value = targetMonth.slice(0, 4)
      panel.value = 'metas'
      detailsOpen.value = false
      rulesDirty.value = false
      page.value = 1
      workspace.value = 'guardadas'
      uploadFeedback.value = {
        success: true,
        message: next.version === preview.version
          ? `Estos archivos ya estaban cargados para el período del ${periodLabel(targetMonth)}.`
          : preview.exists
            ? `Datos actualizados del ${labelDate(preview.firstDay)} al ${labelDate(preview.lastDay)}.`
            : `Archivos cargados para el período del ${periodLabel(targetMonth)}.`,
      }
    } catch (cause) {
      if (cause instanceof ApiError && cause.status === 409) uploadPreview.value = undefined
      uploadFeedback.value = { success: false, message: uploadErrorMessage(cause) }
    } finally {
      uploadStep.value = undefined
    }
  })
}
function saveRules(settings: Settings) {
  if (!data.value) return
  const current = data.value
  return run(async () => {
    const next = await commissions.rules(period.value, current.version, settings)
    update(next)
    rulesDirty.value = false
    feedback.value = next.complete
      ? 'Metas y tablas guardadas. Ya puedes calcular el preliminar.'
      : 'Metas y tablas guardadas.'
  })
}
function command(action: 'calculate' | 'submit' | 'approve' | 'return', reason?: string) {
  if (!data.value) return
  const current = data.value
  return run(async () => {
    update(await commissions.command(period.value, current.version, action, reason))
    if (action !== 'calculate') window.dispatchEvent(new Event(commissionReviewChanged))
    if (action === 'calculate') { panel.value = 'resultados'; table.value = 'resumen'; feedback.value = '' }
    if (action === 'submit') feedback.value = 'Liquidación enviada a Jefatura Comercial en el portal.'
    if (action === 'approve') feedback.value = 'Liquidación aprobada.'
    if (action === 'return') feedback.value = 'Liquidación devuelta con observación.'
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
function download() {
  if (!canDownloadApproved.value) return
  return run(async () => {
    const blob = await commissions.excel(period.value)
    if (!blob.size) throw new Error('El Excel aprobado está vacío.')
    const url = URL.createObjectURL(blob)
    const link = document.createElement('a')
    link.href = url
    link.download = 'Comisiones-' + period.value + '.xlsx'
    document.body.append(link)
    link.click()
    link.remove()
    setTimeout(() => URL.revokeObjectURL(url), 30_000)
  })
}
</script>

<template>
  <AppLayout>
    <section class="commissions">
      <button v-if="detailsOpen || workspace === 'nueva'" class="commission-link commission-back" type="button" :disabled="busy"
        @click="workspace === 'nueva' ? showWorkspace('guardadas') : closeDetails()">‹ Liquidaciones guardadas</button>
      <PageHeader :title="detailsOpen && period ? monthLabel(period) : workspace === 'nueva' ? 'Nueva liquidación' : 'Comisiones'">
        <button v-if="workspace === 'guardadas' && !detailsOpen && canPrepare" class="button primary" type="button" :disabled="busy"
          @click="showWorkspace('nueva')">+ Nueva liquidación</button>
        <button v-if="detailsOpen && canDownloadApproved" class="button primary" type="button" :disabled="busy" @click="download()">
          Descargar Excel aprobado
        </button>
      </PageHeader>

      <p v-if="error" class="commission-error" role="alert">{{ error }}</p>
      <section v-if="workspace === 'nueva' && canPrepare" class="commission-card" aria-labelledby="commission-import-title">
        <h2 id="commission-import-title">Archivos de la liquidación</h2>
        <div class="commission-upload">
          <div class="commission-inline commission-upload-field">
            <label>Adjuntar Excel
              <input ref="input" type="file" accept=".xlsx" multiple :disabled="busy" @change="selectFiles" />
            </label>
            <button type="button" class="button secondary" :disabled="busy || !files.length" @click="previewUpload">
              {{ uploadStep === 'preview' ? 'Revisando archivos…' : 'Revisar archivos' }}
            </button>
          </div>
          <ul v-if="files.length" class="commission-file-list" aria-label="Archivos seleccionados">
            <li v-for="(file, index) in files" :key="index">{{ file.name }}</li>
          </ul>
          <div v-if="uploadPreview" class="commission-import-preview">
            <p role="status">Período detectado <strong>{{ periodLabel(uploadPreview.month) }}</strong></p>
            <div class="commission-totals commission-preview-data">
              <div><span>Días de la carga</span><strong>{{ labelDate(uploadPreview.firstDay) }} al {{ labelDate(uploadPreview.lastDay) }}</strong></div>
              <div><span>Movimientos de venta</span><strong>{{ uploadPreview.salesCount }}</strong></div>
              <div><span>Recaudos del período</span><strong>{{ uploadPreview.receiptCount }}</strong></div>
            </div>
            <p v-if="!previewCanSave" class="commission-muted">La liquidación está {{ uploadPreview.status.toLowerCase() }}. Ábrela en Liquidaciones guardadas.</p>
            <p v-else-if="uploadPreview.exists" class="commission-muted">Se actualizarán esos días y se conservarán los demás.</p>
            <button v-if="previewCanSave" class="button primary" type="button" :disabled="busy" @click="confirmUpload">
              {{ uploadStep === 'save' ? 'Guardando archivos…' : uploadPreview.exists ? 'Actualizar liquidación' : 'Guardar liquidación' }}
            </button>
          </div>
          <p v-if="uploadFeedback && !uploadFeedback.success" class="commission-error" role="alert">{{ uploadFeedback.message }}</p>
        </div>
      </section>

      <section v-if="workspace === 'guardadas' && !detailsOpen" class="commission-card commission-form" aria-labelledby="commission-saved-title">
        <h2 id="commission-saved-title">Liquidaciones guardadas</h2>
        <div v-if="savedPeriods?.length" class="commission-inline">
          <label class="commission-saved-year">Año
            <select :value="savedYear" :disabled="busy" @change="selectYear(($event.target as HTMLSelectElement).value)">
              <option v-for="year in years" :key="year">{{ year }}</option>
            </select>
          </label>
          <label class="commission-saved-month">Mes
            <select :value="savedMonth" :disabled="busy" @change="selectSavedPeriod(($event.target as HTMLSelectElement).value)">
              <option value="">Selecciona un mes</option>
              <option v-for="saved in monthsInYear" :key="saved" :value="saved">{{ monthLabel(saved).split(' de ')[0] }}</option>
            </select>
          </label>
        </div>
        <p v-else-if="savedPeriods" class="commission-muted">No hay liquidaciones guardadas.</p>
        <button v-else-if="!busy" class="button secondary" type="button" @click="loadPeriods">Volver a consultar</button>
        <p v-if="busy && !data" class="commission-muted" role="status">Consultando liquidaciones…</p>
        <button v-if="savedMonth && !data && !busy" class="button secondary" type="button" @click="openSavedPeriod(savedMonth, linkedMonth === savedMonth)">Volver a abrir</button>
        <template v-if="data">
          <button class="commission-entry" type="button" :disabled="busy" @click="openDetails">
            <span class="commission-file-glyph" aria-hidden="true">XLSX</span>
            <span><strong>Liquidación de {{ monthLabel(period).toLowerCase() }}</strong>
              <small>{{ periodLabel(period) }} · {{ data.files.length }} Excel guardados</small></span>
            <span class="commission-entry-arrow" aria-hidden="true">→</span>
          </button>
          <ul v-if="data.files.length" class="commission-file-list" aria-label="Archivos del período">
            <li v-for="file in data.files" :key="file.id">{{ file.name }}</li>
          </ul>
        </template>
      </section>
      <p v-if="workspace === 'guardadas' && uploadFeedback?.success" class="commission-upload-success" role="status">{{ uploadFeedback.message }}</p>
      <template v-if="workspace === 'guardadas' && detailsOpen && data">
        <p class="commission-muted commission-period-range">{{ periodLabel(period) }}</p>
        <nav v-if="data.files.length || hasResults" class="commission-tabs" aria-label="Preparación de comisiones">
          <button v-if="data.files.length" type="button" :aria-pressed="panel === 'metas'" @click="panel = 'metas'">Metas y tablas de comisión</button>
          <button v-if="hasResults" type="button" :aria-pressed="panel === 'resultados'" @click="panel = 'resultados'">Resultados</button>
        </nav>

        <CommissionRules v-if="data.files.length" v-show="panel === 'metas'" :key="period"
          :initial="data.settings" :suggestions="advisorSuggestions" :editable="!!editable && canRules" :busy="busy"
          @dirty="rulesDirty = true; feedback = ''" @save="saveRules" />
        <p v-if="feedback" class="commission-upload-success" role="status">{{ feedback }}</p>
        <div v-if="panel === 'metas' && canPrepare && editable" class="commission-calculate">
          <button class="button primary" type="button" :disabled="busy || !data.complete || !data.settings.advisors.length || rulesDirty"
            @click="command('calculate')">Calcular preliminar</button>
        </div>

        <template v-if="panel === 'resultados' && report && hasResults">
          <div class="commission-totals">
            <div><span>Ventas netas</span><strong>{{ money(report.totals.reduce((sum, row) => sum + row.sales, 0)) }}</strong></div>
            <div><span>Comisión total</span><strong>{{ money(total) }}</strong></div>
            <div><span>Novedades pendientes</span><strong>{{ pending }}</strong></div>
          </div>
          <nav class="commission-tabs" aria-label="Detalle de liquidación">
            <button v-for="option in [['resumen', 'Resumen por asesor'], ['facturas', 'Facturas'], ['ventas', 'Ventas'], ['novedades', 'Novedades']] as const"
              :key="option[0]" type="button" :aria-pressed="table === option[0]" @click="table = option[0]">{{ option[1] }}</button>
          </nav>
          <section v-if="table === 'resumen'" class="commission-card">
            <h2>Resumen por asesor</h2>
            <div class="commission-table">
              <table>
                <thead><tr><th>Asesor</th><th>Venta neta</th><th>Ventas Mes</th><th>Meta</th><th>Cumplimiento</th><th>Recaudado</th><th>Comisión</th><th>Comisión Jefatura</th></tr></thead>
                <tbody><tr v-for="row in report.totals" :key="row.advisor">
                  <td>{{ displayAdvisor(row.advisor) }}</td><td>{{ money(row.sales) }}</td><td>{{ money(row.commercialSales) }}</td>
                  <td>{{ money(row.target) }}</td><td>{{ percent(row.attainment) }}</td><td>{{ money(row.collections) }}</td>
                  <td>{{ money(row.commission) }}</td><td>{{ money(row.chiefCommission) }}</td>
                </tr></tbody>
              </table>
            </div>
          </section>

          <section v-else-if="hasDetail" class="commission-card">
            <div class="commission-toolbar">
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
                    <td>{{ row.customer }}</td><td>{{ row.advisor ? displayAdvisor(row.advisor) : '—' }}</td><td>{{ row.line ?? '—' }}</td>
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
          <p v-else class="commission-card commission-muted">Sin registros en esta consulta.</p>
          <p v-if="pending && canPrepare && editable" class="commission-warning">
            Resuelve las novedades pendientes para enviar la liquidación a Jefatura Comercial.
          </p>
          <div class="commission-actions commission-result-actions">
            <button v-if="canPrepare && editable" class="button primary" type="button"
              :disabled="busy || !report.ready || rulesDirty" @click="command('submit')">Enviar a revisión</button>
            <template v-if="canApprove && data.status === 'En revisión'">
              <button class="button secondary" type="button" :disabled="busy" @click="openDecision('return')">Devolver con observación</button>
              <button class="button primary" type="button" :disabled="busy" @click="openDecision('approve')">Aprobar liquidación</button>
            </template>
            <button v-if="canApprove && data.status === 'Aprobada'" class="button secondary" type="button"
              :disabled="busy" @click="shareDialog?.open()">Enviar resultados a asesores</button>
            <CommissionShareDialog v-if="canApprove && data.status === 'Aprobada'" ref="shareDialog" :month="period" :version="data.version" />
          </div>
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
