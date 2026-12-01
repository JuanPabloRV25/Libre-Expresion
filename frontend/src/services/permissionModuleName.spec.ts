import { describe, expect, it } from 'vitest'
import { permissionModuleName } from './permissionsService'

describe('permission module labels shared by catalog and role assignment', () => {
  it.each([
    ['areas', 'Áreas'], ['users', 'Usuarios'], ['roles', 'Roles'],
    ['permissions', 'Permisos'], ['audit', 'Auditoría'],
    ['commercial.production_orders', 'Comercial · Órdenes de producción'],
    ['commercial.reports', 'Comercial · Reportes'],
    ['financial.cartera', 'Financiera · Cartera'],
    ['financial.commissions', 'Financiera · Comisiones'],
  ])('presents %s as %s without changing its technical identifier', (module, label) => {
    expect(permissionModuleName(module)).toBe(label)
  })

  it('preserves the fallback for an unknown module', () => {
    expect(permissionModuleName('future.module')).toBe('future.module')
  })
})
