import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_TEST_CHROME_CHANNEL || undefined })
const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } })
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5195'
const out = process.env.PORTAL_USER_FILTER_EVIDENCE
if (out) await fs.mkdir(out, { recursive: true })
const id = n => `70000000-0000-0000-0000-${String(n).padStart(12, '0')}`
const role = (n, name, isActive = true) => ({ id: id(n), name, isActive, isSystem: false })
const roles = [role(1, 'Administrador'), role(2, 'Asesor'), role(3, 'Auxiliar'), role(4, 'Coordinación personalizada'), role(5, 'Archivo', false)]
const user = (n, firstName, isActive, assignments) => ({ id: id(10 + n), documentNumber: `710000000${n}`, firstName, lastName: 'Pruebas',
  email: `persona${n}@example.test`, roles: assignments.map(i => roles[i - 1]), isActive, area: null, advisorCode: null,
  mustChangePassword: false, createdAt: '2026-01-01T12:00:00Z', updatedAt: '2026-01-01T12:00:00Z' })
const users = [user(1, 'Ana', true, [3]), user(2, 'Bruno', true, [2]), user(3, 'Carla', true, [2, 3]), user(4, 'Diana', false, [3]), user(5, 'Elena', false, [5])]
const errors = [], checks = [], observed = [], queries = [], mutations = []
page.on('pageerror', e => errors.push(e.message))
let roleFailure = false, userFailure = false, holdRole = '', releaseHeld, heldStarted
await page.route('**/api/**', async route => {
  const url = new URL(route.request().url())
  if (route.request().method() !== 'GET') { mutations.push(route.request().method() + ' ' + url.pathname); return route.abort() }
  const json = (data, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(data) })
  if (url.pathname === '/api/auth/me') return json({ id: id(99), documentNumber: 'TEST', firstName: 'Consulta', lastName: 'Pruebas',
    availableRoles: [{ id: id(98), name: 'Consulta usuarios' }], activeRoleIds: [id(98)], roles: ['Consulta usuarios'],
    permissions: ['users.view'], isActive: true, mustChangePassword: false, email: 'consulta@example.test', area: null })
  if (url.pathname === '/api/users/role-options') return roleFailure ? json({ message: 'No fue posible cargar los roles.' }, 503) : json(roles)
  if (url.pathname === '/api/roles') throw new Error('The filter must not request the role management catalog')
  if (url.pathname === '/api/users') {
    const q = Object.fromEntries(url.searchParams); queries.push(q)
    const selected = users.filter(u => (!q.roleId || u.roles.some(r => r.id === q.roleId)) && (!q.status || u.isActive === (q.status === 'active')) &&
      (!q.search || `${u.firstName} ${u.lastName} ${u.email}`.toLowerCase().includes(q.search.toLowerCase())))
    if (q.roleId && q.roleId === holdRole) { heldStarted?.(); await new Promise(resolve => { releaseHeld = resolve }) }
    return userFailure ? json({ message: 'Consulta temporalmente no disponible.' }, 503) : json(selected)
  }
  return json([])
})
const roleSelect = () => page.getByRole('combobox', { name: 'Filtrar por rol', exact: true })
const statusSelect = () => page.getByRole('combobox', { name: 'Filtrar por estado', exact: true })
async function visit() { await page.goto(base + '/users'); await roleSelect().waitFor(); await page.waitForFunction(() => !document.querySelector('[aria-label="Filtrar por rol"]').disabled) }
async function rows(expected, label) {
  const ids = expected.map(id)
  await page.waitForFunction(ids => {
    const actual = [...document.querySelectorAll('tbody a')].filter(a => a.textContent.trim() === 'Ver').map(a => a.getAttribute('href').split('/').at(-1)).sort()
    return !document.querySelector('tbody')?.textContent.includes('Cargando usuarios') && JSON.stringify(actual) === JSON.stringify([...ids].sort())
  }, ids)
  const actual = await page.locator('tbody a').filter({ hasText: /^Ver$/ }).evaluateAll(nodes => nodes.map(a => a.getAttribute('href').split('/').at(-1)).sort())
  assert.deepEqual(actual, [...ids].sort()); observed.push({ case: label, ids: actual }); checks.push(label)
}
try {
  await visit(); await rows([11, 12, 13, 14, 15], 'Todos los usuarios al abrir')
  assert.deepEqual(await roleSelect().locator('option').allTextContents(), ['Todos los roles', ...roles.map(r => r.name + (r.isActive ? '' : ' (inactivo)'))])
  checks.push('Catálogo completo: roles personalizados, inactivos y sin usuarios, con solo users.view')
  await roleSelect().selectOption(id(3)); await rows([11, 13, 14], 'Auxiliar incluye usuario multirrol una sola vez')
  await statusSelect().selectOption('active'); await rows([11, 13], 'Rol y estado combinados')
  await page.getByRole('textbox', { name: 'Buscar usuarios', exact: true }).fill('Carla'); await rows([13], 'Rol, estado y búsqueda combinados')
  await roleSelect().selectOption(''); await rows([13], 'Limpiar rol conserva estado y búsqueda')
  assert.deepEqual(queries.at(-1), { search: 'Carla', status: 'active' })
  await page.getByRole('textbox', { name: 'Buscar usuarios', exact: true }).fill(''); await statusSelect().selectOption('all')
  await roleSelect().selectOption(id(4)); await rows([], 'Rol sin usuarios muestra resultado vacío real')
  await roleSelect().selectOption(id(5)); await rows([15], 'Rol inactivo consultable')
  userFailure = true; await roleSelect().selectOption(id(3)); await page.getByRole('button', { name: 'Reintentar consulta' }).waitFor()
  assert.equal(await page.getByText('No se encontraron usuarios.', { exact: true }).count(), 0)
  userFailure = false; await page.getByRole('button', { name: 'Reintentar consulta' }).click(); await rows([11, 13, 14], 'Fallo de consulta no se confunde con ausencia y se puede reintentar')
  await roleSelect().selectOption(''); await rows([11, 12, 13, 14, 15], 'Restablecer rol recupera todos')
  holdRole = id(3)
  const started = new Promise(resolve => { heldStarted = resolve })
  await roleSelect().selectOption(id(3)); await started
  await roleSelect().selectOption(id(2)); await rows([12, 13], 'Cambio rápido aplica el último rol')
  releaseHeld(); holdRole = ''; await page.waitForTimeout(400); await rows([12, 13], 'Respuesta tardía no reemplaza el filtro actual')
  for (const width of [1024, 390, 320]) {
    await page.setViewportSize({ width, height: 900 })
    for (const input of [roleSelect(), statusSelect(), page.getByRole('textbox', { name: 'Buscar usuarios', exact: true })]) {
      const b = await input.boundingBox(); assert.ok(b && b.x >= 0 && b.x + b.width <= width + 1)
    }
    if (out) await page.screenshot({ path: `${out}/usuarios-${width}.png` })
  }
  checks.push('Filtros visibles sin desbordamiento en 1024, 390 y 320 px')
  roleFailure = true; await page.reload(); await page.getByRole('button', { name: 'Reintentar roles' }).waitFor(); assert.equal(await roleSelect().isDisabled(), true)
  await rows([11, 12, 13, 14, 15], 'Error del catálogo no bloquea la lista de usuarios')
  roleFailure = false; await page.getByRole('button', { name: 'Reintentar roles' }).click(); await page.waitForFunction(() => !document.querySelector('[aria-label="Filtrar por rol"]').disabled)
  checks.push('Catálogo recuperable sin permisos de administración')
  assert.deepEqual(errors, []); assert.deepEqual(mutations, [])
  const result = { status: 'passed', checks, failures: errors, mutations, observed }
  if (out) await fs.writeFile(`${out}/result.json`, JSON.stringify(result, null, 2))
  console.log(JSON.stringify(result, null, 2))
} finally { await browser.close() }
