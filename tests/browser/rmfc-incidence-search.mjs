import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5204'
assert.ok(['127.0.0.1', 'localhost'].includes(new URL(base).hostname))
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_BROWSER_CHANNEL || undefined })
const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } })
page.setDefaultTimeout(12000)
const id = '97000000-0000-0000-0000-000000000001', historyId = '97000000-0000-0000-0000-000000000002'
const clients = ['Árbol Editorial', 'Cliente Beta', 'Árbol Editorial', 'Gamma', 'Delta', 'Beta', 'Zeta', 'Élite Comercial', 'Sigma', 'Beta', 'Élite Comercial']
const products = ['Etiqueta estrella', 'Libro corto', 'Caja azul', 'Rollo adhesivo', 'Etiqueta especial', 'Cuaderno rojo', 'Caja', 'Bolsa', 'Rollos', 'Sticker', 'Etiqueta']
const codes = ['ED001', 'LI002', 'EM003', 'RL004', 'ET005', 'CU006', 'EM007', 'BO008', 'RO009', 'ST010', 'ET011']
const invoices = { 0: '09001', 3: '9123', 6: '9876', 10: '9876' }
const rows = clients.map((client, i) => ({ id: `r${i + 1}`, sourceRowIds: [], date: '2026-10-03', client, product: products[i], productCode: codes[i],
  op: i === 4 ? 'OP-PREVIA-5' : '', selectedHistoryId: null, documentType: 'RM01', documentNumber: i === 0 ? '08001' : String(8001 + i),
  quantity: 5, partial: 1250, balance: 'Saldo conservado', candidateIds: [historyId], findings: [],
  documents: [{ rowId: `r${i + 1}`, documentType: 'RM01', documentNumber: i === 0 ? '08001' : String(8001 + i) },
    { rowId: null, documentType: invoices[i] ? 'FE01' : '', documentNumber: invoices[i] ?? '' }] }))
const findings = rows.map((row, i) => ({ id: `f${i + 1}`, rowId: row.id, field: 'op', code: 'confirmation_required',
  message: i === 2 ? 'Hay varias OP posibles.' : 'Confirma la OP que corresponde al registro.', sourceRowIds: [] }))
findings.push({ id: 'f12', rowId: 'retired', field: 'op', code: 'retained_decision', message: 'Hay una decisión anterior para revisar.', sourceRowIds: ['old-source'], retainedId: 'retained' })
const source = { id: 'old-source', excelRow: 2, sheet: 'Hoja1', sourceCells: {}, mcnVincula: '', vinNombre: 'Cliente histórico', mcnProduct: 'OLD', proNombre: 'Producto anterior',
  mcnFecha: '2026-01-03', mcnTipoDoc: 'RM01', mcnNumeDoc: '7000', mcnCantid: 5, mcnParciO: 1250 }
const report = { id, name: 'Incidencias ficticias', version: 3, updatedAt: '2026-11-06T18:00:00Z', sourceFile: 'Entrada ficticia.xlsx',
  sourceRows: [source], history: [], rows, findings, retainedDecisions: [{ id: 'retained', rowId: 'retired', field: 'op', value: 'OP-ANTERIOR', reason: 'Cambió la composición.', sourceRowIds: ['old-source'], reviewed: false }], totalPending: 12,
  referenceSources: [{ id, fileName: 'Complemento ficticio.xlsx', linkedRecords: 4 }], canRefreshOpMatches: false }
// Reviewed expectations are explicit. They never call the UI's normalizer or filter.
const expected = [
  { id: 'all-first-page', visible: ['f1','f2','f3','f4','f5'], total: 12 },
  { id: 'last-page', visible: ['f11','f12'], total: 12 },
  { id: 'accent-case-insensitive', visible: ['f1','f3'], total: 12 },
  { id: 'combined-terms', visible: ['f3'], total: 12 },
  { id: 'product-code-beyond-first-page', visible: ['f7'], total: 12 },
  { id: 'related-document', visible: ['f7','f11'], total: 12 },
  { id: 'leading-zero-document', visible: ['f1'], total: 12 },
  { id: 'saved-op', visible: ['f5'], total: 12 },
  { id: 'finding-message', visible: ['f3'], total: 12 },
  { id: 'retained-source-client', visible: ['f12'], total: 12 },
  { id: 'retained-source-document', visible: ['f12'], total: 12 },
  { id: 'retained-op', visible: ['f12'], total: 12 },
  { id: 'empty-search', visible: [], total: 12 },
  { id: 'failed-save-keeps-count', visible: ['f7','f11'], total: 12 },
  { id: 'saved-op-reduces-global-count', visible: ['f11'], total: 11 },
  { id: 'conflict-keeps-confirmed-count', visible: ['f11'], total: 11 },
  { id: 'readonly-search', visible: ['f11'], total: 11 },
]
let editable = true, failSave = false, conflict = false, holdSave, releaseSave, workspaceReads = 0
const requests = [], errors = [], checks = [], observed = []
page.on('pageerror', e => errors.push(e.message)); page.on('dialog', dialog => dialog.accept())
const dto = () => structuredClone({ ...report, canEdit: editable })
await page.route('**/api/**', async route => {
  const request = route.request(), pathname = new URL(request.url()).pathname
  const json = (body, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
  if (pathname === '/api/auth/me') return json({ id, firstName: 'Auxiliar', lastName: 'Ficticia', roles: ['Auxiliar Comercial'], availableRoles: [{ id, name: 'Auxiliar Comercial' }], activeRoleIds: [id],
    permissions: ['commercial.reports.view', ...(editable ? ['commercial.reports.edit'] : [])], isActive: true, mustChangePassword: false })
  if (pathname === '/api/auth/csrf') return json({ token: 'case-search-csrf' })
  if (pathname.endsWith('/workspace')) { workspaceReads++; return json(dto()) }
  if (pathname.endsWith('/history/page')) return json({ items: [{ id: historyId, revision: 1, op: 'OP-TEST-007', client: 'Zeta', reference: 'Caja', product: 'Caja', productCode: 'EM007', nit: '' }], totalCount: 1, page: 1, pageSize: 5, totalPages: 1 })
  if (request.method() === 'PUT' && pathname === `/api/commercial/rmfc/${id}`) {
    const body = request.postDataJSON(); requests.push(body)
    assert.equal(request.headers()['x-xsrf-token'], 'case-search-csrf'); assert.equal(body.version, report.version); assert.equal(body.action, 'op')
    if (holdSave) await holdSave
    if (failSave) return json({ message: 'Guardado ficticio interrumpido.' }, 503)
    if (conflict) { report.version++; return json({ message: 'Otra sesión cambió el informe.' }, 409) }
    assert.equal(body.rowId, 'r7'); assert.equal(body.historyId, historyId)
    rows[6].op = 'OP-TEST-007'; rows[6].selectedHistoryId = historyId
    report.findings = findings.filter(f => f.id !== 'f7'); report.totalPending = 11; report.version++
    return json(dto())
  }
  assert.equal(request.method(), 'GET', `Unexpected mutation ${pathname}`); return json([])
})
const panel = () => page.getByRole('dialog', { name: 'Resolver incidencias', exact: true })
const input = () => panel().getByRole('searchbox', { name: 'Buscar incidencias', exact: true })
const button = () => page.getByRole('button', { name: /Resolver incidencias de OP/ })
const counter = async () => Number((await button().locator('.rmfc-count').innerText()).replace(/\D/g,''))
const pages = () => panel().getByRole('navigation', { name: 'Páginas de incidencias RMFC' })
async function snapshot(name) {
  const wanted = expected.find(e => e.id === name)
  const fact = { id: name, visible: await panel().locator('.rmfc-case-list [data-finding-id]').evaluateAll(nodes => nodes.map(n => n.dataset.findingId)), total: await counter() }
  assert.deepEqual(fact, wanted); observed.push(fact)
}
async function search(query, name) { await input().fill(query); await snapshot(name) }
try {
  await page.goto(`${base}/commercial/reports/generation/${id}`); await button().click(); await input().waitFor()
  await snapshot('all-first-page'); assert.equal(await counter(), 12)
  await pages().getByRole('spinbutton', { name: 'Ir a la página' }).fill('3'); await pages().getByRole('spinbutton').press('Tab'); await snapshot('last-page')
  await search('  ARBOL  ', 'accent-case-insensitive'); assert.equal(await pages().getByRole('spinbutton').inputValue(), '1')
  await search('arbol   caja', 'combined-terms'); await panel().locator('.rmfc-case-content').getByText('Caja azul', { exact: true }).waitFor()
  await search('em007', 'product-code-beyond-first-page')
  await search('FE01 9876', 'related-document'); await panel().locator('.rmfc-case-documents').getByText('FE01 9876', { exact: true }).waitFor()
  await search('08001', 'leading-zero-document'); await search('OP-PREVIA-5', 'saved-op'); await search('varias OP', 'finding-message')
  await search('cliente historico', 'retained-source-client'); await search('7000', 'retained-source-document'); await search('op-anterior', 'retained-op')
  await panel().getByText('Dato anterior: OP-ANTERIOR', { exact: true }).waitFor()
  await search('SIN-COINCIDENCIA', 'empty-search'); assert.equal(await panel().locator('.rmfc-case-content').count(), 0)
  await panel().getByText('No hay incidencias pendientes que coincidan con esta búsqueda.', { exact: true }).waitFor()
  assert.equal(requests.length, 0)
  checks.push('Search covers all pending cases before pagination, ignores accents/case/spaces and combines terms without altering the global OP count')
  checks.push('Both document pairs, product code, saved OP, finding reason and retained decisions with original source context are searchable; zero results never display an unrelated detail')
  await panel().getByRole('button', { name: 'Limpiar búsqueda de incidencias' }).click(); assert.equal(await input().inputValue(), ''); assert.equal(await input().evaluate(n => n === document.activeElement), true)
  await input().fill('FE01 9876'); await panel().getByRole('radio').check()
  await panel().getByRole('status').filter({ hasText: 'Tienes cambios sin guardar.' }).waitFor(); assert.equal(await input().isDisabled(), true)
  assert.equal(await pages().getByRole('spinbutton').isDisabled(), true)
  failSave = true; holdSave = new Promise(resolve => { releaseSave = resolve })
  await panel().getByRole('button', { name: 'Guardar OP', exact: true }).click(); await panel().getByRole('button', { name: 'Guardando…', exact: true }).waitFor()
  assert.equal(await counter(), 12); assert.equal(await input().isDisabled(), true)
  releaseSave(); holdSave = undefined
  await panel().getByRole('alert').filter({ hasText: 'interrumpido' }).waitFor(); await snapshot('failed-save-keeps-count'); assert.equal(await input().inputValue(), 'FE01 9876')
  await panel().getByRole('button', { name: 'Cancelar edición', exact: true }).click(); assert.equal(await input().isEnabled(), true)
  checks.push('Dirty or in-flight edits lock search and pagination; failures retain the selection, query and authoritative count without losing a draft')
  failSave = false; await panel().getByRole('radio').check(); await panel().getByRole('button', { name: 'Guardar OP', exact: true }).click()
  await panel().getByRole('status').filter({ hasText: 'OP guardada' }).waitFor(); await snapshot('saved-op-reduces-global-count')
  assert.equal(await input().inputValue(), 'FE01 9876'); assert.equal(await panel().locator('.rmfc-case.selected').getAttribute('data-finding-id'), 'f11')
  assert.equal(await panel().getByRole('heading', { name: 'Incidencias de OP 11', exact: true }).count(), 1)
  checks.push('Confirmed OP save changes global button and panel counts from 12 to 11, removes the resolved case and retains the filtered query and next matching detail')
  conflict = true; await panel().getByRole('radio').check(); await panel().getByRole('button', { name: 'Guardar OP', exact: true }).click()
  await panel().getByRole('alert').filter({ hasText: 'otra sesión' }).waitFor(); await snapshot('conflict-keeps-confirmed-count'); assert.equal(await input().inputValue(), 'FE01 9876')
  await panel().getByRole('button', { name: 'Cargar última versión', exact: true }).click(); await button().waitFor()
  checks.push('Version conflicts retain the confirmed count and pending draft until an explicit authoritative reload')
  editable = false; await page.reload(); await button().click(); await input().fill('FE01 9876'); await snapshot('readonly-search')
  assert.equal(await panel().getByRole('button', { name: 'Guardar OP', exact: true }).count(), 0); assert.equal(await input().isEnabled(), true)
  checks.push('Consultation-only users search and read the same cases without gaining save actions')
  const out = process.env.PORTAL_RMFC_ARTIFACT_DIR
  if (out) await fs.mkdir(out, { recursive: true })
  for (const width of [1440,390,320]) {
    await page.setViewportSize({ width, height: 1000 }); assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
    assert.equal(await input().inputValue(), 'FE01 9876')
    if (out) await page.screenshot({ path: `${out}/incidences-${width}.png`, fullPage: true, animations: 'disabled' })
  }
  checks.push('The single side panel, search and matching document context fit 1440/390/320 px without an additional permanent table')
  assert.deepEqual(errors, []); assert.equal(requests.length, 3)
  const result = { status: 'passed', checks, passed: checks.length, failures: [], mockSaveRequests: requests.length, workspaceReads, browserErrors: errors }
  if (out) {
    await fs.writeFile(`${out}/result.json`, JSON.stringify(result,null,2)); await fs.writeFile(`${out}/observed-ui.json`,JSON.stringify(observed,null,2)); await fs.writeFile(`${out}/expected-ui.json`,JSON.stringify(expected,null,2))
  }
  console.log(JSON.stringify(result,null,2))
} finally { releaseSave?.(); await browser.close() }
