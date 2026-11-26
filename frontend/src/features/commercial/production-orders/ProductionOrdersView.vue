<script setup lang="ts">
import { ref, watch } from 'vue'
import { ClipboardList, GitBranchPlus, Plus, Search, Trash2 } from '@lucide/vue'
import { ApiError } from '../../../api/httpClient'
import { useRoute, useRouter } from 'vue-router'
import AppLayout from '../../../layouts/AppLayout.vue'
import PageHeader from '../../../components/PageHeader.vue'
import { formatNumber } from '../../../utils/numberFormat'
import { useAuthStore } from '../../../stores/auth'
import ProductionOrderStatusBadge from './ProductionOrderStatusBadge.vue'
import { normalizeOrderStatusGroup, orderStatusGroupOptions } from './orderStatusGroups'
import { productionOrdersService } from './productionOrdersService'
import type { ProductionOrderSummary } from './types'
import { useRemotePage } from '../../../composables/useRemotePage'
import WorkspacePagination from '../../../components/WorkspacePagination.vue'
import TrashManager from '../reports/TrashManager.vue'
import '../reports/workspace.css'

const route = useRoute()
const router = useRouter()
const auth = useAuthStore()
const trash = ref<InstanceType<typeof TrashManager> | null>(null)
function trashTarget(order: ProductionOrderSummary) { return { id: order.id, version: order.version, label: `${order.code} · ${order.clientName || 'Cliente pendiente'} · ${order.productName || 'Producto pendiente'}` } }
const creatingRevision = ref('')
const revisionError = ref('')
async function createRevision(order: ProductionOrderSummary) {
  if (creatingRevision.value) return
  creatingRevision.value = order.id
  revisionError.value = ''
  try {
    const saved = await productionOrdersService.createRevision(order.id, order.version)
    await router.push(`/commercial/production-orders/${saved.id}/edit`)
  } catch (error) {
    revisionError.value = error instanceof ApiError ? error.message : 'No fue posible crear la nueva versión.'
    void load()
  } finally { creatingRevision.value = '' }
}
const search = ref(typeof route.query.search === 'string' ? route.query.search : '')
const statusGroup = ref(normalizeOrderStatusGroup(route.query.group ?? route.query.status))
const assignedToMe = ref(route.query.assignedToMe === 'true')
const { items: visibleOrders, total, page, pageSize, loading, error: errorMessage, refresh: load } = useRemotePage<ProductionOrderSummary>({
  pageSize: 25, initialPage: Number(route.query.page) || 1,
  query: () => [search.value, statusGroup.value, assignedToMe.value],
  load: (currentPage, size, signal) => productionOrdersService.page({ search: search.value, statusGroup: statusGroup.value, assignedToMe: assignedToMe.value }, currentPage, size, signal),
})
watch([page, search, statusGroup, assignedToMe], () => {
  void router.replace({ query: { ...(statusGroup.value !== 'all' ? { group: statusGroup.value } : {}), ...(assignedToMe.value ? { assignedToMe: 'true' } : {}), ...(search.value ? { search: search.value } : {}), ...(page.value > 1 ? { page: String(page.value) } : {}) } })
})

function formatDate(value: string | null) {
  return value ? new Intl.DateTimeFormat('es-CO', { day: '2-digit', month: 'short', year: 'numeric', timeZone: 'UTC' }).format(new Date(`${value}T00:00:00Z`)) : 'Por definir'
}

function formatQuantity(value: number | null) { return value == null ? '—' : formatNumber(value) }

</script>

<template>
  <AppLayout>
    <PageHeader eyebrow="COMERCIAL · ÓRDENES" title="Órdenes de producción" description="Consulta el estado, responsable y próxima acción de cada orden.">
      <RouterLink v-if="auth.hasPermission('commercial.production_orders.create')" class="button primary" to="/commercial/production-orders/new"><Plus :size="18" /> Nueva orden</RouterLink>
    </PageHeader>
    <p v-if="errorMessage" class="form-error" role="alert">{{ errorMessage }} <button type="button" class="button" @click="load">Volver a intentar</button></p>
    <p v-if="revisionError" class="form-error" role="alert">{{ revisionError }}</p>
    <TrashManager ref="trash" class="orders-trash" kind="orders" :targets="visibleOrders.map(trashTarget)" :disabled="loading || !!creatingRevision" @changed="load" />
    <section class="panel table-panel commercial-table-panel">
      <div class="table-toolbar commercial-order-toolbar">
        <label class="search-box"><Search :size="18" /><input v-model="search" aria-label="Buscar órdenes" placeholder="Buscar cliente, pedido, producto u OP" /></label>
        <select v-model="statusGroup" aria-label="Filtrar por estado"><option v-for="option in orderStatusGroupOptions" :key="option.value" :value="option.value">{{ option.label }}</option></select>
        <label class="assigned-filter"><input v-model="assignedToMe" type="checkbox" /> Asignadas a mí</label>
        <span><strong>{{ formatNumber(total) }}</strong> órdenes</span>
      </div>
      <WorkspacePagination v-model="page" :total="total" :page-size="pageSize" :disabled="loading" label="Páginas de órdenes de producción" />
      <div class="table-scroll">
        <table>
          <thead><tr><th>Orden</th><th>Cliente y producto</th><th>Entrega</th><th>Cantidad</th><th>Responsable</th><th>Estado</th><th /></tr></thead>
          <tbody>
            <tr v-if="loading"><td class="empty-row" colspan="7">Cargando órdenes…</td></tr>
            <tr v-else-if="visibleOrders.length === 0"><td class="empty-row commercial-empty-row" colspan="7"><ClipboardList :size="25" /> No hay órdenes que coincidan con la búsqueda.</td></tr>
            <tr v-for="order in visibleOrders" v-else :key="order.id">
              <td><RouterLink class="order-code-link" :to="`/commercial/production-orders/${order.id}`">{{ order.code }}</RouterLink><span class="order-version-tag">V{{ order.revisionNumber ?? 1 }}</span><small class="cell-description">Pedido {{ order.customerOrderNumber || 'pendiente' }}</small></td>
              <td><strong>{{ order.clientName || 'Cliente pendiente' }}</strong><small class="cell-description">{{ order.productName || 'Producto pendiente' }}</small></td>
              <td>{{ formatDate(order.deliveryDate) }}</td>
              <td class="number-column">{{ formatQuantity(order.quantity) }}</td>
              <td>{{ order.commercialOwner.name }}<small v-if="order.productionOwner" class="cell-description">Producción: {{ order.productionOwner.name }}</small></td>
              <td><ProductionOrderStatusBadge :status="order.status" /></td>
              <td><div class="revision-table-actions"><button v-if="order.allowedActions.includes('createRevision')" class="button secondary compact" type="button" :disabled="!!creatingRevision" @click="createRevision(order)"><GitBranchPlus :size="16" />{{ creatingRevision === order.id ? 'Creando…' : 'Crear nueva versión' }}</button><button v-if="auth.hasPermission('commercial.production_orders.delete')" type="button" class="button secondary compact" :aria-label="`Eliminar ${order.code}`" :disabled="!!creatingRevision" @click="trash?.openDelete([trashTarget(order)])"><Trash2 :size="16" /></button><RouterLink class="table-arrow" :to="`/commercial/production-orders/${order.id}`" aria-label="Ver orden">→</RouterLink></div></td>
            </tr>
          </tbody>
        </table>
      </div>
    </section>
  </AppLayout>
</template>

<style scoped>
.orders-trash { margin-bottom: 16px; }
.order-version-tag { display: inline-flex; margin-left: .45rem; padding: .15rem .4rem; border-radius: 5px; background: #f1eeeb; color: #705c4c; font-size: .72rem; font-weight: 700; vertical-align: middle; }
.revision-table-actions { display: flex; align-items: center; justify-content: flex-end; gap: .5rem; }
.revision-table-actions button { max-width: 155px; white-space: normal; text-align: left; line-height: 1.3; }
.revision-table-actions svg { flex-shrink: 0; }
</style>
