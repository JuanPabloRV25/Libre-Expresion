import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
import path from 'node:path'
import os from 'node:os'
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5198'
assert.ok(['127.0.0.1', 'localhost'].includes(new URL(base).hostname))
const output = process.env.PORTAL_TRAFICO_ARTIFACT_DIR ?? path.join(os.tmpdir(), 'traffic-source-fidelity')
await fs.mkdir(output, { recursive: true })
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_BROWSER_CHANNEL || undefined })
const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } })
const errors = [], unexpected = [], checks = [], detailQueries = []; const savedTargets = new Map(); let lastMonth = '', writes = 0
page.on('pageerror', e => errors.push(e.message))
page.setDefaultTimeout(12000)
const id = '98000000-0000-0000-0000-000000000001'
const summary = { fileName: 'Tráfico original ficticio.xlsx', sourceThrough: '2026-10-22', sourceRows: 28, sourceOrders: 27, trackedSourceOrders: 13, pendingOrders: 14, pendingRows: 14, duplicateRows: 1, statuses: [{ status: 'INVENTARIO TOTAL', orders: 13 }, { status: 'OK', orders: 14 }] }
const values = { client: 'Cliente del informe ficticio', reference: 'Referencia del informe ficticio', executive: 'Asesora del informe', productCode: '', managerIngress: '2025-01-02', delivery: '2025-02-03', agreedDelivery: '2025-02-03', quantity: 7, unitPrice: 12, orderValue: 500 }
const rows = Array.from({ length: 13 }, (_, n) => ({ id: `${id.slice(0, -2)}${String(n + 1).padStart(2, '0')}`, op: `OP${n + 1}`, version: 1, ingressDate: '2025-01-02', status: 'POR CONFIRMAR', displayStatus: 'INVENTARIO TOTAL', sourceStatus: 'INVENTARIO TOTAL', observation: '', values }))
const pending = Array.from({ length: 14 }, (_, n) => ({ op: `P${n + 1}`, reason: 'Fecha de ingreso por revisar; no se asignó una fecha de carga.', rows: [{ ...values, op: `P${n + 1}`, file: summary.fileName, sheet: 'Actual', row: n + 100, managerIngress: null, original: { B: 'REVISAR' }, sourceStatus: 'OK', remission: '', invoice: '' }] }))
const amount = { value: 0, knownSubtotal: 0, missingCount: 0, complete: true }
const remote = (items, current = 1) => ({ items: items.slice((current - 1) * 10, current * 10), totalCount: items.length, page: current, pageSize: 10, totalPages: Math.ceil(items.length / 10) })
await page.route('**/api/**', async route => {
  const u = new URL(route.request().url()), p = u.pathname
  const json = (body, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
  if (route.request().method() === 'PUT' && p.endsWith('/sales-dashboard/settings')) { writes++; savedTargets.set(u.searchParams.get('month'), route.request().postDataJSON().target); return json({ ...route.request().postDataJSON(), version: 1 }) }
  if (route.request().method() !== 'GET') { unexpected.push('write'); return json({}, 500) }
  if (p === '/api/auth/me') return json({ id, firstName: 'Auxiliar', lastName: 'Ficticia', roles: ['Prueba'], availableRoles: [{ id, name: 'Prueba' }], activeRoleIds: [id], permissions: ['commercial.reports.view', 'commercial.reports.edit', 'commercial.reports.manage_targets'], isActive: true, mustChangePassword: false })
  if (p === '/api/auth/csrf') return json({ token: 'synthetic' })
  if (p === '/api/commercial/trafico/source-summary') return json(summary)
  if (p === '/api/commercial/trafico/source-issues') return json(remote(pending, Number(u.searchParams.get('page') || 1)))
  if (p === '/api/commercial/trafico/status-groups') return json([{ id: 'novedades', name: 'Novedades', statuses: ['POR CONFIRMAR'] }])
  if (p === '/api/commercial/trafico/') { assert.equal(u.searchParams.get('pageSize'), '10'); return json(remote(rows, Number(u.searchParams.get('page') || 1))) }
  if (p === '/api/commercial/sales-dashboard/sales') {
    detailQueries.push(Object.fromEntries(u.searchParams));
    const facts = Array.from({ length: 12 }, (_, n) => ({ sale: { reportId: id, reportName: 'Informe ficticio', rowKey: `row${n}`, documentType: 'FE01', number: `F${n + 1}`, date: `${lastMonth}-12`, client: 'Cliente de venta ficticio', op: 'OP1', seller: 'Asesora ficticia', line: 'Empaques ficticios', amount: n === 11 ? 536312108 : 1 }, included: true, reason: '', provenance: [{ reportId: id, reportName: 'Informe ficticio', rowKey: `row${n}` }] }));
    return json(remote(facts, Number(u.searchParams.get('page') || 1)))
  }
  if (p === '/api/commercial/sales-dashboard/' || p === '/api/commercial/sales-dashboard') {
    const month = u.searchParams.get('month'); lastMonth = month; const target = savedTargets.get(month) ?? 500000000; const salesAmount = { value: 536312119, knownSubtotal: 536312119, missingCount: 0, complete: true }; const breakdown = { name: 'Asesora ficticia', rows: 12, salesTotal: salesAmount, complianceBase: salesAmount, target: 500000000, compliance: 1.072624238 }
    return json({ settings: { month, version: 0, monthlyIds: [id], target, sellerTargets: [{ seller: 'Asesora ficticia', target: 500000000 }], excludedLines: [] }, view: { month, automaticSources: true, availableMonths: ['2026-10'], fingerprint: 'a'.repeat(64), readAt: '2026-11-05T12:00:00Z', metrics: { salesTotal: salesAmount, complianceBase: salesAmount, target, compliance: 536312119 / target, difference: 536312119 - target, pending: amount, forecast: month === "2026-10" ? { value: null, knownSubtotal: 80, missingCount: 1, complete: false } : amount, closureProjected: null, closureEstimate: month === "2026-10" ? { value: null, knownSubtotal: 536312199, missingCount: 1, complete: false } : null }, sources: [{ id, name: 'Informe ficticio', version: 1 }], daily: [{ date: `${month}-12`, amount: salesAmount }], matrix: [], sellers: [breakdown], lines: [{ ...breakdown, name: 'Empaques ficticios' }], states: [], warnings: [{ code: 'FORECAST_PERIOD_NOT_REPORTED', count: 1, message: 'Previsión de otro mes' }], salesRows: 12, controlRows: 0, hasControl: true, controlSourcesCurrent: false, canProject: false, controlUpdatedAt: '2026-10-30T15:00:00Z', traffic: { scope: 'allTracked', asOf: '2026-11-05', sourceThrough: summary.sourceThrough, sourceSummary: summary, sourceStatuses: [{ status: 'INVENTARIO TOTAL', orders: 13 }], total: 13, delivered: 0, cancelled: 0, active: 0, overdue: 0, dueSoon: 0, withoutDelivery: 0, invalidDates: 0, distribution: [{ code: 'unconfirmed', name: 'Sin equivalencia confirmada', orders: 13 }], attention: [] } } })
  }
  unexpected.push(p); return json({}, 500)
})
try {
  for (const width of [1440, 390, 320]) {
    await page.setViewportSize({ width, height: 1000 })
    await page.goto(`${base}/commercial/reports/trafico`)
    await page.getByRole('button', { name: 'Incidencias (14)', exact: true }).waitFor()
    assert.equal(await page.locator('.trafico-board-scroll tbody tr').count(), 10)
    assert.equal(await page.locator('table').count(), 1)
    assert.equal(await page.getByText('Informe original de Tráfico', { exact: true }).count(), 0)
    assert.equal(await page.locator('.trafico-board-scroll .trafico-status').first().innerText(), 'INVENTARIO TOTAL')
    await page.waitForFunction(() => { const b = document.querySelector('.sidebar').getBoundingClientRect(); return innerWidth <= 820 ? b.right <= 0 : b.left >= -1 })
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), `Traffic overflow ${width}`)
    await page.screenshot({ path: path.join(output, `traffic-${width}.png`), fullPage: true })
    await page.getByRole('button', { name: 'Incidencias (14)', exact: true }).click()
    const incidents = page.getByRole('dialog')
    await incidents.getByRole('heading', { name: 'Incidencias de Tráfico', exact: true }).waitFor()
    await incidents.locator('.trafico-source').first().waitFor()
    assert.equal(await incidents.locator('.trafico-source').count(), 10)
    assert.equal(await incidents.locator('table').count(), 0)
    await incidents.getByRole('button', { name: 'Página siguiente' }).click()
    await incidents.getByRole('heading', { name: 'OP P14', exact: true }).waitFor()
    assert.equal(await incidents.locator('.trafico-source').count(), 4)
    await incidents.getByRole('button', { name: 'Cerrar panel lateral' }).click()
    checks.push(`single-table-and-incident-button-pagination-${width}`)
    await page.goto(`${base}/commercial/reports/dashboard?month=2026-10`)
    await page.getByRole('heading', { name: 'Estado general de Tráfico' }).waitFor()
    const closing = page.getByRole("heading", { name: "Cierre estimado", exact: true }).locator("..")
    await closing.getByText("536.312.199", { exact: true }).waitFor()
    await closing.getByText("Subtotal parcial", { exact: false }).waitFor()
    assert.equal(await page.getByText("Respaldo de los resultados", { exact: false }).count(), 0)
    checks.push(`partial-source-forecast-and-closure-visible-${width}`)
    assert.equal(await page.locator('.dr-donut strong').innerText(), '13')
    assert.equal(await page.locator('.dr-legend').innerText(), 'INVENTARIO TOTAL\n13')
    await page.getByRole('button', { name: 'Ver todas las OP de Tráfico', exact: true }).click()
    const dialog = page.getByRole('dialog')
    await dialog.getByRole('heading', { name: 'OP de Tráfico', exact: true }).waitFor()
    await dialog.locator('.sd-detail-list article').first().waitFor()
    assert.equal(await dialog.locator('.sd-detail-list article').count(), 10)
    await dialog.getByRole('button', { name: 'Página siguiente' }).click()
    await dialog.getByText('OP OP13', { exact: true }).waitFor()
    assert.equal(await dialog.locator('.sd-detail-list article').count(), 3)
    await dialog.getByRole('button', { name: 'Cerrar panel lateral' }).click()
    await page.getByRole('button', { name: 'Ver en el gráfico INVENTARIO TOTAL: 13 OP', exact: true }).press('Enter')
    await dialog.getByLabel('Estado visible del gráfico').waitFor()
    assert.equal(await dialog.getByLabel('Estado visible del gráfico').inputValue(), 'INVENTARIO TOTAL')
    await dialog.getByRole('button', { name: 'Cerrar panel lateral' }).click()
    await page.getByRole('button', { name: 'Ver OP con estado INVENTARIO TOTAL', exact: true }).click()
    await dialog.locator('.sd-detail-list article').first().waitFor()
    await dialog.getByRole('button', { name: 'Cerrar panel lateral' }).click()
    await page.getByRole('button', { name: 'Ver ventas de Asesora ficticia', exact: true }).click()
    await dialog.locator('.sd-detail-list article').first().waitFor()
    assert.equal(detailQueries.at(-1).seller, 'Asesora ficticia')
    await dialog.getByRole('button', { name: 'Cerrar panel lateral' }).click()
    await page.getByRole('button', { name: 'Ver documentos del 2026-10-12', exact: true }).press('Enter')
    await dialog.locator('.sd-detail-list article').first().waitFor()
    assert.equal(detailQueries.at(-1).day, '2026-10-12')
    await dialog.getByRole('button', { name: 'Página siguiente' }).click()
    await dialog.getByText('FE01 F12', { exact: true }).waitFor()
    assert.equal(await dialog.locator('.sd-detail-list article').count(), 2)
    await dialog.getByRole('button', { name: 'Cerrar panel lateral' }).click()
    checks.push(`clickable-daily-advisor-and-traffic-charts-${width}`)
    const changed = page.waitForResponse(response => response.url().includes('/sales-dashboard?') && response.url().includes('month=2026-02'))
    await page.getByLabel('Mes de resultados').fill('2026-02')
    await page.getByLabel('Mes de resultados').dispatchEvent('change')
    await changed
    await page.locator('.dr-donut strong').waitFor()
    assert.equal(await page.locator('.dr-donut strong').innerText(), '13')
    await page.getByText('Sin corte para este mes', { exact: true }).waitFor()
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), `Dashboard overflow ${width}`)
    await page.screenshot({ path: path.join(output, `dashboard-${width}.png`), fullPage: true })
    checks.push(`dashboard-complete-traffic-independent-of-sales-month-${width}`)
  }
  await page.getByRole('button', { name: 'Metas y cumplimiento', exact: true }).click()
  const settings = page.getByRole('dialog')
  await settings.getByLabel('Meta general (COP)', { exact: true }).fill('600000000')
  await settings.getByRole('button', { name: 'Guardar metas y cumplimiento', exact: true }).click()
  await settings.waitFor({ state: 'hidden' })
  assert.equal(savedTargets.get('2026-02'), 600000000)
  assert.equal(savedTargets.has('2026-10'), false)
  assert.equal(writes, 1)
  checks.push('monthly-general-and-advisor-target-editor-with-period-scoped-save')
  assert.deepEqual(errors, []); assert.deepEqual(unexpected, [])
  const result = { status: 'passed', syntheticApiOnly: true, checks, errors, unexpected }
  await fs.writeFile(path.join(output, 'result.json'), JSON.stringify(result, null, 2)); console.log(JSON.stringify(result))
} catch (error) {
  await fs.writeFile(path.join(output, 'failure.json'), JSON.stringify({ message: error.message, errors, unexpected, body: await page.locator('body').innerText() }, null, 2))
  await page.screenshot({ path: path.join(output, 'failure.png'), fullPage: true }); throw error
} finally { await browser.close() }
