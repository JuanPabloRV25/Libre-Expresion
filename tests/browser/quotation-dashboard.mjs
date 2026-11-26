import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
import path from 'node:path'
import os from 'node:os'
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5198'
assert.ok(['127.0.0.1', 'localhost'].includes(new URL(base).hostname))
const artifacts = process.env.PORTAL_QUOTATION_ARTIFACT_DIR ?? path.join(os.tmpdir(), 'portal-quotation-dashboard')
await fs.mkdir(artifacts, { recursive: true })
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_BROWSER_CHANNEL || undefined })
const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } })
page.setDefaultTimeout(12000)
const errors = [], unexpected = [], checks = []
page.on('pageerror', e => errors.push(e.message))
const id = '10000000-0000-0000-0000-000000000001'
let loaded = false, conflict = false, imports = 0, selectedMonth = '', lastQuery
const groups = name => [{ name, count: 1 }]
const record = { key: 'key', number: '0001-2', registered: '2026-10-01', expires: '2026-10-15', status: 'Convertida en OP', statusGroup: 'converted', client: 'Empresa ficticia', advisor: 'Asesora ficticia', type: 'Prospecto', products: ['Caja ficticia'], references: ['Referencia ficticia'], ops: [], causes: [], authors: [], lines: [], clientStates: ['Pendiente'], clientReasons: [], externalNumbers: [], approvedValue: null, conflicting: false, sourceRows: 2 }
const remote = items => ({ items, totalCount: items.length, page: 1, pageSize: 10, totalPages: 1 })
const read = month => ({ month, fingerprint: loaded ? 'fingerprint' : 'empty', source: loaded ? { id, name: 'Cotizaciones ficticias.xlsx', sha256: 'a'.repeat(64), importedAt: '2026-10-29T18:00:00Z', version: 1 } : null, readAt: '2026-10-29T18:00:00Z',
  metrics: loaded ? { quotations: 1, sourceRows: 2, clients: 1, pending: 0, unsent: 0, converted: 1, rejected: 0, approved: 0, other: 0, conflicting: 0, conversion: 1, overdue: 0, approvedValue: null, missingApprovedValues: 1 } : null,
  states: groups('Convertida en OP'), daily: [{ date: `${month}-01`, count: 1 }], advisors: groups('Asesora ficticia'), products: groups('Caja ficticia'), clients: groups('Empresa ficticia'), types: groups('Prospecto'), causes: [], authors: groups('Elaboradora ficticia'), lines: groups('Línea ficticia'),
  options: Array.from({ length: 5 }, (_, i) => ({ option: i + 1, rows: i < 2 ? 2 : 0, quotations: i < 2 ? 1 : 0, total: i < 2 ? (i + 1) * 40 : null, missing: 0 })) })
await page.route('**/api/**', async route => {
  const req = route.request(), url = new URL(req.url()), json = (body, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
  if (url.pathname === '/api/auth/me') return json({ id, firstName: 'Auxiliar', lastName: 'Ficticia', roles: ['Prueba'], availableRoles: [{ id, name: 'Prueba' }], activeRoleIds: [id], permissions: ['commercial.reports.view', 'commercial.reports.edit', 'commercial.reports.export'], isActive: true, mustChangePassword: false })
  if (url.pathname === '/api/auth/csrf') return json({ token: 'csrf' })
  if (url.pathname === '/api/commercial/quotation-dashboard') { selectedMonth = url.searchParams.get('month'); return json(read(selectedMonth)) }
  if (url.pathname.endsWith('/quotation-dashboard/preview')) return json({ fileName: 'Cotizaciones ficticias.xlsx', sha256: 'a'.repeat(64), fingerprint: 'proposal', rows: 2, quotations: 1, months: [{ month: selectedMonth, rows: 2, quotations: 1, currentVersion: 0 }] })
  if (url.pathname.endsWith('/quotation-dashboard/import')) { assert.ok(req.postData().includes('proposal')); imports++; loaded = true; return json({ alreadyApplied: false, months: [selectedMonth] }) }
  if (url.pathname.endsWith('/quotation-dashboard/records')) { lastQuery = req.postDataJSON(); return conflict ? json({ message: 'Las cotizaciones cambiaron.' }, 409) : json(remote([record])) }
  if (url.pathname.endsWith('/quotation-dashboard/lines')) return json(remote([{ sheet: 'Worksheet', row: 3, cells: Array.from({ length: 36 }, (_, i) => `Dato original ${i + 1}`), options: Array.from({ length: 5 }, () => ({ quantity: 10, unitValue: 2, total: 20 })) }]))
  unexpected.push(url.pathname); return json({ message: 'Unexpected route' }, 500)
})
try {
  await page.goto(`${base}/commercial/reports/dashboard?tab=quotations`)
  await page.getByRole('button', { name: 'Cargar informe de cotizaciones', exact: true }).waitFor()
  assert.equal(await page.getByRole('tab', { selected: true }).innerText(), 'Cotizaciones')
  assert.equal(await page.locator('.dr-kpis').count(), 0)
  await page.getByLabel('Mes de resultados', { exact: true }).fill('2026-10')
  await page.getByRole('heading', { name: 'Cotizaciones de octubre de 2026', exact: true }).waitFor()
  await page.getByLabel('Informe de cotizaciones Emlaze').setInputFiles({ name: 'Cotizaciones ficticias.xlsx', mimeType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', buffer: Buffer.from('Synthetic browser transport fixture; parser tested separately') })
  await page.getByRole('heading', { name: 'Cotizaciones ficticias.xlsx', exact: true }).waitFor()
  assert.equal(imports, 0)
  await page.getByRole('button', { name: 'Incorporar informe', exact: true }).click()
  await page.getByRole('heading', { name: 'Estados de las cotizaciones' }).waitFor()
  assert.equal(imports, 1); assert.equal(await page.locator('.dr-kpis article').count(), 4)
  assert.equal(await page.locator('.qd-option-grid article').count(), 5)
  assert.ok((await page.locator('.qd-approved').innerText()).includes('Sin dato en el informe'))
  checks.push('empty-is-unknown-explicit-preview-before-import-and-five-separate-options')
  for (const width of [1440, 1024, 390, 320]) {
    await page.setViewportSize({ width, height: 1000 })
    await page.waitForFunction(() => { const box = document.querySelector('.sidebar').getBoundingClientRect(); return innerWidth <= 820 ? box.right <= 0 : box.left >= -1 })
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), `No page overflow ${width}`)
    await page.screenshot({ path: path.join(artifacts, `quotations-${width}.png`), fullPage: true })
  }
  await page.setViewportSize({ width: 1440, height: 1000 })
  const firstDay = page.locator('.qd-daily g[role=button]').first()
  await firstDay.hover()
  await page.getByRole('tooltip').getByText('1 cotización', { exact: true }).waitFor()
  await page.screenshot({ path: path.join(artifacts, 'daily-tooltip.png'), fullPage: true })
  await firstDay.click()
  let picked = page.getByRole('dialog')
  await picked.getByRole('button', { name: 'Ver datos originales de 0001-2' }).waitFor()
  assert.equal(lastQuery.dimension, 'registered'); assert.equal(lastQuery.value, '2026-10-01')
  await picked.getByRole('button', { name: 'Cerrar panel lateral' }).click()
  await page.getByRole('heading', { name: 'Valor cotizado por opción', exact: true }).waitFor()
  await page.getByRole('button', { name: 'Cómo se calcula el valor por opción', exact: true }).focus()
  await page.getByRole('tooltip').getByText('Cada opción es una propuesta distinta', { exact: false }).waitFor()
  await page.getByRole('button', { name: 'Ver opción 2: 1 cotizaciones', exact: true }).click()
  picked = page.getByRole('dialog')
  await picked.getByRole('button', { name: 'Ver datos originales de 0001-2' }).waitFor()
  assert.equal(lastQuery.dimension, 'option'); assert.equal(lastQuery.value, '2')
  await picked.getByRole('button', { name: 'Ver datos originales de 0001-2' }).click()
  await picked.getByText('Cantidad · Opción 2', { exact: true }).waitFor()
  await picked.getByText('Precio por unidad', { exact: true }).waitFor()
  await page.screenshot({ path: path.join(artifacts, 'option-quantity-price.png'), fullPage: true })
  await picked.getByRole('button', { name: 'Cerrar panel lateral' }).click()
  await page.getByRole('heading', { name: 'Cotizaciones por modalidad', exact: true }).waitFor()
  await page.locator('.qd-modalities').getByRole('button', { name: 'Ver cotizaciones de Línea ficticia' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Ver datos originales de 0001-2' }).waitFor()
  assert.equal(lastQuery.dimension, 'line')
  await page.getByRole('dialog').getByRole('button', { name: 'Cerrar panel lateral' }).click()
  assert.equal(await page.getByText('Más información del informe', { exact: true }).count(), 0)
  checks.push('hover-day-and-month-share-click-date-options-quantities-prices-and-clear-modalities')
  checks.push('four-responsive-widths-with-visual-results')
  await page.setViewportSize({ width: 1440, height: 1000 })
  await page.getByRole('button', { name: 'Ver cotizaciones de Asesora ficticia', exact: true }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByRole('button', { name: 'Ver datos originales de 0001-2' }).waitFor()
  assert.equal(lastQuery.dimension, 'advisor'); assert.equal(lastQuery.value, 'Asesora ficticia'); assert.equal(lastQuery.fingerprint, 'fingerprint')
  await dialog.getByRole('button', { name: 'Ver datos originales de 0001-2' }).click()
  await dialog.getByText('Dato original 36', { exact: true }).waitFor()
  assert.equal(await dialog.locator('dd').count(), 36)
  await dialog.getByRole('button', { name: 'Cerrar panel lateral' }).click()
  conflict = true
  await page.getByRole('button', { name: 'Ver cotizaciones', exact: true }).click()
  await dialog.getByRole('alert').waitFor(); assert.equal(await dialog.locator('.sd-detail-list article').count(), 0)
  conflict = false; await dialog.getByRole('button', { name: 'Actualizar cotizaciones y respaldo' }).click()
  await dialog.getByRole('button', { name: 'Ver datos originales de 0001-2' }).waitFor()
  await dialog.getByRole('button', { name: 'Cerrar panel lateral' }).click()
  checks.push('filtered-drilldown-all-36-source-columns-and-stale-snapshot-recovery')
  loaded = false; await page.getByLabel('Mes de resultados', { exact: true }).fill('2026-11')
  await page.getByRole('button', { name: 'Cargar informe de cotizaciones', exact: true }).waitFor()
  assert.equal(selectedMonth, '2026-11'); assert.equal(await page.locator('.dr-kpis').count(), 0)
  assert.deepEqual(errors, []); assert.deepEqual(unexpected, [])
  const result = { status: 'passed', checks, syntheticApiOnly: true, errors, unexpected }
  await fs.writeFile(path.join(artifacts, 'result.json'), JSON.stringify(result, null, 2)); console.log(JSON.stringify(result))
} catch (e) {
  await fs.writeFile(path.join(artifacts, 'failure.json'), JSON.stringify({ message: e.message, errors, unexpected, body: await page.locator('body').innerText() }, null, 2))
  await page.screenshot({ path: path.join(artifacts, 'failure.png'), fullPage: true }); throw e
} finally { await browser.close() }
