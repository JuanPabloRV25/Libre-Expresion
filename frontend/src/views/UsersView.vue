<script setup lang="ts">
import { onMounted, onUnmounted, ref, watch } from 'vue'
import { Search, Plus } from '@lucide/vue'
import AppLayout from '../layouts/AppLayout.vue'
import PageHeader from '../components/PageHeader.vue'
import StatusBadge from '../components/StatusBadge.vue'
import { ApiError } from '../api/httpClient'
import { usersService, type ApiUser, type ApiUserRole } from '../services/usersService'
import type { UserStatus } from '../types/models'
import { useAuthStore } from '../stores/auth'

const auth = useAuthStore()
const users = ref<ApiUser[]>([])
const search = ref('')
const status = ref<'all' | UserStatus>('all')
const roleId = ref('')
const roles = ref<ApiUserRole[]>([])
const rolesLoading = ref(true)
const rolesError = ref('')
const loading = ref(false)
const errorMessage = ref('')
let filterTimer: ReturnType<typeof setTimeout> | undefined
let loadVersion = 0
let disposed = false

async function loadRoles() {
  rolesLoading.value = true
  rolesError.value = ''
  try {
    const result = await usersService.roleOptions()
    if (!disposed) roles.value = result
  } catch (error) {
    if (!disposed) rolesError.value = error instanceof ApiError ? error.message : 'No fue posible cargar los roles.'
  } finally {
    if (!disposed) rolesLoading.value = false
  }
}

async function load() {
  const version = ++loadVersion
  loading.value = true
  errorMessage.value = ''
  try {
    const result = await usersService.list({
      search: search.value,
      status: status.value === 'all' ? undefined : status.value,
      roleId: roleId.value || undefined,
    })
    if (version === loadVersion) users.value = result
  } catch (error) {
    if (version === loadVersion) errorMessage.value = error instanceof ApiError ? error.message : 'No fue posible consultar los usuarios.'
  } finally {
    if (version === loadVersion) loading.value = false
  }
}

onMounted(() => { void load(); void loadRoles() })
onUnmounted(() => { disposed = true; loadVersion++; clearTimeout(filterTimer) })
watch([search, status, roleId], () => {
  loadVersion++
  loading.value = true
  errorMessage.value = ''
  users.value = []
  clearTimeout(filterTimer)
  filterTimer = setTimeout(load, 250)
}, { flush: 'sync' })
</script>

<template>
  <AppLayout>
    <PageHeader eyebrow="Portal · Usuarios" title="Usuarios" description="Administra las personas, su estado, acceso y roles asignados.">
      <RouterLink v-if="auth.hasPermission('users.create')" class="button primary" to="/users/new"><Plus :size="18" /> Crear usuario</RouterLink>
    </PageHeader>
    <p v-if="errorMessage" class="form-error">{{ errorMessage }}</p>
    <p v-if="rolesError" id="roles-filter-error" class="form-error">{{ rolesError }} <button class="button secondary" type="button" @click="loadRoles">Reintentar roles</button></p>
    <section class="panel table-panel">
      <div class="table-toolbar users-toolbar">
        <label class="search-box"><Search :size="18" /><input v-model="search" aria-label="Buscar usuarios" placeholder="Buscar usuarios" /></label>
        <select v-model="status" aria-label="Filtrar por estado"><option value="all">Todos los estados</option><option value="active">Activos</option><option value="inactive">Inactivos</option></select>
        <select v-model="roleId" aria-label="Filtrar por rol" :disabled="rolesLoading || Boolean(rolesError)" :aria-describedby="rolesError ? 'roles-filter-error' : undefined">
          <option value="">{{ rolesLoading ? 'Cargando roles…' : rolesError ? 'Roles no disponibles' : 'Todos los roles' }}</option>
          <option v-for="role in roles" :key="role.id" :value="role.id">{{ role.name }}{{ role.isActive ? '' : ' (inactivo)' }}</option>
        </select>
        <span><strong>{{ loading || errorMessage ? '—' : users.length }}</strong> usuarios</span>
      </div>
      <div class="table-scroll"><table>
        <thead><tr><th>Usuario</th><th>Documento</th><th>Área</th><th>Roles</th><th>Estado</th><th>Acciones</th></tr></thead>
        <tbody>
          <tr v-if="loading"><td class="empty-row" colspan="6">Cargando usuarios…</td></tr>
          <tr v-else-if="errorMessage"><td class="empty-row" colspan="6"><button class="button secondary" type="button" @click="load">Reintentar consulta</button></td></tr>
          <tr v-else-if="users.length === 0"><td class="empty-row" colspan="6">No se encontraron usuarios.</td></tr>
          <template v-else>
            <tr v-for="user in users" :key="user.id">
              <td><div class="person-cell"><span class="avatar">{{ user.firstName[0] }}{{ user.lastName[0] }}</span><span><strong>{{ user.firstName }} {{ user.lastName }}</strong><small>{{ user.email }}</small></span></div></td>
              <td>{{ user.documentNumber }}</td>
              <td>{{ user.area?.name ?? '—' }}</td>
              <td class="role-cell">{{ user.roles.map((role) => role.name).join(', ') || 'Sin rol' }}</td>
              <td><StatusBadge :active="user.isActive" /></td>
              <td><div class="row-actions"><RouterLink :to="`/users/${user.id}`">Ver</RouterLink><RouterLink v-if="auth.hasPermission('users.edit')" :to="`/users/${user.id}/edit`">Editar</RouterLink></div></td>
            </tr>
          </template>
        </tbody>
      </table></div>
    </section>
  </AppLayout>
</template>

<style scoped>
.users-toolbar { flex-wrap: wrap; }
.users-toolbar select { max-width: 100%; }
</style>
