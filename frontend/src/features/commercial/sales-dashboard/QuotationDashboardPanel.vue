<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { ArrowLeft, ArrowUpRight, CheckCheck, FileSpreadsheet, Upload, TrendingUp, Clock3 } from '@lucide/vue'
import { useAuthStore } from '../../../stores/auth'
import { ApiError } from '../../../api/httpClient'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import RmfcSidePanel from '../rmfc/RmfcSidePanel.vue'
import QuotationBars from './QuotationBars.vue'
import QuotationDailyChart from './QuotationDailyChart.vue'
import DashboardHint from './DashboardHint.vue'
import { dashboardAt, dashboardMonthLabel, dashboardNumber as number, dashboardPercent as percent } from './dashboardPresentation'
import { quotationDashboardService as service, type QuoteRead, type QuoteRecord, type QuoteLine, type QuoteImportPreview } from './quotationDashboardService'
import type { RemotePage } from '../../../composables/useRemotePage'
import './quotations.css'
const props = defineProps<{ month: string; refresh: number }>()
const auth = useAuthStore(), data = ref<QuoteRead | null>(null), loading = ref(false), error = ref(''), message = ref('')
const metrics = computed(() => data.value?.metrics), canEdit = computed(() => auth.hasPermission('commercial.reports.edit') && (!auth.hasPermission('commercial.reports.view_all') || auth.hasPermission('commercial.reports.edit_all')))
const uploading = ref(false), file = ref<File | null>(null), preview = ref<QuoteImportPreview | null>(null), uploadError = ref(''), fileInput = ref<HTMLInputElement | null>(null)
const panel = ref(false), dimension = ref(''), selectedValue = ref(''), search = ref(''), page = ref(1), records = ref<RemotePage<QuoteRecord> | null>(null), recordsLoading = ref(false), panelError = ref(''), stale = ref(false)
const selected = ref<QuoteRecord | null>(null), sourceLines = ref<RemotePage<QuoteLine> | null>(null), linesPage = ref(1)
const colors = ['#ed834f', '#4f9d89', '#688ab3', '#bd6562', '#a391bc', '#a9a29b', '#d0b36b']
const donut = computed(() => {
  const total = data.value?.states.reduce((sum, r) => sum + r.count, 0) ?? 0
  if (!total) return '#ece8e3'
  let at = 0
  return `conic-gradient(${data.value!.states.map((r, i) => { const start = at; at += r.count / total * 100; return `${colors[i % colors.length]} ${start}% ${at}%` }).join(', ')})`
})
const breakdowns = computed(() => data.value ? [
  { title: 'Cotizaciones por asesor', dimension: 'advisor', rows: data.value.advisors, note: 'Cantidad de números completos de cotización.' },
  { title: 'Productos cotizados', dimension: 'product', rows: data.value.products, note: 'Una cotización con varios productos aparece en cada producto correspondiente.' },
  { title: 'Clientes con más cotizaciones', dimension: 'client', rows: data.value.clients, note: 'Comparación por empresa del informe.' },
  { title: 'Clientes y prospectos', dimension: 'type', rows: data.value.types, note: 'Tipo comercial declarado en Emlaze.' },
  { title: 'Causas de rechazo', dimension: 'cause', rows: data.value.causes, note: 'Solo cotizaciones rechazadas. Puede existir más de una causa por cotización.' },
  { title: 'Cotizaciones elaboradas por', dimension: 'author', rows: data.value.authors, note: 'Responsable de elaboración indicado en la fuente.' },
] : [])
const labels = ['Cotización', 'Cotización externa', 'Req', 'Fecha de registro', 'Fecha de vencimiento', 'Vigencia (días)', 'Estado', 'Fecha de calificación', 'OP', 'Tipo', 'Empresa', 'Asesor', 'Producto terminado', 'Referencias', 'Detalle', 'Cantidad opción 1', 'Valor unitario opción 1', 'Total opción 1', 'Cantidad opción 2', 'Valor unitario opción 2', 'Total opción 2', 'Cantidad opción 3', 'Valor unitario opción 3', 'Total opción 3', 'Cantidad opción 4', 'Valor unitario opción 4', 'Total opción 4', 'Cantidad opción 5', 'Valor unitario opción 5', 'Total opción 5', 'Valor aprobó', 'Causal', 'Elaboró', 'Línea de cotización', 'Estado cliente', 'Motivo cliente']
const date = (value: string | null) => value ? value.split('-').reverse().join('/') : 'Sin informar'
const chosenOption = computed(() => dimension.value === 'option' ? Number(selectedValue.value) : null)
const detailTitle = computed(() => selected.value ? `Cotización ${selected.value.number}` : dimension.value === 'registered' ? `Cotizaciones del ${date(selectedValue.value)}` : chosenOption.value ? `Cotizaciones · Opción ${chosenOption.value}` : 'Detalle de cotizaciones')
let sequence = 0, detailSequence = 0, controller: AbortController | null = null, searchTimer: ReturnType<typeof setTimeout> | undefined
onBeforeUnmount(() => { controller?.abort(); sequence++; detailSequence++; clearTimeout(searchTimer) })
async function reload() {
  const current = ++sequence; controller?.abort(); controller = new AbortController(); loading.value = true; data.value = null; error.value = ''
  try { const result = await service.get(props.month, controller.signal); if (current === sequence) data.value = result }
  catch (e) { if (current === sequence && !(e instanceof DOMException && e.name === 'AbortError')) error.value = e instanceof Error ? e.message : String(e) }
  finally { if (current === sequence) loading.value = false }
}
async function chooseFile(event: Event) {
  file.value = (event.target as HTMLInputElement).files?.[0] ?? null; preview.value = null; uploadError.value = ''; message.value = ''
  if (!file.value) return
  if (!file.value.name.toLowerCase().endsWith('.xlsx') || file.value.size > 10 * 1024 * 1024) { uploadError.value = 'Selecciona un informe .xlsx de hasta 10 MB.'; return }
  uploading.value = true
  try { preview.value = await service.preview(file.value) }
  catch (e) { uploadError.value = e instanceof Error ? e.message : String(e) }
  finally { uploading.value = false }
}
async function importFile() {
  if (!file.value || !preview.value || uploading.value) return
  uploading.value = true; uploadError.value = ''
  try {
    const result = await service.import(file.value, preview.value.fingerprint)
    message.value = result.alreadyApplied ? 'Este informe ya está incorporado. No se duplicaron cotizaciones.' : 'Informe incorporado. Los resultados y su respaldo se actualizaron.'
    file.value = null; preview.value = null; if (fileInput.value) fileInput.value.value = ''; panel.value = false; await reload()
  } catch (e) { uploadError.value = e instanceof Error ? e.message : String(e) }
  finally { uploading.value = false }
}
function cancelImport() { if (!uploading.value) { preview.value = null; file.value = null; uploadError.value = ''; if (fileInput.value) fileInput.value.value = '' } }
async function details() {
  if (!data.value || !panel.value) return
  const current = ++detailSequence; recordsLoading.value = true; panelError.value = ''; stale.value = false
  try {
    const query = { month: props.month, fingerprint: data.value.fingerprint, page: selected.value ? linesPage.value : page.value, dimension: dimension.value, value: selectedValue.value, search: search.value, ...(selected.value ? { key: selected.value.key } : {}) }
    if (selected.value) { sourceLines.value = null; const result = await service.lines(query); if (current === detailSequence) sourceLines.value = result }
    else { records.value = null; const result = await service.records(query); if (current === detailSequence) records.value = result }
  } catch (e) { if (current === detailSequence) { panelError.value = e instanceof Error ? e.message : String(e); stale.value = e instanceof ApiError && e.status === 409 } }
  finally { if (current === detailSequence) recordsLoading.value = false }
}
function open(dim = '', value = '') { selected.value = null; sourceLines.value = null; dimension.value = dim; selectedValue.value = value; search.value = ''; page.value = 1; panel.value = true; void details() }
function openRecord(record: QuoteRecord) { selected.value = record; linesPage.value = 1; void details() }
function close() { panel.value = false; detailSequence++ }
function searchRecords() { clearTimeout(searchTimer); searchTimer = setTimeout(() => { if (page.value !== 1) page.value = 1; else void details() }, 250) }
async function refreshDetails() { selected.value = null; await reload(); await details() }
watch([() => props.month, () => props.refresh], () => { close(); void reload() })
watch(page, () => { if (panel.value && !selected.value) void details() })
watch(linesPage, () => { if (panel.value && selected.value) void details() })
onMounted(reload)
</script>
<template>
  <div class="qd-shell">
    <p v-if="error" class="rw-error" role="alert">{{ error }}</p><p v-if="message" class="rw-success" role="status">{{ message }}</p>
    <div v-if="loading" class="dr-loading" role="status"><span></span>Consultando cotizaciones de {{ dashboardMonthLabel(month) }}…</div>
    <template v-if="data">
      <div class="dr-context"><strong>{{ dashboardMonthLabel(month) }}</strong><span v-if="data.source">Informe actualizado {{ dashboardAt(data.source.importedAt) }} · Bogotá</span><span v-else>Sin informe de cotizaciones para este mes</span></div>
      <section v-if="!metrics" class="dr-chart-card qd-empty"><FileSpreadsheet :size="36" /><h2>Cotizaciones de {{ dashboardMonthLabel(month) }}</h2><p>Incorpora el informe de Emlaze para ver sus resultados. Las cotizaciones se cuentan por su número completo y sus precios alternativos se mantienen separados.</p><button v-if="canEdit" type="button" class="rw-button rw-button-primary" :disabled="uploading" @click="fileInput?.click()"><Upload :size="17" />Cargar informe de cotizaciones</button></section>
      <template v-else>
        <section class="dr-kpis" aria-label="Resultados de cotizaciones">
          <article class="dr-kpi dr-kpi-sales"><span class="dr-kpi-label"><FileSpreadsheet :size="19" />Cotizaciones registradas</span><strong class="sd-amount">{{ number(metrics.quotations) }}</strong><small>{{ number(metrics.sourceRows) }} filas de origen · sin duplicar productos</small></article>
          <article class="dr-kpi"><span class="dr-kpi-label"><Clock3 :size="19" />En seguimiento</span><strong class="sd-amount">{{ number(metrics.pending + metrics.unsent) }}</strong><small>{{ number(metrics.unsent) }} con CT no enviada · {{ number(metrics.overdue) }} vencidas a hoy</small></article>
          <article class="dr-kpi"><span class="dr-kpi-label"><CheckCheck :size="19" />Convertidas en OP</span><strong class="sd-amount">{{ number(metrics.converted) }}</strong><small>Incluye conversión directa e indirecta del informe</small></article>
          <article class="dr-kpi"><span class="dr-kpi-label"><TrendingUp :size="19" />Conversión a OP</span><strong class="sd-amount">{{ percent(metrics.conversion) }}</strong><small>{{ number(metrics.converted) }} convertidas / {{ number(metrics.quotations) }} registradas en el mes</small></article>
        </section>
        <p class="qd-period-note">Cohorte por fecha de registro. Los estados corresponden al último informe incorporado; las pendientes vencidas usan la fecha de hoy en Bogotá.</p>
        <p v-if="metrics.conflicting || metrics.other" class="dr-caveat">Hay {{ metrics.conflicting }} cotizaciones con datos en conflicto y {{ metrics.other }} con otros estados. La conversión queda sin determinar hasta aclararlos.</p>
        <div class="dr-two-columns qd-overview">
          <section class="dr-chart-card"><header><div><h2>Estados de las cotizaciones</h2><p>{{ number(metrics.clients) }} empresas identificadas · {{ number(metrics.rejected) }} rechazadas</p></div><button type="button" class="rw-button rw-button-subtle" @click="open()">Ver cotizaciones<ArrowUpRight :size="16" /></button></header><div class="qd-state-layout"><div class="qd-donut" :style="{ background: donut }" role="img" :aria-label="`${metrics.quotations} cotizaciones por estado`"><div><strong>{{ number(metrics.quotations) }}</strong><span>cotizaciones</span></div></div><ul class="qd-legend"><li v-for="(state, index) in data.states" :key="state.name"><button type="button" @click="open('status', state.name)"><i :style="{ background: colors[index % colors.length] }"></i><span>{{ state.name }}</span><strong>{{ number(state.count) }}</strong></button></li></ul></div></section>
          <section class="dr-chart-card"><header><div><h2>Cotizaciones registradas por día</h2></div></header><QuotationDailyChart :days="data.daily" :month="month" @select="open('registered', $event)" /></section>
        </div>
        <div class="dr-two-columns"><section v-for="block in breakdowns" :key="block.dimension" class="dr-chart-card"><header><div><h2>{{ block.title }}</h2><p>{{ block.note }}</p></div><button type="button" class="rw-button rw-button-subtle" :aria-label="`Ver todas: ${block.title}`" @click="open()">Ver detalle<ArrowUpRight :size="16" /></button></header><QuotationBars :rows="block.rows" :label="block.title" @select="open(block.dimension, $event)" /></section></div>
        <section class="dr-chart-card qd-options-card"><header><div><h2>Valor cotizado por opción</h2><p>Alternativas de cantidad y precio · no acumulables</p></div><DashboardHint label="Cómo se calcula el valor por opción" text="Cada opción es una propuesta distinta de cantidad y precio. El importe reúne sus ítems cotizados. Comparar opciones no equivale a sumar ventas." /></header>
          <div class="qd-option-grid"><article v-for="option in data.options" :key="option.option"><button type="button" :disabled="!option.quotations" :aria-label="`Ver opción ${option.option}: ${option.quotations} cotizaciones`" @click="open('option', String(option.option))"><span>Opción {{ option.option }}<ArrowUpRight :size="15" /></span><strong>{{ number(option.total) }}</strong><small>{{ number(option.quotations) }} cotizaciones · {{ number(option.rows) }} ítems</small><small v-if="option.missing">{{ option.missing }} ítems sin importe</small></button></article></div>
          <div class="qd-approved"><span>Monto aprobado por el cliente</span><strong>{{ metrics.approvedValue === null ? 'Sin dato en el informe' : number(metrics.approvedValue) }}</strong><DashboardHint label="Qué significa el monto aprobado" text="Importe confirmado que aparece en el campo Valor aprobó, contado una vez por cotización. Si falta algún valor, el total queda sin determinar. No se reemplaza por el precio de una opción." /><small v-if="metrics.missingApprovedValues">{{ number(metrics.missingApprovedValues) }} cotizaciones sin monto aprobado informado</small></div>
        </section>
        <section class="dr-chart-card qd-modalities"><header><div><h2>Cotizaciones por modalidad</h2></div><DashboardHint label="Qué muestra la modalidad de cotización" text="Agrupa por la línea de cotización indicada en el informe, por ejemplo una oferta por escalas de cantidad. Haz clic para ver las cotizaciones de cada grupo." /></header><QuotationBars :rows="data.lines" :total="metrics.quotations" label="Modalidades de cotización" @select="open('line', $event)" /></section>
      </template>
      <details class="dr-evidence" :open="!!preview || !!uploadError"><summary><CheckCheck :size="19" />Fuente y actualización del informe</summary><div>
        <template v-if="data.source"><p><strong>{{ data.source.name }}</strong> · versión {{ data.source.version }} · {{ dashboardAt(data.source.importedAt) }}</p><p class="qd-hash">SHA-256 {{ data.source.sha256 }}</p><a v-if="auth.hasPermission('commercial.reports.export')" class="rw-button rw-button-outlined" :href="service.original(data.source)">Descargar informe original</a></template>
        <p>Se usa el número completo de cotización, incluido su sufijo. Las filas de productos de la misma cotización se cuentan una sola vez. Las opciones y el estado del cliente se conservan separados del estado de la cotización.</p>
        <button v-if="canEdit" type="button" class="rw-button rw-button-outlined" :disabled="uploading" @click="fileInput?.click()"><Upload :size="16" />Actualizar informe de Emlaze</button>
        <p v-if="uploading" role="status">Procesando el informe de cotizaciones…</p><p v-if="uploadError" class="rw-error" role="alert">{{ uploadError }}</p>
        <section v-if="preview" class="qd-import-preview" aria-label="Vista previa del informe de cotizaciones"><h3>{{ preview.fileName }}</h3><p>{{ number(preview.quotations) }} cotizaciones · {{ number(preview.rows) }} filas</p><ul><li v-for="item in preview.months" :key="item.month">{{ dashboardMonthLabel(item.month) }}: {{ number(item.quotations) }} cotizaciones y {{ number(item.rows) }} filas{{ item.currentVersion ? ` · sustituye la fotografía guardada, versión ${item.currentVersion}` : ' · nuevo período' }}</li></ul><p>Actualizar reemplaza la fotografía de los meses incluidos. Los meses ausentes y los archivos originales anteriores se conservan. No se crean OP ni ventas.</p><button type="button" class="rw-button rw-button-primary" :disabled="uploading" @click="importFile">Incorporar informe</button><button type="button" class="rw-button rw-button-subtle" :disabled="uploading" @click="cancelImport">Cancelar incorporación</button></section>
      </div></details>
    </template>
    <input ref="fileInput" class="sr-only" type="file" accept=".xlsx" aria-label="Informe de cotizaciones Emlaze" :disabled="uploading" @change="chooseFile" />
    <RmfcSidePanel v-if="panel" :title="detailTitle" wide @close="close"><div class="sd-panel">
      <p class="sd-panel-period">{{ dashboardMonthLabel(month) }}<span v-if="records && !selected"> · {{ number(records.totalCount) }} de {{ number(metrics?.quotations) }} cotizaciones</span><span v-if="selectedValue && dimension !== 'registered' && dimension !== 'option'"> · {{ selectedValue }}</span></p>
      <button v-if="selected" type="button" class="rw-button rw-button-subtle" @click="selected = null; void details()"><ArrowLeft :size="16" />Volver a cotizaciones</button>
      <label v-else class="qd-search">Buscar cotización, empresa o asesor<input v-model="search" type="search" aria-label="Buscar en el detalle de cotizaciones" @input="searchRecords" /></label>
      <p v-if="panelError" class="rw-error" role="alert">{{ panelError }}</p><button v-if="stale" type="button" class="rw-button rw-button-outlined" @click="refreshDetails">Actualizar cotizaciones y respaldo</button>
      <p v-if="recordsLoading" class="rw-empty" role="status">Consultando cotizaciones…</p>
      <template v-else-if="!panelError">
        <div v-if="selected && sourceLines" class="qd-source-lines"><h3>{{ selected.client }}</h3><p>{{ selected.status }} · {{ selected.advisor }}</p><article v-for="entry in sourceLines.items" :key="`${entry.sheet}:${entry.row}`"><h4>{{ entry.cells[13] || entry.cells[12] || 'Ítem cotizado' }}</h4><template v-if="chosenOption && entry.options?.[chosenOption - 1]"><dl class="qd-option-values"><div><dt>Cantidad · Opción {{ chosenOption }}</dt><dd>{{ number(entry.options[chosenOption - 1]?.quantity) }}</dd></div><div><dt>Precio por unidad</dt><dd>{{ number(entry.options[chosenOption - 1]?.unitValue) }}</dd></div><div><dt>Valor cotizado</dt><dd>{{ number(entry.options[chosenOption - 1]?.total) }}</dd></div></dl></template><details :open="!chosenOption"><summary>Datos del informe</summary><small>{{ entry.sheet }} · fila {{ entry.row }}</small><dl><div v-for="(value, index) in entry.cells" :key="index"><dt>{{ labels[index] }}</dt><dd>{{ value || 'Sin informar' }}</dd></div></dl></details></article><WorkspacePagination v-model="linesPage" :total="sourceLines.totalCount" :page-size="5" label="Filas originales de la cotización" /></div>
        <div v-else-if="records" class="sd-detail-list"><article v-for="record in records.items" :key="record.key"><header><strong>Cotización {{ record.number }}</strong><span class="sd-record-status">{{ record.status }}</span></header><h3>{{ record.client || 'Empresa sin informar' }}</h3><dl><div><dt>Asesor</dt><dd>{{ record.advisor || 'Sin informar' }}</dd></div><div><dt>Registro</dt><dd>{{ date(record.registered) }}</dd></div><div><dt>Vencimiento</dt><dd>{{ date(record.expires) }}</dd></div><div><dt>Tipo</dt><dd>{{ record.type || 'Sin informar' }}</dd></div><div><dt>Productos</dt><dd>{{ record.products.join(' / ') || 'Sin informar' }}</dd></div><div><dt>OP</dt><dd>{{ record.ops.join(' / ') || 'Sin informar' }}</dd></div></dl><p>{{ record.sourceRows }} filas de origen · {{ record.references.join(' / ') }}</p><button type="button" class="rw-button rw-button-outlined" :aria-label="`Ver datos originales de ${record.number}`" @click="openRecord(record)">Ver datos originales<ArrowUpRight :size="16" /></button></article><p v-if="!records.items.length" class="dr-empty">No hay cotizaciones para esta consulta.</p><WorkspacePagination v-model="page" :total="records.totalCount" :page-size="10" label="Cotizaciones del desglose" /></div>
      </template>
    </div></RmfcSidePanel>
  </div>
</template>
