import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5202'
assert.ok(['127.0.0.1', 'localhost'].includes(new URL(base).hostname))
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_BROWSER_CHANNEL || undefined })
const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } })
page.setDefaultTimeout(12000)
const id = '94000000-0000-0000-0000-000000000001', otherId = '94000000-0000-0000-0000-000000000002'
const rowId = n => `94000000-0000-0000-0001-${String(n).padStart(12, '0')}`
const rows = Array.from({ length: 12 }, (_, i) => ({ id: rowId(i + 1), sourceRowIds: [], date: '2026-10-30',
  client: `Cliente ficticio ${i + 1}`, product: `Caja ficticia ${i + 1}`, productCode: `PR-${i + 1}`, op: `OP-900${String(i + 1).padStart(2, '0')}`,
  selectedHistoryId: null, documentType: 'RM01', documentNumber: String(6001 + i), quantity: 10, partial: 1000, balance: '', candidateIds: [], findings: [] }))
Object.assign(rows[2], { documentNumber: '1.234.567' })
Object.assign(rows[7], { client: 'Papelería Álamo', product: 'Cajas edición especial', productCode: 'PR-0008', documentNumber: '00006008',
  documents: [{ rowId: rowId(8), documentType: 'RM01', documentNumber: '00006008' }, { rowId: 'invoice', documentType: 'FE01', documentNumber: '0009352' }] })
Object.assign(rows[11], { documentNumber: '000123456789012345678901' })
const report = { id, name: 'Informe ficticio de búsqueda', version: 1, updatedAt: '2026-10-30T20:00:00Z', sourceFile: 'Búsqueda ficticia.xlsx',
  sourceRows: [], history: [], retainedDecisions: [], findings: [], totalPending: 0, rows, canRefreshOpMatches: false,
  unlinkedDocuments: [{ rowId: 'unlinked', documentType: 'FE01', documentNumber: 'FACTURA-AJENA' }] }
const other = { ...report, id: otherId, name: 'Otro informe ficticio', rows: [{ ...rows[0], id: rowId(21), documentNumber: 'OTRO-001' }] }
const commands = [], errors = [], checks = [], facts = []
let editable = true
page.on('pageerror', error => errors.push(error.message))
page.on('dialog', dialog => dialog.accept())
await page.route('**/api/**', async route => {
  const request = route.request(), path = new URL(request.url()).pathname
  const json = (body, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
  if (path === '/api/auth/me') return json({ id, firstName: 'Auxiliar', lastName: 'Ficticia', roles: ['Auxiliar Comercial'], availableRoles: [{ id, name: 'Auxiliar Comercial' }], activeRoleIds: [id],
    permissions: ['commercial.reports.view', ...(editable ? ['commercial.reports.edit'] : [])], isActive: true, mustChangePassword: false })
  if (path === '/api/auth/csrf') return json({ token: 'rmfc-search-test' })
  if (path === '/api/commercial/rmfc/page') return json({ items: [report, other].map(r => ({ id: r.id, name: r.name, version: r.version, updatedAt: r.updatedAt, totalRows: r.rows.length, totalPending: 0 })), totalCount: 2, page: 1, pageSize: 5, totalPages: 1 })
  if (path === `/api/commercial/rmfc/${id}` && request.method() === 'PUT') {
    const body = request.postDataJSON(); commands.push(body)
    assert.equal(request.headers()['x-xsrf-token'], 'rmfc-search-test')
    assert.equal(body.version, report.version); assert.equal(body.action, 'documents'); assert.equal(body.rowId, rowId(8))
    assert.deepEqual(body.rowFields, ['client'])
    rows[7].client = body.rowValues.client; report.version++
    return json({ ...report, canEdit: editable })
  }
  if (path === `/api/commercial/rmfc/${id}/workspace`) return json({ ...report, canEdit: editable })
  if (path === `/api/commercial/rmfc/${otherId}/workspace`) return json({ ...other, canEdit: editable })
  if (request.method() !== 'GET') { commands.push({ unexpected: path }); return json({ message: 'Unexpected write in search test' }, 500) }
  return json([])
})
const search = () => page.getByRole('searchbox', { name: 'Buscar en el resultado', exact: true })
const pagination = () => page.getByRole('navigation', { name: 'Páginas del resultado RMFC' })
const visibleRows = () => page.locator('[data-row-id]:visible')
async function expectRows(expected) {
  await page.waitForFunction(ids => JSON.stringify([...document.querySelectorAll('[data-row-id]')].filter(el => el.getClientRects().length).map(el => el.dataset.rowId)) === JSON.stringify(ids), expected)
  assert.deepEqual(await visibleRows().evaluateAll(elements => elements.map(el => el.dataset.rowId)), expected)
}
async function match(name, query, expected) {
  await search().fill(query); await expectRows(expected)
  facts.push({ id: name, rows: await visibleRows().evaluateAll(elements => elements.map(el => el.dataset.rowId)) })
}
const visit = async () => { await page.goto(`${base}/commercial/reports/generation/${id}`); await search().waitFor() }
const target = process.env.PORTAL_RMFC_ARTIFACT_DIR
try {
  if (target) await fs.mkdir(target, { recursive: true })
  await visit(); await expectRows([1, 2, 3, 4, 5].map(rowId))
  await pagination().getByRole('spinbutton', { name: 'Ir a la página' }).fill('3')
  await pagination().getByRole('spinbutton', { name: 'Ir a la página' }).press('Enter')
  await expectRows([11, 12].map(rowId))
  await match('document-outside-page', '00006008', [rowId(8)])
  assert.equal(await pagination().getByRole('spinbutton').inputValue(), '1')
  await match('linked-invoice', '0009352', [rowId(8)])
  await match('linked-type', 'FE01', [rowId(8)])
  await match('assigned-op', 'OP-90008', [rowId(8)])
  await match('accent-case-words', '  PAPELERIA    alamo edición ', [rowId(8)])
  await match('product-code', 'PR-0008', [rowId(8)])
  await match('displayed-document', '1234567', [rowId(3), rowId(12)])
  await match('long-leading-zero-document', '000123456789012345678901', [rowId(12)])
  await match('unlinked-not-in-result', 'FACTURA-AJENA', [])
  await page.getByText('No hay registros que coincidan con tu búsqueda.', { exact: true }).waitFor()
  assert.equal((await page.locator('#rmfc-search-count').innerText()).trim(), '0 resultados de 12 registros')
  checks.push('Search reaches all pages and matches assigned OP, client, reference, product code and both document pairs without exposing unlinked invoices')
  checks.push('Case, accents, extra spaces, multiple words, displayed document numbers and long identifiers with leading zeros work')

  await match('all-matches-first-page', 'caja', [1, 2, 3, 4, 5].map(rowId))
  await pagination().getByRole('button', { name: 'Página siguiente' }).click()
  await expectRows([6, 7, 8, 9, 10].map(rowId))
  await match('query-resets-page', 'caja especial', [rowId(8)])
  assert.equal(await pagination().getByRole('spinbutton').inputValue(), '1')
  await search().press('Tab'); assert.equal(await page.getByRole('button', { name: 'Limpiar búsqueda' }).evaluate(el => el === document.activeElement), true)
  await page.keyboard.press('Enter'); await expectRows([1, 2, 3, 4, 5].map(rowId))
  assert.equal(await search().inputValue(), ''); assert.equal(await search().evaluate(el => el === document.activeElement), true)
  assert.equal(commands.length, 0)
  checks.push('Pagination uses the complete matching subset, resets after typing and keyboard Clear restores every record without a write')

  await match('edit-filtered-row', 'papeleria', [rowId(8)])
  await visibleRows().getByRole('button', { name: 'Editar', exact: true }).click()
  const panel = page.getByRole('dialog', { name: 'Editar registro', exact: true })
  await panel.getByLabel('Cliente', { exact: true }).fill('Cliente actualizado')
  await panel.getByRole('button', { name: 'Guardar cambios', exact: true }).click()
  await panel.getByText(/Registro guardado/).waitFor()
  await panel.getByRole('button', { name: 'Ver registro actualizado', exact: true }).click()
  await expectRows([6, 7, 8, 9, 10].map(rowId)); assert.equal(await search().inputValue(), '')
  await match('same-highlight-edit', 'actualizado', [rowId(8)])
  await visibleRows().getByRole('button', { name: 'Editar', exact: true }).click()
  await panel.getByLabel('Cliente', { exact: true }).fill('Nueva identidad ficticia')
  await panel.getByRole('button', { name: 'Guardar cambios', exact: true }).click()
  await panel.getByText(/Registro guardado/).waitFor()
  await panel.getByRole('button', { name: 'Ver registro actualizado', exact: true }).click()
  await expectRows([6, 7, 8, 9, 10].map(rowId)); assert.equal(await search().inputValue(), '')
  assert.equal(commands.length, 2)
  checks.push('Editing a found row sends its actual ID and version; successive saves reveal the updated row when its client leaves the filter')

  await search().fill('NO-COINCIDE')
  await page.getByRole('link', { name: 'Mis informes RMFC', exact: true }).click()
  await page.getByRole('link', { name: /Otro informe ficticio/ }).click()
  await search().waitFor(); assert.equal(await search().inputValue(), '')
  await expectRows([rowId(21)])
  checks.push('Opening another report resets the previous result search')

  editable = false; await visit(); assert.equal(await page.getByRole('button', { name: 'Editar', exact: true }).count(), 0)
  await match('readonly-search', '0009352', [rowId(8)])
  checks.push('Users with consultation permission can search without an edit action')
  for (const width of [1440, 390, 320]) {
    await page.setViewportSize({ width, height: 1000 }); await search().fill('0009352'); await expectRows([rowId(8)])
    assert.equal(await page.locator('.rmfc-result-search').evaluate(el => el.scrollWidth <= el.clientWidth), true)
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true)
    const box = await search().boundingBox(); assert.ok(box && box.width > 100)
    if (target) await page.screenshot({ path: `${target}/rmfc-search-${width}.png`, fullPage: true, animations: 'disabled' })
  }
  checks.push('The same search and matching results fit 1440, 390 and 320 px, with accessible labels and no horizontal overflow')
  await search().fill('NO-COINCIDE'); await expectRows([])
  await page.getByRole('button', { name: 'Limpiar búsqueda' }).click(); await expectRows([1, 2, 3, 4, 5].map(rowId))
  facts.push({ id: 'clear-restores-first-page', rows: await visibleRows().evaluateAll(elements => elements.map(el => el.dataset.rowId)) })
  assert.deepEqual(errors, [])
  const result = { status: 'passed', passed: checks.length, checks, writes: commands.length, pageErrors: errors }
  if (target) { await fs.writeFile(`${target}/result.json`, JSON.stringify(result, null, 2)); await fs.writeFile(`${target}/observed-ui.json`, JSON.stringify(facts, null, 2)) }
  console.log(JSON.stringify(result, null, 2))
} finally { await browser.close() }
