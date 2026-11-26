import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
import path from 'node:path'
import os from 'node:os'
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5196'
assert.ok(['127.0.0.1', 'localhost'].includes(new URL(base).hostname))
const artifacts = process.env.PORTAL_DASHBOARD_ARTIFACT_DIR ?? path.join(os.tmpdir(), 'portal-dashboard-results')
await fs.mkdir(artifacts, { recursive: true })
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_BROWSER_CHANNEL || undefined })
const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } })
const errors = [], unexpected = [], checks = []
page.on('pageerror', error => errors.push(error.message))
page.setDefaultTimeout(12000)
let empty = false, conflict = false, editable = false, settingsConflict = false, writes = 0, selectedMonth = '', lastDetail = '', lastLine = '', saved = null, partial = false, latestMode = false, sourceScenarioMode = false
const amount = value => ({ value, knownSubtotal: value ?? 0, missingCount: value === null ? 1 : 0, complete: value !== null })
const id = '96000000-0000-0000-0000-000000000001'
function view(month) {
  const isEmpty = empty || latestMode && month !== '2026-10'
  const sales = isEmpty ? null : 8000000
  const metrics = { salesTotal: amount(sales), complianceBase: amount(sales), target: null, compliance: null, difference: null, pending: amount(isEmpty ? null : 3500000), forecast: amount(isEmpty ? null : 1500000), closureProjected: null }
  if (partial) { metrics.salesTotal = { ...amount(null), knownSubtotal: 8000000 }; metrics.complianceBase = { ...amount(null), knownSubtotal: 8000000 }; metrics.inProgress = { ...amount(null), knownSubtotal: 3500000 } }
  if (sourceScenarioMode) { metrics.forecast = amount(0); metrics.closureProjected = sales }
  const group = (name, value) => ({ name, rows: 1, salesTotal: amount(value), complianceBase: amount(value), target: null, compliance: null })
  const traffic = { asOf: '2026-10-27', total: isEmpty ? 0 : 10, delivered: isEmpty ? 0 : 4, active: isEmpty ? 0 : 5, cancelled: isEmpty ? 0 : 1, overdue: isEmpty ? 0 : 2, dueSoon: isEmpty ? 0 : 1, withoutDelivery: isEmpty ? 0 : 1, invalidDates: 0,
    distribution: [{ code: 'delivered', name: 'Entregadas', orders: isEmpty ? 0 : 4 }, { code: 'within', name: 'Activas en plazo', orders: isEmpty ? 0 : 2 }, { code: 'overdue', name: 'Activas vencidas', orders: isEmpty ? 0 : 2 }, { code: 'missing', name: 'Sin fecha de entrega', orders: isEmpty ? 0 : 1 }, { code: 'invalid', name: 'Fechas por revisar', orders: 0 }, { code: 'cancelled', name: 'Anuladas', orders: isEmpty ? 0 : 1 }],
    attention: isEmpty ? [] : [{ id, op: '00031', delivery: '2026-10-23', status: 'PEGANDO', timing: { state: 'overdue', message: 'Vencida · 2 días hábiles de retraso' } }] }
  return { settings: { month, version: 0, monthlyIds: isEmpty ? [] : [id], target: null, sellerTargets: [], excludedLines: [], updatedAt: null, ...(saved ?? {}) }, view: { fingerprint: 'a'.repeat(64), readAt: '2026-10-27T18:00:00Z', month, automaticSources: true, availableMonths: latestMode ? ['2026-10'] : [], sourceScenario: sourceScenarioMode ? { month, salesBase: sales, forecast: 0, closure: sales, sheet: 'Resumen ficticio', cells: ['C6', 'C20', 'C25'] } : null, metrics, traffic, matrix: isEmpty ? [] : [{ seller: 'Asesora ficticia', line: 'Empaques ficticios', salesTotal: amount(8500000), complianceBase: amount(8500000), rows: 1 }],
    sources: isEmpty ? [] : [{ id, name: 'Mensual final ficticio', version: 4, updatedAt: '2026-10-27T17:00:00Z' }],
    sellers: isEmpty ? [] : [group('Asesora ficticia', 8500000), group('Ajuste ficticio', -500000)], lines: isEmpty ? [] : [group('Empaques ficticios', 8000000)],
    daily: isEmpty ? [] : [{ date: `${month}-01`, amount: amount(8500000) }, { date: `${month}-15`, amount: amount(-500000) }],
    states: isEmpty ? [] : [{ status: 'Planta', orders: 2, pending: amount(3500000) }, { status: 'Entregado', orders: 4, pending: amount(0) }],
    warnings: isEmpty ? [{ code: 'NO_MONTHLY_SOURCES', message: 'No hay informes mensuales finales aprobados con registros para este mes.', count: 1 }] : [],
    salesRows: isEmpty ? 0 : 12, controlRows: isEmpty ? 0 : 1, hasControl: !empty, controlSourcesCurrent: !empty, canProject: false, controlUpdatedAt: isEmpty ? null : '2026-10-27T17:00:00Z' } }
}
const remote = (values, current = 1) => ({ items: values.slice((current - 1) * 10, current * 10), totalCount: values.length, page: current, pageSize: 10, totalPages: Math.ceil(values.length / 10) })
await page.route('**/api/**', async route => {
  const request = route.request(), url = new URL(request.url())
  const json = (body, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
  if (request.method() === 'PUT' && editable && url.pathname.endsWith('/settings')) { writes++; if (settingsConflict) return json({ message: 'La configuración cambió. Recarga antes de guardar.' }, 409); saved = request.postDataJSON(); return json({ ...view(selectedMonth).settings, ...saved, month: selectedMonth, version: 1 }) }
  if (request.method() !== 'GET') { writes++; return json({ message: 'Unexpected write' }, 500) }
  if (url.pathname === '/api/auth/csrf') return json({ token: 'csrf-de-prueba' })
  if (url.pathname === '/api/auth/me') return json({ id, firstName: 'Auxiliar', lastName: 'Ficticia', email: 'ficticia@example.invalid', roles: ['Prueba'], availableRoles: [{ id, name: 'Prueba' }], activeRoleIds: [id], permissions: editable ? ['commercial.reports.view', 'commercial.reports.edit', 'commercial.reports.manage_targets'] : ['commercial.reports.view'], isActive: true, mustChangePassword: false })
  if (url.pathname === '/api/commercial/sales-dashboard' || url.pathname === '/api/commercial/sales-dashboard/') {
    assert.equal(url.searchParams.get('automatic'), 'true')
    selectedMonth = url.searchParams.get('month'); return json(view(selectedMonth))
  }
  if (url.pathname === '/api/commercial/sales-dashboard/sales') {
    assert.equal(url.searchParams.get('automatic'), 'true'); assert.equal(url.searchParams.get('fingerprint'), 'a'.repeat(64))
    lastDetail = url.searchParams.get('seller') || url.searchParams.get('line') || 'all'; lastLine = url.searchParams.get('line') || ''
    if (conflict) return json({ message: 'Los datos cambiaron. Actualiza los resultados.' }, 409)
    const facts = Array.from({ length: 12 }, (_, index) => ({ sale: { reportId: id, reportName: 'Mensual final ficticio', rowKey: `row-${index}`, number: `F${index}`, documentType: 'FE', date: `${selectedMonth}-01`, client: 'Cliente ficticio', op: '00031', line: 'Empaques ficticios', seller: 'Asesora ficticia', amount: 8000000, isRemission: false }, included: true, inComplianceBase: true, reason: '', provenance: [{ reportId: id, reportName: 'Mensual final ficticio', rowKey: `row-${index}` }] }))
    return json(remote(facts, Number(url.searchParams.get('page'))))
  }
  if (url.pathname === '/api/commercial/sales-dashboard/control') return json(remote([{ row: { id, op: '00031', status: 'Planta', calculated: { values: { client: 'Cliente ficticio', orderValue: 8000000 }, invoiced: 4500000, pending: 3500000 } }, forecastAmount: 1500000, reason: '' }]))
  unexpected.push(url.pathname); return json({ message: 'Unexpected route' }, 500)
})
try {
  await page.goto(`${base}/commercial/reports/dashboard`)
  await page.getByRole('heading', { name: 'Facturación por día', exact: true }).waitFor()
  assert.equal(await page.getByRole('button', { name: 'Ver demostración', exact: true }).count(), 0)
  assert.equal(await page.getByRole('button', { name: 'Configurar período' }).count(), 0)
  assert.equal(await page.locator('select').count(), 2)
  assert.equal(await page.locator('input').count(), 1)
  assert.equal(await page.locator('.dr-kpis article').count(), 4)
  assert.equal(await page.locator('.dr-daily svg rect').count(), 2)
  assert.equal(await page.locator('.dr-daily-negative').count(), 1)
  assert.equal(await page.locator('.dr-negative-bar').count(), 1)
  assert.equal(await page.locator('.dr-legend li').count(), 6)
  await page.getByText('Vencida · 2 días hábiles de retraso', { exact: true }).waitFor()
  checks.push('automatic-source-backed-results-with-matrix-filters-and-no-demo')
  for (const width of [1440, 1024, 390, 320]) {
    await page.setViewportSize({ width, height: 1000 })
    await page.waitForFunction(() => { const box = document.querySelector('.sidebar').getBoundingClientRect(); return innerWidth <= 820 ? box.right <= 0 : box.left >= -1 })
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), `No page overflow ${width}`)
    await page.screenshot({ path: path.join(artifacts, `results-${width}.png`), fullPage: true })
  }
  checks.push('four-responsive-widths-and-signed-charts')
  await page.setViewportSize({ width: 1440, height: 1000 })
  await page.getByRole('button', { name: 'Ver ventas de Asesora ficticia', exact: true }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByText('Cliente ficticio', { exact: true }).first().waitFor()
  assert.equal(lastDetail, 'Asesora ficticia')
  assert.equal(await dialog.locator('.sd-detail-list article').count(), 10)
  await dialog.getByRole('button', { name: 'Página siguiente' }).click()
  await dialog.getByText('FE F11', { exact: true }).waitFor()
  assert.equal(await dialog.locator('.sd-detail-list article').count(), 2)
  await dialog.getByText('Ver procedencia', { exact: true }).first().click()
  await dialog.getByRole('link', { name: 'Mensual final ficticio' }).first().waitFor()
  await dialog.getByRole('button', { name: 'Cerrar panel lateral' }).click()
  conflict = true
  await page.getByRole('button', { name: 'Ver documentos', exact: true }).click()
  await dialog.getByRole('alert').waitFor()
  assert.equal(await dialog.locator('.sd-detail-list article').count(), 0)
  conflict = false
  await dialog.getByRole('button', { name: 'Actualizar resultados y detalle' }).click()
  await dialog.getByText('Cliente ficticio', { exact: true }).first().waitFor()
  await dialog.getByRole('button', { name: 'Cerrar panel lateral' }).click()
  checks.push('drilldown-source-provenance-pagination-and-snapshot-conflict')
  await page.locator('.cd-matrix tbody tr').filter({ hasText: 'Asesora ficticia' }).locator('td button').first().click()
  await dialog.getByText('Cliente ficticio', { exact: true }).first().waitFor()
  assert.equal(lastDetail, 'Asesora ficticia'); assert.equal(lastLine, 'Empaques ficticios')
  await dialog.getByRole('button', { name: 'Cerrar panel lateral' }).click()
  checks.push('matrix-cell-drilldown-keeps-both-dimensions')
  await page.locator('.cd-state-grid button').filter({ hasText: 'Planta' }).click()
  await dialog.getByText('OP 00031', { exact: true }).waitFor()
  await dialog.getByRole('button', { name: 'Cerrar panel lateral' }).click()
  await page.getByText('Ver datos y observaciones', { exact: true }).click()
  await page.getByRole('link', { name: 'Mensual final ficticio', exact: true }).waitFor()
  checks.push('control-detail-and-collapsed-source-inspection')
  empty = true
  await page.getByLabel('Mes de resultados', { exact: true }).fill('2026-11')
  await page.getByText('No hay facturación final registrada en este mes.', { exact: true }).waitFor()
  assert.equal(selectedMonth, '2026-11')
  assert.equal(await page.locator('.dr-kpis article').nth(2).locator('.sd-amount').innerText(), 'Sin meta registrada')
  assert.ok((await page.locator('.dr-kpis article').first().innerText()).includes('Sin determinar'))
  assert.equal(await page.locator('.dr-daily svg').count(), 0)
  assert.equal(await page.getByRole('button', { name: 'Configurar período' }).count(), 0)
  checks.push('month-changes-all-results-and-empty-is-not-invented-zero-sales')
  assert.equal(writes, 0)
  empty = false; editable = true
  await page.reload()
  await page.getByRole('button', { name: 'Metas y cumplimiento', exact: true }).click()
  await dialog.getByRole('heading', { name: 'Metas y base de cumplimiento' }).waitFor()
  assert.equal(await page.getByLabel('Mes de resultados', { exact: true }).isDisabled(), true)
  await dialog.getByLabel('Meta general (COP)', { exact: true }).fill('123.45')
  await dialog.getByLabel('Agregar asesor', { exact: true }).fill('Asesor nuevo ficticio')
  await dialog.getByRole('button', { name: 'Agregar', exact: true }).click()
  await dialog.getByLabel('Asesor nuevo ficticio', { exact: true }).fill('0')
  await dialog.getByRole('checkbox', { name: 'Empaques ficticios', exact: true }).uncheck()
  settingsConflict = true
  await dialog.getByRole('button', { name: 'Guardar metas y cumplimiento', exact: true }).click()
  await dialog.getByRole('alert').waitFor()
  assert.equal(await dialog.getByLabel('Meta general (COP)', { exact: true }).inputValue(), '123.45')
  settingsConflict = false
  await dialog.getByRole('button', { name: 'Guardar metas y cumplimiento', exact: true }).click()
  await dialog.waitFor({ state: 'hidden' })
  assert.equal(saved.target, 123.45); assert.equal(saved.sellerTargets.find(t => t.seller === 'Asesor nuevo ficticio').target, 0)
  assert.deepEqual(saved.excludedLines, ['Empaques ficticios']); assert.equal(writes, 2)
  checks.push('authorized-targets-zero-versus-empty-configurable-lines-and-conflict-retains-draft')
  sourceScenarioMode = true
  await page.reload()
  await page.getByRole('heading', { name: 'Cierre estimado', exact: true }).locator('..').getByText('8.000.000', { exact: true }).waitFor()
  await page.getByText('Escenario de Resumen ficticio', { exact: false }).waitFor()
  await page.getByRole('heading', { name: 'Expectativa del mes', exact: true }).locator('..').getByText('0', { exact: true }).waitFor()
  checks.push('explicit-workbook-scenario-preserves-zero-forecast-and-source-reference')
  sourceScenarioMode = false
  partial = true
  await page.reload()
  await page.locator('.dr-kpis article').first().getByText('Subtotal parcial', { exact: false }).waitFor()
  assert.equal(await page.locator('.dr-kpis article').first().locator('.sd-amount').innerText(), '8.000.000')
  await page.getByRole('heading', { name: 'Pedidos en curso', exact: true }).locator('..').getByText('3.500.000', { exact: true }).waitFor()
  checks.push('known-subtotals-stay-visible-with-explicit-partial-label')
  partial = false; saved = null; latestMode = true
  await page.reload()
  await page.getByText('Se muestra el último mes con ventas disponibles.', { exact: false }).waitFor()
  assert.equal(await page.getByLabel('Mes de resultados', { exact: true }).inputValue(), '2026-10')
  assert.equal(selectedMonth, '2026-10')
  await page.getByLabel('Mes de resultados', { exact: true }).fill('2026-09')
  await page.getByText('No hay facturación final registrada en este mes.', { exact: true }).waitFor()
  assert.equal(await page.getByLabel('Mes de resultados', { exact: true }).inputValue(), '2026-09')
  checks.push('default-opens-latest-available-month-and-manual-selection-is-respected')
  assert.deepEqual(errors, []); assert.deepEqual(unexpected, [])
  const result = { status: 'passed', checks, syntheticApiOnly: true, businessWrites: 0, mockedSettingsRequests: writes, errors, unexpected }
  await fs.writeFile(path.join(artifacts, 'result.json'), JSON.stringify(result, null, 2)); console.log(JSON.stringify(result))
} catch (error) {
  await fs.writeFile(path.join(artifacts, 'failure.json'), JSON.stringify({ message: error.message, errors, unexpected, body: await page.locator('body').innerText() }, null, 2))
  await page.screenshot({ path: path.join(artifacts, 'failure.png'), fullPage: true }); throw error
} finally { await browser.close() }
