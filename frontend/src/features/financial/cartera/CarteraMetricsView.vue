<script setup lang="ts">
import { computed, onMounted, ref, shallowRef, watch } from 'vue'
import { useRoute } from 'vue-router'
import AppLayout from '../../../layouts/AppLayout.vue'
import PageHeader from '../../../components/PageHeader.vue'
import { useAuthStore } from '../../../stores/auth'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import { activity, type Metrics } from './activity'
import { bandLabels, cartera, dateLabel, errorText, fold, money, type Cut } from './cartera'
import './cartera.css'

const route = useRoute()
const auth = useAuthStore()
const cuts = shallowRef<Cut[]>([])
const selected = ref(typeof route.query.corte === 'string' ? route.query.corte : '')
const value = shallowRef<Metrics>()
const busy = ref(false)
const error = ref('')
const group = ref<'clients' | 'advisors'>('clients')
const search = ref('')
const page = ref(1)
const cutOptions = computed(() => {
  const current = value.value?.cut
  return current && !cuts.value.some(cut => cut.id === current.id) ? [current, ...cuts.value] : cuts.value
})
const groups = computed(() => (value.value?.[group.value] ?? []).filter(item => fold(item.title + ' ' + item.key).includes(fold(search.value))))
const visible = computed(() => groups.value.slice((page.value - 1) * 10, page.value * 10))
const report = (query: Record<string, string> = {}) => ({
  name: 'cartera-cut', params: { cutId: selected.value }, query,
})

onMounted(async () => {
  try {
    cuts.value = await cartera.cuts(1)
    if (!selected.value) selected.value = cuts.value[0]?.id ?? ''
  } catch (failure) { error.value = errorText(failure) }
})

watch(selected, async (id, _, cleanup) => {
  value.value = undefined
  error.value = ''
  if (!id) return
  const control = new AbortController()
  cleanup(() => control.abort())
  busy.value = true
  try { value.value = await activity.metrics(id, control.signal) }
  catch (failure) { if (!control.signal.aborted) error.value = errorText(failure) }
  finally { if (!control.signal.aborted) busy.value = false }
}, { immediate: true })

watch([search, group, selected], () => { page.value = 1 })
</script>

<template>
  <AppLayout>
    <section class="cartera">
      <PageHeader title="Indicadores de cartera">
        <RouterLink v-if="selected" class="button secondary" :to="report()">Abrir informe</RouterLink>
        <RouterLink class="button secondary" :to="{ name: 'cartera' }">Volver a Cartera</RouterLink>
      </PageHeader>
      <p v-if="error" class="cartera-error" role="alert">{{ error }}</p>
      <div v-if="cutOptions.length" class="cartera-bar">
        <label>Corte<select v-model="selected">
          <option v-for="cut in cutOptions" :key="cut.id" :value="cut.id">{{ dateLabel(cut.cutDate) }} · {{ cut.sourceName }}</option>
        </select></label>
      </div>
      <p v-if="busy" role="status">Cargando indicadores…</p>
      <template v-if="value">
        <div class="cartera-metrics">
          <RouterLink class="cartera-surface" :to="report()"><span>Cartera total</span><strong>{{ money(value.amounts.total) }}</strong></RouterLink>
          <RouterLink class="cartera-surface" :to="report({ indicador: 'vencida' })"><span>Cartera vencida</span><strong>{{ money(value.amounts.overdue) }}</strong></RouterLink>
          <RouterLink class="cartera-surface" :to="report({ indicador: 'documentos' })"><span>Documentos vencidos</span><strong>{{ value.overdueDocuments }}</strong></RouterLink>
          <RouterLink v-if="auth.hasPermission('financial.cartera.communications')" class="cartera-surface" :to="report({ vista: 'comunicaciones' })">
            <span>Comunicaciones enviadas</span><strong>{{ value.sentCommunications }}</strong>
          </RouterLink>
          <div v-else class="cartera-surface"><span>Comunicaciones enviadas</span><strong>{{ value.sentCommunications }}</strong></div>
        </div>
        <section class="cartera-surface">
          <h2>Saldos por vencimiento</h2>
          <ul class="cartera-advisor-list">
            <li v-for="(band, i) in bandLabels" :key="band">
              <RouterLink :to="report({ tramo: String(i) })">{{ band }}</RouterLink>
              <strong>{{ money(value.amounts.bands[i] ?? null) }}</strong>
            </li>
          </ul>
        </section>
        <section class="cartera-surface">
          <div class="cartera-bar">
            <h2>Saldos</h2>
            <button type="button" class="button secondary" :aria-pressed="group === 'clients'" @click="group = 'clients'">Por cliente</button>
            <button type="button" class="button secondary" :aria-pressed="group === 'advisors'" @click="group = 'advisors'">Por asesor</button>
            <label>Buscar<input v-model="search" type="search" /></label>
          </div>
          <div class="cartera-scroll" tabindex="0">
            <table class="cartera-table">
              <thead><tr><th>{{ group === 'clients' ? 'Cliente' : 'Asesor' }}</th><th>Cartera total</th><th>Cartera vencida</th></tr></thead>
              <tbody>
                <tr v-for="item in visible" :key="item.key">
                  <td><RouterLink :to="report(group === 'clients' ? { nit: item.key } : { ejecutivo: item.key || 'sin-asignar' })">{{ item.title }}</RouterLink></td>
                  <td class="cartera-number">{{ money(item.total) }}</td><td class="cartera-number">{{ money(item.overdue) }}</td>
                </tr>
                <tr v-if="!visible.length"><td colspan="3">Sin resultados</td></tr>
              </tbody>
            </table>
          </div>
          <WorkspacePagination v-if="groups.length" v-model="page" :total="groups.length" :page-size="10" />
        </section>
      </template>
    </section>
  </AppLayout>
</template>
