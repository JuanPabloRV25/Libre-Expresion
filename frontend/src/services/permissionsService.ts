import { getJson } from '../api/httpClient'

const permissionModuleNames: Record<string, string> = {
  areas: 'Áreas', users: 'Usuarios', roles: 'Roles', permissions: 'Permisos', audit: 'Auditoría',
  'commercial.production_orders': 'Comercial · Órdenes de producción',
  'commercial.reports': 'Comercial · Reportes',
  'financial.cartera': 'Financiera · Cartera',
  'financial.commissions': 'Financiera · Comisiones',
}

export function permissionModuleName(module: string): string {
  return permissionModuleNames[module] ?? module
}

export interface ApiPermission {
  id: string
  code: string
  module: string
  action: string
  displayName: string
  description: string | null
  isActive: boolean
}

export const permissionsService = {
  list: () => getJson<ApiPermission[]>('/permissions'),
}
