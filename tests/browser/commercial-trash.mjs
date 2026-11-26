import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_TEST_CHROME_CHANNEL || undefined })
const page = await browser.newPage({ viewport: { width: 1366, height: 1000 } })
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5195'
const out = process.env.PORTAL_TRASH_EVIDENCE
if (out) await fs.mkdir(out, { recursive: true })
const id = n => `60000000-0000-0000-0000-${String(n).padStart(12, '0')}`
const view = ['commercial.production_orders.view', 'commercial.reports.view', 'commercial.reports.view_all']
const capabilities = ['commercial.production_orders.delete', 'commercial.production_orders.restore', 'commercial.reports.delete', 'commercial.reports.restore', 'commercial.reports.delete_rows', 'commercial.reports.restore_rows']
let permissions = [...view, ...capabilities], failApply = false
const checks = [], mutations = [], failures = [], errors = []
const reports = [1, 2].map(n => ({ id: id(n), version: 1, name: `Manager ficticio ${n}`, reportNumber: n, updatedAt: '2026-10-08T12:00:00Z', createdAt: '2026-10-08T12:00:00Z', lastExportedVersion: null, deleted: false }))
const row = (key, op, amount, detailIds) => ({ key, documentId: key, number: '500' + key, date: '2026-10-07', op, product: 'Producto ficticio', client: 'Cliente ficticio', term: 'CONTADO', amount, factura: 'F-' + key, line: 'PRODUCTO A', seller: 'Asesor', details: ['Detalle ' + key], detailIds, issues: [], modified: true })
const allRows = [row('a', '25863', 350, ['d1', 'd2']), row('b', '25864', -25, ['d3']), { ...row('r', '25865', 40, []), isRemission: true }]
let rows = [...allRows], trashedRows = []
const orders = [{ id: id(20), code: 'OP-2026-00020', customerOrderNumber: '25863', version: 1, revisionNumber: 1, status: 'draft', clientName: 'Cliente ficticio', productName: 'Caja de prueba', deliveryDate: null, quantity: 100, commercialOwner: { id: id(90), name: 'Administrador de prueba' }, productionOwner: null, allowedActions: [], deleted: false }]
function report() { return { ...reports[0], groups: rows, controls: [], canEdit: false, canExport: false, canExportDraft: false, canApprove: false, canExportFinal: false, data: { sourceFile: 'Manager ficticio.xlsx', currentSourceId: id(30), sha256: 'a'.repeat(64), details: [], warnings: [], preparation: { ruleVersion: 4, status: 'generated', history: [], automaticRows: allRows, rows, changes: [], rowEdits: [], review: { cases: [], summary: { pendingCases: 0, finalRows: rows.length }, decisions: [], approvals: [] } } } } }
function label(r) { return r.key ? `OP ${r.op} · ${r.client} · ${r.details.join(' / ')}` : r.code ?? r.name }
const resultPage = items => ({ items, page: 1, pageSize: 10, totalCount: items.length, totalItems: items.length, totalPages: items.length ? 1 : 0 })
page.on('pageerror', e => errors.push(e.message))
await page.route('**/api/**', async route => {
  const request = route.request(), url = new URL(request.url()), path = url.pathname
  const json = (value, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(value) })
  if (request.method() === 'GET') {
    if (path === '/api/auth/me') return json({ id: id(90), documentNumber: 'TEST', firstName: 'Admin', lastName: 'Pruebas', email: 'admin@example.test', area: null, isActive: true, mustChangePassword: false, roles: ['Administrador'], availableRoles: [{ id: id(91), name: 'Administrador' }], activeRoleIds: [id(91)], permissions })
    if (path === '/api/auth/csrf') return json({ token: 'synthetic-csrf' })
    if (path === '/api/commercial/reports/page') return json(resultPage(reports.filter(r => !r.deleted && r.name.toLowerCase().includes((url.searchParams.get('search') || '').toLowerCase()))))
    if (path === `/api/commercial/reports/${id(1)}/workspace`) return json(report())
    if (path === '/api/commercial/production-orders/page') return json(resultPage(orders.filter(o => !o.deleted)))
    if (path.startsWith('/api/commercial/trash/')) {
      const kind = path.split('/').at(-1)
      const source = kind === 'rows' ? trashedRows : (kind === 'orders' ? orders : reports).filter(r => r.deleted)
      return json(resultPage(source.map(r => ({ id: r.key ?? r.id, version: kind === 'rows' ? reports[0].version : r.version, label: label(r), deletedAt: '2026-11-18T12:00:00Z', reason: 'Prueba recuperable' }))))
    }
    return json([])
  }
  if (request.method() !== 'POST' || !['/api/commercial/trash/preview', '/api/commercial/trash/apply'].includes(path)) {
    failures.push('Unexpected mutation ' + path); return route.abort()
  }
  const command = request.postDataJSON(); mutations.push({ path, command })
  assert.equal(request.headers()['x-xsrf-token'], 'synthetic-csrf')
  assert.ok(command.reason.trim()); assert.ok(command.items.length > 0)
  const source = command.kind === 'rows' ? [...rows, ...trashedRows] : command.kind === 'orders' ? orders : reports
  const selection = source.filter(r => command.items.some(i => i.id === (r.key ?? r.id)))
  if (path.endsWith('/preview')) {
    const next = command.kind === 'rows' ? command.restore ? [...rows, ...selection] : rows.filter(r => !selection.includes(r)) : []
    return json({ token: 'c'.repeat(64), affected: selection.length, items: selection.map(r => ({ id: r.key ?? r.id, version: command.items[0].version, label: label(r) })), effects: ['La tabla, los totales y las descargas reflejarán la selección.', 'Los originales y las OP vinculadas se conservarán.'], rowsBefore: rows.length, rowsAfter: next.length, amountBefore: rows.reduce((s, r) => s + r.amount, 0), amountAfter: next.reduce((s, r) => s + r.amount, 0) })
  }
  assert.equal(command.token, 'c'.repeat(64))
  if (failApply) { failApply = false; return json({ message: 'La selección cambió. Recarga y revisa de nuevo.' }, 409) }
  if (command.kind === 'rows') {
    if (command.restore) { rows = allRows.filter(r => rows.includes(r) || selection.includes(r)); trashedRows = trashedRows.filter(r => !selection.includes(r)) }
    else { trashedRows.push(...selection); rows = rows.filter(r => !selection.includes(r)) }
    reports[0].version++
  } else for (const item of selection) { item.deleted = !command.restore; item.version++ }
  return json({ affected: selection.length, report: command.kind === 'rows' ? report() : null })
})
const dialog = () => page.getByRole('dialog', { name: 'Papelera comercial' })
const reason = () => dialog().getByRole('textbox', { name: 'Motivo' })
async function review(restoring = false) { await reason().fill(restoring ? 'Recuperar registro legítimo' : 'Retirar duplicado de prueba'); await dialog().getByRole('button', { name: restoring ? 'Revisar restauración' : 'Revisar eliminación', exact: true }).click(); await dialog().getByRole('button', { name: restoring ? 'Confirmar restauración' : 'Confirmar eliminación', exact: true }).waitFor() }
async function confirm(restoring = false) { await dialog().getByRole('button', { name: restoring ? 'Confirmar restauración' : 'Confirmar eliminación', exact: true }).click(); await dialog().waitFor({ state: 'hidden' }) }
try {
  await page.goto(base + '/commercial/reports/monthly'); await page.getByRole('button', { name: 'Eliminar Informe mensual 01', exact: true }).waitFor()
  await page.getByRole('button', { name: 'Eliminar Informe mensual 01', exact: true }).click()
  assert.equal(await dialog().getByRole('checkbox').count(), 1); assert.equal(await dialog().getByRole('checkbox').isChecked(), true)
  assert.equal(await dialog().getByRole('button', { name: 'Revisar eliminación', exact: true }).isDisabled(), true)
  await review(); await dialog().getByRole('button', { name: 'Volver', exact: true }).click(); await dialog().getByRole('button', { name: 'Cancelar', exact: true }).click()
  assert.equal(mutations.filter(m => m.path.endsWith('/apply')).length, 0); checks.push('Cancelar y volver desde vista previa no elimina; motivo obligatorio')
  await page.getByPlaceholder('Buscar por nombre o número').fill('ficticio 2'); await page.getByRole('link').filter({ hasText: 'Manager ficticio 1' }).waitFor({ state: 'hidden' })
  await page.getByRole('button', { name: 'Eliminar informes', exact: true }).click()
  assert.equal(await dialog().getByRole('checkbox').count(), 1); assert.equal(await dialog().getByRole('checkbox').isChecked(), false)
  await dialog().getByRole('checkbox').check(); await review(); await confirm()
  assert.deepEqual(mutations.at(-1).command.items.map(i => i.id), [id(2)]); checks.push('Filtrar y seleccionar elimina solo los registros explícitos de esa página')
  await page.getByRole('button', { name: 'Papelera', exact: true }).click(); await dialog().getByRole('checkbox').waitFor(); await dialog().getByRole('checkbox').check(); await review(true); await confirm(true)
  await page.getByRole('button', { name: 'Eliminar Informe mensual 02', exact: true }).waitFor(); checks.push('Informe completo recuperable con número e identidad conservados')
  await page.goto(base + `/commercial/reports/monthly/${id(1)}`); await page.getByRole('button', { name: 'Eliminar fila de OP 25863', exact: true }).waitFor()
  assert.match(await page.getByLabel('Total de VALOR_BRUT').innerText(), /365/)
  await page.getByRole('button', { name: 'Eliminar fila de OP 25863', exact: true }).click(); await review()
  assert.match(await dialog().locator('.trash-totals').innerText(), /365.*15/s); await confirm()
  await page.getByRole('button', { name: 'Eliminar fila de OP 25863', exact: true }).waitFor({ state: 'hidden' }); assert.match(await page.getByLabel('Total de VALOR_BRUT').innerText(), /15/)
  checks.push('Eliminar una fila agrupada actualiza la tabla y el total; permiso independiente de edición')
  await page.getByRole('button', { name: 'Papelera', exact: true }).click(); await dialog().getByRole('checkbox').waitFor(); await dialog().getByRole('checkbox').check(); await review(true); await confirm(true)
  await page.getByRole('button', { name: 'Eliminar fila de OP 25863', exact: true }).waitFor(); assert.match(await page.getByLabel('Total de VALOR_BRUT').innerText(), /365/); checks.push('Restaurar fila recupera sus datos y el total anterior')
  await page.getByRole('textbox', { name: 'Buscar en VENTAS MES', exact: true }).fill('25864'); await page.getByRole('button', { name: 'Eliminar fila de OP 25863', exact: true }).waitFor({ state: 'hidden' })
  await page.getByRole('button', { name: 'Eliminar filas', exact: true }).click(); assert.equal(await dialog().getByRole('checkbox').count(), 1)
  await dialog().getByRole('checkbox').check(); await review(); failApply = true; await dialog().getByRole('button', { name: 'Confirmar eliminación', exact: true }).click(); await dialog().getByRole('alert').waitFor()
  assert.equal(await dialog().getByRole('button', { name: 'Confirmar eliminación', exact: true }).count(), 0); assert.equal(rows.length, 3); checks.push('Conflicto no aplica cambios ni reutiliza la confirmación obsoleta')
  await dialog().getByRole('button', { name: 'Cerrar papelera', exact: true }).click()
  for (const width of [1024, 390, 320]) {
    await page.setViewportSize({ width, height: 1000 }); await page.getByRole('button', { name: 'Eliminar filas', exact: true }).click()
    const bounds = await dialog().boundingBox(); assert.ok(bounds.x >= 0 && bounds.x + bounds.width <= width)
    const labelBounds = await dialog().locator('.trash-choices strong').first().boundingBox()
    assert.ok(labelBounds.width > 100 && labelBounds.height < 200, 'Selection labels must remain readable beside their checkbox')
    if (out) await page.screenshot({ path: `${out}/papelera-${width}.png`, fullPage: true })
    await dialog().getByRole('button', { name: 'Cerrar papelera', exact: true }).click()
  }
  checks.push('Papelera usable sin desbordamiento en escritorio y móvil 1024/390/320 px')
  await page.goto(base + '/commercial/production-orders'); await page.getByRole('button', { name: 'Eliminar OP-2026-00020', exact: true }).click(); await review(); await confirm()
  await page.getByRole('button', { name: 'Eliminar OP-2026-00020', exact: true }).waitFor({ state: 'hidden' })
  await page.getByRole('button', { name: 'Papelera', exact: true }).click(); await dialog().getByRole('checkbox').waitFor(); await dialog().getByRole('checkbox').check(); await review(true); await confirm(true)
  await page.getByRole('button', { name: 'Eliminar OP-2026-00020', exact: true }).waitFor(); checks.push('OP admite eliminación y restauración desde su listado')
  permissions = view; await page.reload(); await page.getByRole('heading', { name: 'Órdenes de producción', exact: true }).waitFor()
  assert.equal(await page.getByRole('button', { name: 'Papelera', exact: true }).count(), 0); assert.equal(await page.getByRole('button', { name: 'Eliminar OP', exact: true }).count(), 0)
  checks.push('Perfil lector conserva consulta sin acciones de eliminación o restauración')
  assert.deepEqual(errors, []); assert.deepEqual(failures, [])
} catch (error) { failures.push(error.stack ?? error.message) }
const result = { status: failures.length ? 'failed' : 'passed', checks, failures, fakeMutations: mutations.length, realMutations: 0 }
if (out) await fs.writeFile(`${out}/result.json`, JSON.stringify(result, null, 2))
console.log(JSON.stringify(result, null, 2)); await browser.close(); if (failures.length) process.exitCode = 1
