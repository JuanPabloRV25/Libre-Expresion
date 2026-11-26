<script setup lang="ts">
import { computed, ref, shallowRef, useTemplateRef, watch } from 'vue'
import { ArrowRight, FileSpreadsheet } from '@lucide/vue'
import { useRoute } from 'vue-router'
import AppLayout from '../../../layouts/AppLayout.vue'
import PageHeader from '../../../components/PageHeader.vue'
import { useAuthStore } from '../../../stores/auth'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import CarteraAdvisors from './CarteraAdvisors.vue'
import CarteraCommunications from './CarteraCommunications.vue'
import CarteraMail from './CarteraMail.vue'
import CarteraTracking from './CarteraTracking.vue'
import { activity, collectionStatuses, type MailTarget } from './activity'
import { bandLabels, cartera, dateLabel, errorText, fold, money, percent, saveFile, totals,
  type Adjustment, type Advisor, type Cut, type Preview, type Row } from './cartera'
import './cartera.css'

const auth = useAuthStore()
const route = useRoute()
const props = defineProps<{ cutId?: string }>()
const canImport = computed(() => auth.hasPermission('financial.cartera.import'))
const canExport = computed(() => auth.hasPermission('financial.cartera.export'))
const canCommunicate = computed(() => auth.hasPermission('financial.cartera.communications'))
const canTrack = computed(() => auth.hasPermission('financial.cartera.collections'))
const canManage = computed(() => auth.hasPermission('financial.cartera.advisors') &&
  auth.activeRoles.some(role => role.name === 'Superadmin' || role.name === 'Administrador'))
const advisorsPanel = useTemplateRef('advisorsPanel')
const detail = useTemplateRef('detail')
const mail = useTemplateRef('mail')
const selected = shallowRef<Row | null>(null)
const file = shallowRef<File | null>(null)
const cuts = shallowRef<Cut[]>([])
const recentCut = shallowRef<Cut | null>(null)
const advisors = shallowRef<Advisor[]>([])
const report = shallowRef<{ cut: Cut; rows: Row[] } | null>(null)
const preview = shallowRef<Preview | null>(null)
const adjustments = shallowRef<Record<number, Adjustment>>({})
const uploadOpen = ref(false)
const busy = ref(false)
const error = ref('')
const search = ref('')
const advisorId = ref('')
const minAge = ref<number | ''>('')
const maxAge = ref<number | ''>('')
const pending = ref(false)
const tab = ref<'detalle' | 'resumen' | 'comunicaciones'>('detalle')
const stateFilter = ref('')
const statuses = shallowRef<Record<number, string>>({})
const page = ref(1)
const historyPage = ref(1)
const historyBatch = ref(0)
const historyEnd = ref<number>()
const cutsBatchSize = 50
const cutsPageSize = 10
const newAdvisor = ref('')
const reason = ref('')
const date = computed(() => preview.value?.cutDate ?? report.value?.cut.cutDate)
const historyOffset = computed(() => ((historyPage.value - 1) * cutsPageSize) % cutsBatchSize)
const moreCuts = computed(() => historyPage.value !== historyEnd.value &&
  (historyOffset.value + cutsPageSize < cuts.value.length || cuts.value.length === cutsBatchSize))
const visibleCuts = computed(() => {
  const listed = cuts.value.slice(historyOffset.value, historyOffset.value + cutsPageSize)
  const recent = historyPage.value === 1 ? recentCut.value : null
  return recent ? [recent, ...listed.filter(cut => cut.id !== recent.id)] : listed
})
const repeatedCutKeys = computed(() => {
  const seen = new Set<string>()
  const repeated = new Set<string>()
  const current = recentCut.value
  const matching = current ? [current, ...cuts.value.filter(cut => cut.id !== current.id)] : cuts.value
  for (const cut of matching) {
    const key = cutKey(cut)
    if (seen.has(key)) repeated.add(key)
    seen.add(key)
  }
  return repeated
})
const all = computed(() => (preview.value?.rows ?? report.value?.rows ?? []).map(row => {
  const edit = preview.value && adjustments.value[row.id]
  const advisor = edit && advisors.value.find(item => item.id === edit.advisorId)
  return edit && advisor ? { ...row, advisorId: advisor.id, advisor: advisor.name,
    advisorPending: false, adjustmentReason: edit.reason } : row
}))
function documentKey(row: Row) {
  return JSON.stringify([row.company, row.documentClass, row.documentType, row.number, row.installment, row.nit])
}
const positiveOverdue = computed(() => {
  const sums = new Map<string, number>()
  if (route.query.indicador !== 'documentos') return sums
  for (const row of all.value) {
    if (row.age <= 0) continue
    const key = documentKey(row)
    sums.set(key, (sums.get(key) ?? 0) + row.overdue)
  }
  return sums
})
const band = computed(() => typeof route.query.tramo === 'string' && /^[0-6]$/.test(route.query.tramo) ? Number(route.query.tramo) : null)
const metricFilter = computed(() => band.value !== null || Boolean(route.query.indicador || route.query.nit || route.query.ejecutivo))
const stateOf = (row: Row) => statuses.value[row.id] ?? collectionStatuses[0]
const filtered = computed(() => {
  const query = fold(search.value)
  return all.value.filter(row => (!query || [row.number, row.nit, row.client].some(value => fold(value).includes(query))) &&
    (!advisorId.value || row.advisorId === advisorId.value) &&
    (minAge.value === '' || row.age >= minAge.value) && (maxAge.value === '' || row.age <= maxAge.value) &&
    (!pending.value || row.advisorPending || row.bandPending) &&
    (!stateFilter.value || stateOf(row) === stateFilter.value) &&
    (!route.query.nit || row.nit === route.query.nit) &&
    (!route.query.ejecutivo || (row.advisorId ?? 'sin-asignar') === route.query.ejecutivo) &&
    (band.value === null || (row.bands[band.value] ?? 0) !== 0) &&
    (route.query.indicador !== 'vencida' || row.overdue !== 0) &&
    (route.query.indicador !== 'documentos' || (row.age > 0 && (positiveOverdue.value.get(documentKey(row)) ?? 0) > 0)))
})
const pageRows = computed(() => filtered.value.slice((page.value - 1) * 10, page.value * 10))
const cutTotals = computed(() => totals(all.value))
const filteredTotals = computed(() => totals(filtered.value))
const summary = computed(() => {
  const groups = new Map<string | null, Row[]>()
  for (const row of filtered.value) {
    const group = groups.get(row.advisorId) ?? []
    group.push(row)
    groups.set(row.advisorId, group)
  }
  return [...groups].map(([id, rows]) => ({ id, name: rows[0]?.advisor ?? 'Por asignar', ...totals(rows) }))
    .sort((a, b) => a.name.localeCompare(b.name, 'es'))
})

watch([search, advisorId, minAge, maxAge, pending, stateFilter, preview, report, adjustments], () => { page.value = 1 })

async function run(action: () => Promise<void>, signal?: AbortSignal) {
  busy.value = true
  error.value = ''
  try { await action() }
  catch (failure) { if (!signal?.aborted) error.value = errorText(failure) }
  finally { if (!signal?.aborted) busy.value = false }
}

function cutKey(cut: Cut) {
  return cut.cutDate + '\n' + cut.sourceName
}

async function loadHistory(nextPage = 1, signal?: AbortSignal) {
  const batch = Math.floor(((nextPage - 1) * cutsPageSize) / cutsBatchSize) + 1
  if (batch !== historyBatch.value) {
    const loaded = await cartera.cuts(batch, signal)
    if (signal?.aborted) return
    if (!loaded.length && nextPage > 1) {
      historyEnd.value = nextPage - 1
      return
    }
    cuts.value = loaded
    historyBatch.value = batch
  }
  historyPage.value = nextPage
}

function changeHistoryPage(nextPage: number) {
  recentCut.value = null
  void run(() => loadHistory(nextPage))
}

async function loadAdvisors(signal?: AbortSignal) {
  const loaded = await cartera.advisors(false, signal)
  if (signal?.aborted) return
  advisors.value = loaded
  if (!advisors.value.some(item => item.id === advisorId.value)) advisorId.value = ''
}

function resetFilters() {
  search.value = ''
  advisorId.value = ''
  minAge.value = ''
  maxAge.value = ''
  pending.value = false
  stateFilter.value = ''
  tab.value = 'detalle'
}

function cancel() {
  file.value = null
  preview.value = null
  adjustments.value = {}
  uploadOpen.value = false
  resetFilters()
}

function beginUpload() {
  uploadOpen.value = true
  void run(() => loadAdvisors())
}

async function loadStatuses(id: string, signal?: AbortSignal) {
  const values = await activity.statuses(id, signal)
  if (!signal?.aborted && props.cutId === id) statuses.value = Object.fromEntries(values.map(row => [row.rowId, row.status]))
}

watch([() => props.cutId, () => route.query], ([id], _, onCleanup) => {
  const controller = new AbortController()
  const signal = controller.signal
  onCleanup(() => controller.abort())
  report.value = null
  statuses.value = {}
  selected.value = null
  detail.value?.close()
  cancel()
  if (!id) {
    void run(() => loadHistory(historyPage.value, signal), signal)
    return
  }
  void run(async () => {
    const [loaded] = await Promise.all([cartera.cut(id, signal), loadAdvisors(signal), loadStatuses(id, signal)])
    if (!signal.aborted) {
      report.value = loaded
      if (route.query.vista === 'comunicaciones' && canCommunicate.value) tab.value = 'comunicaciones'
    }
  }, signal)
}, { immediate: true })

function chooseFile(event: Event) {
  file.value = (event.target as HTMLInputElement).files?.[0] ?? null
  preview.value = null
  adjustments.value = {}
}

function prepare() {
  const input = file.value
  if (!input) return
  void run(async () => {
    preview.value = await cartera.preview(input)
    resetFilters()
  })
}

function confirm() {
  const input = file.value
  const draft = preview.value
  if (!input || !draft) return
  void run(async () => {
    const cut = await cartera.confirm(input, draft.fingerprint, Object.values(adjustments.value))
    recentCut.value = cut
    historyPage.value = 1
    historyBatch.value = 0
    historyEnd.value = undefined
    cancel()
    await loadHistory()
  })
}

function openRow(row: Row) {
  selected.value = row
  newAdvisor.value = row.advisorId && advisors.value.some(item => item.id === row.advisorId) ? row.advisorId : ''
  reason.value = row.adjustmentReason ?? ''
  detail.value?.showModal()
}

function correct() {
  if (!selected.value || !newAdvisor.value || !reason.value.trim()) return
  const rowId = selected.value.id
  adjustments.value = { ...adjustments.value, [rowId]: { rowId, advisorId: newAdvisor.value, reason: reason.value.trim() } }
  detail.value?.close()
}

function download(title: string, params: Record<string, string> = {}) {
  const cut = report.value?.cut
  if (!cut || preview.value) return
  void run(async () => saveFile(await cartera.excel(cut.id, params), `${title} ${cut.cutDate}.xlsx`))
}

function prepareMail(target: MailTarget) {
  detail.value?.close()
  void mail.value?.open(target)
}

function afterDetailClose() {
  if (!detail.value?.open) selected.value = null
}
</script>

<template>
  <AppLayout>
    <section class="cartera">
      <PageHeader :title="cutId ? 'Informe de cartera' : 'Cartera'">
        <RouterLink v-if="cutId" class="button secondary" :to="{ name: 'cartera' }">Volver a Cartera</RouterLink>
        <RouterLink v-if="!uploadOpen" class="button secondary" :to="{ name: 'cartera-metrics', query: cutId ? { corte: cutId } : {} }">Indicadores</RouterLink>
        <button v-if="cutId && report && canExport" type="button" class="button secondary" :disabled="busy" @click="download('Informe de cartera')">Descargar informe</button>
        <button v-if="!cutId && canManage" type="button" class="button secondary" @click="advisorsPanel?.open()">Asesores</button>
        <button v-if="!cutId && canImport && !uploadOpen" type="button" class="button primary" :disabled="busy" @click="beginUpload">Nuevo corte</button>
      </PageHeader>
      <p v-if="error" class="cartera-error" role="alert">{{ error }}</p>
      <form v-if="uploadOpen" class="cartera-bar cartera-surface" @submit.prevent="prepare">
        <label>Excel de Manager<input type="file" accept=".xlsx" :disabled="busy" @change="chooseFile" /></label>
        <button type="submit" class="button secondary" :disabled="busy || !file">Vista previa</button>
        <button v-if="preview" type="button" class="button primary" :disabled="busy" @click="confirm">Confirmar corte</button>
        <button type="button" class="button secondary" :disabled="busy" @click="cancel">Cancelar</button>
      </form>
      <section v-if="!cutId && !uploadOpen" class="cartera-cut-list" aria-labelledby="cartera-cuts" :aria-busy="busy">
        <header><h2 id="cartera-cuts">Cortes guardados</h2></header>
        <RouterLink v-for="cut in visibleCuts" :key="cut.id" class="cartera-cut"
          :to="{ name: 'cartera-cut', params: { cutId: cut.id } }">
          <span class="cartera-cut-icon"><FileSpreadsheet :size="20" aria-hidden="true" /></span>
          <span>
            <strong><time :datetime="cut.cutDate">{{ dateLabel(cut.cutDate) }}</time></strong>
            <span>{{ cut.sourceName }}</span>
            <small v-if="repeatedCutKeys.has(cutKey(cut))"><time :datetime="cut.createdAt">{{ new Date(cut.createdAt).toLocaleString('es-CO', { timeZone: 'America/Bogota' }) }}</time></small>
          </span>
          <ArrowRight :size="18" aria-hidden="true" />
        </RouterLink>
        <p v-if="!busy && !error && !visibleCuts.length" class="cartera-cut-empty">Sin cortes guardados</p>
        <nav v-if="historyPage > 1 || moreCuts" class="rw-pagination" aria-label="Páginas de cortes">
          <button type="button" class="button secondary" :disabled="busy || historyPage <= 1" @click="changeHistoryPage(historyPage - 1)">Anterior</button>
          <span>Página {{ historyPage }}</span>
          <button type="button" class="button secondary" :disabled="busy || !moreCuts" @click="changeHistoryPage(historyPage + 1)">Siguiente</button>
        </nav>
      </section>
      <div v-if="date" class="cartera-surface cartera-report-surface">
        <header class="cartera-bar">
          <h2>{{ preview ? 'Vista previa · ' : '' }}{{ dateLabel(date) }}</h2>
          <button type="button" class="button secondary" :aria-pressed="tab === 'detalle'" @click="tab = 'detalle'">Detalle</button>
          <button type="button" class="button secondary" :aria-pressed="tab === 'resumen'" @click="tab = 'resumen'">Resumen por asesor</button>
          <button v-if="report && canCommunicate" type="button" class="button secondary" :aria-pressed="tab === 'comunicaciones'"
            @click="tab = 'comunicaciones'">Comunicaciones</button>
        </header>
        <CarteraCommunications v-if="tab === 'comunicaciones' && report && canCommunicate" :key="report.cut.id" :cut-id="report.cut.id" />
        <template v-else>
        <div class="cartera-bar cartera-filters">
          <label>Buscar<input v-model="search" type="search" placeholder="Factura, NIT o cliente" /></label>
          <label>Asesor<select v-model="advisorId"><option value="">Todos</option><option v-for="item in advisors" :key="item.id" :value="item.id">{{ item.name }}</option></select></label>
          <label>Edad desde<input v-model.number="minAge" type="number" /></label>
          <label>Edad hasta<input v-model.number="maxAge" type="number" /></label>
          <label v-if="report">Estado<select v-model="stateFilter"><option value="">Todos</option><option v-for="item in collectionStatuses" :key="item">{{ item }}</option></select></label>
          <label v-if="preview" class="cartera-check"><input v-model="pending" type="checkbox" /> Por revisar</label>
          <RouterLink v-if="report && metricFilter" class="button secondary" :to="{ name: 'cartera-cut', params: { cutId: report.cut.id } }">Quitar filtro de indicador</RouterLink>
        </div>
        <dl class="cartera-totals">
          <div><dt>Cartera total</dt><dd>{{ money(cutTotals.total) }}</dd></div>
          <div><dt>Total vencido</dt><dd>{{ money(cutTotals.overdue) }}</dd></div>
          <template v-if="filtered.length !== all.length">
            <div><dt>Cartera filtrada</dt><dd>{{ money(filteredTotals.total) }}</dd></div>
            <div><dt>Vencida filtrada</dt><dd>{{ money(filteredTotals.overdue) }}</dd></div>
          </template>
        </dl>
        <div v-if="tab === 'detalle'" class="cartera-scroll" tabindex="0">
          <table class="cartera-table">
            <thead><tr>
              <th>N.º factura</th><th>NIT</th><th>Cliente</th><th>Plazo</th><th>Fecha inicial</th><th>Vence</th><th>Edad</th><th>Asesor ejecutivo</th>
              <th v-for="label in bandLabels" :key="label">{{ label }}</th>
              <th>Total vencido</th><th>Cartera general</th><th>Participación vencida</th><th>Probabilidad de recaudo</th><th v-if="report">Estado</th>
            </tr></thead>
            <tbody>
              <tr v-for="row in pageRows" :key="row.id">
                <td><button type="button" class="cartera-link" @click="openRow(row)">{{ row.number }}</button></td>
                <td>{{ row.nit }}</td><td>{{ row.client }}</td><td>{{ row.term }}</td><td>{{ dateLabel(row.start) }}</td><td>{{ dateLabel(row.due) }}</td><td>{{ row.age }}</td>
                <td>{{ row.advisor ?? 'Por asignar' }}<small v-if="row.advisorPending && row.advisor">Por revisar</small></td>
                <td v-for="(amount, i) in row.bands" :key="i" class="cartera-number">{{ money(amount, true) }}</td>
                <td class="cartera-number">{{ money(row.overdue) }}</td><td class="cartera-number">{{ money(row.total) }}</td><td class="cartera-number">{{ percent(row.overdueShare) }}</td><td></td><td v-if="report">{{ stateOf(row) }}</td>
              </tr>
              <tr v-if="!pageRows.length"><td :colspan="report ? 20 : 19">Sin resultados</td></tr>
            </tbody>
          </table>
        </div>
        <WorkspacePagination v-if="tab === 'detalle' && filtered.length" v-model="page" :total="filtered.length" :page-size="10" />
        <div v-if="tab === 'resumen'" class="cartera-scroll" tabindex="0">
          <table class="cartera-table">
            <thead><tr><th>Asesor ejecutivo</th><th v-for="label in bandLabels" :key="label">{{ label }}</th><th>Total vencido</th><th>Cartera general</th><th>% vencida</th><th>% del corte</th></tr></thead>
            <tbody>
              <tr v-for="group in summary" :key="group.id ?? 'unassigned'">
                <td>{{ group.name }}<button v-if="report && canCommunicate && group.id" type="button" class="cartera-link cartera-mail-action"
                  :aria-label="'Preparar correo para ' + group.name" @click="prepareMail({ advisorId: group.id })">Preparar correo</button></td><td v-for="(amount, i) in group.bands" :key="i" class="cartera-number">{{ money(amount, true) }}</td>
                <td class="cartera-number">{{ money(group.overdue) }}</td><td class="cartera-number">{{ money(group.total) }}</td>
                <td class="cartera-number">{{ percent(group.total ? group.overdue / group.total : 0) }}</td><td class="cartera-number">{{ percent(cutTotals.total ? group.total / cutTotals.total : 0) }}</td>
              </tr>
              <tr v-if="!summary.length"><td colspan="12">Sin resultados</td></tr>
            </tbody>
          </table>
        </div>
        </template>
      </div>
      <p v-else-if="cutId && busy" role="status">Abriendo informe…</p>
    </section>
    <CarteraAdvisors v-if="canManage" ref="advisorsPanel" @changed="run(loadAdvisors)" />
    <CarteraMail v-if="report && canCommunicate" ref="mail" :key="report.cut.id" :cut-id="report.cut.id"
      :can-export="canExport" @finished="tab = 'comunicaciones'" />
    <dialog ref="detail" class="cartera-panel" aria-labelledby="cartera-row-title" @close="afterDetailClose">
      <header class="cartera-bar">
        <h2 id="cartera-row-title">Documento {{ selected?.number }}</h2>
        <button type="button" class="button secondary" @click="detail?.close()">Cerrar</button>
      </header>
      <template v-if="selected">
        <dl class="cartera-form">
          <div><dt>Cliente</dt><dd>{{ selected.client }}</dd></div>
          <div><dt>NIT</dt><dd>{{ selected.nit }}</dd></div>
          <div><dt>Tipo y cuota</dt><dd>{{ selected.documentType }} · {{ selected.installment }}</dd></div>
          <div><dt>Asesor</dt><dd>{{ selected.advisor ?? 'Por asignar' }}</dd></div>
          <div><dt>Código de Manager</dt><dd>{{ selected.managerCode || 'Sin código' }}</dd></div>
          <div><dt>Saldo de origen</dt><dd>{{ money(selected.sourceBalance) }}</dd></div>
          <div><dt>Origen</dt><dd>{{ selected.sheet }} · Fila {{ selected.sourceRow }}</dd></div>
          <div v-if="selected.adjustmentReason"><dt>Corrección</dt><dd>{{ selected.adjustmentReason }}</dd></div>
        </dl>
        <p v-if="selected.bandPending" class="cartera-error">Rango de vencimiento por revisar.</p>
        <form v-if="preview" class="cartera-form" @submit.prevent="correct">
          <label>Asignar asesor<select v-model="newAdvisor" required><option value="" disabled>Seleccionar</option><option v-for="item in advisors" :key="item.id" :value="item.id">{{ item.name }}</option></select></label>
          <label>Motivo<input v-model="reason" required maxlength="300" /></label>
          <button type="submit" class="button primary">Aplicar corrección</button>
        </form>
        <template v-else>
          <div class="cartera-bar">
            <button v-if="canExport" type="button" class="button secondary" :disabled="busy" @click="download('Estado de cuenta', { nit: selected.nit }); detail?.close()">Estado de cuenta</button>
            <button v-if="canExport && selected.advisorId" type="button" class="button secondary" :disabled="busy" @click="download('Cartera por asesor', { advisorId: selected.advisorId }); detail?.close()">Detalle por asesor</button>
            <button v-if="canCommunicate" type="button" class="button secondary" :disabled="busy" @click="prepareMail({ nit: selected.nit })">Preparar correo</button>
          </div>
          <CarteraTracking v-if="report && canTrack" :key="selected.id" :row-id="selected.id" :cut-id="report.cut.id"
            @saved="run(() => loadStatuses(report!.cut.id))" />
        </template>
      </template>
    </dialog>
  </AppLayout>
</template>
