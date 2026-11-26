import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5203'
assert.ok(['127.0.0.1', 'localhost'].includes(new URL(base).hostname))
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_BROWSER_CHANNEL || undefined })
const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } })
page.setDefaultTimeout(12000)
const id = '96000000-0000-0000-0000-000000000001'
const rows = Array.from({ length: 10 }, (_, i) => ({ id: `record-${i + 1}`, sourceRowIds: [], date: '2026-10-03', client: `Cliente ficticio ${i + 1}`,
  product: `Caja ficticia ${i + 1}`, productCode: `TEST-${i + 1}`, op: i === 6 ? 'OP-HUMANA' : '', selectedHistoryId: null,
  documentType: 'RM01', documentNumber: String(7101 + i), quantity: 5, partial: 1250, balance: 'saldo conservado', candidateIds: [], findings: [] }))
const report = { id, name: 'Conciliación ficticia', version: 2, updatedAt: '2026-11-06T18:00:00Z', sourceFile: 'Entrada ficticia.xlsx',
  sourceRows: [], history: [], rows, retainedDecisions: [], findings: [], totalPending: 0, canRefreshOpMatches: false }
let editable = true, failPreview = false, conflict = false, holdApply, releaseApply
let previewCalls = 0, applies = 0, reads = 0
const errors = [], checks = [], observed = [], unexpected = []
page.on('pageerror', e => errors.push(e.message))
const dto = () => structuredClone({ ...report, canEdit: editable })
const links = rows.slice(0, 7).map(r => ({ rowId: r.id, documentType: r.documentType, documentNumber: r.documentNumber,
  client: r.client, product: r.product, relatedType: 'FE01', relatedNumber: String(Number(r.documentNumber) + 2000), evidence: {} }))
const opLinks = rows.slice(0, 6).map(r => ({ rowId: r.id, documentType: r.documentType, documentNumber: r.documentNumber, client: r.client, product: r.product, op: 'TEST-OP-1' }))
report.findings = rows.filter(r => !r.op).map(r => ({ id: `${r.id}:op`, rowId: r.id, field: 'op', code: 'repeated', message: 'Revisar OP', sourceRowIds: [] }))
report.totalPending = report.findings.length
let reconciled = false
const plan = () => ({ version: report.version, fileName: 'Consolidado ficticio.xlsx', sha256: 'a'.repeat(64), sheet: 'Diario', token: 'fixed-test-token',
  totalRows: 10, preserved: reconciled ? 7 : 0, matched: reconciled ? 0 : 7, links: reconciled ? [] : links, changedRows: reconciled ? 0 : 7,
  ops: { links: reconciled ? [] : opLinks, unresolved: rows.slice(7).map(r => ({ rowId: r.id, documentNumber: r.documentNumber, reason: 'La OP histórica corresponde a otro cliente.' })) },
  unresolved: rows.slice(7).map(r => ({ rowId: r.id, documentNumber: r.documentNumber, reason: 'Dos facturas contradictorias.' })), warnings: [] })
await page.route('**/api/**', async route => {
  const request = route.request(), path = new URL(request.url()).pathname
  const json = (body, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
  if (path === '/api/auth/me') return json({ id, firstName: 'Auxiliar', lastName: 'Ficticia', roles: ['Auxiliar Comercial'], availableRoles: [{ id, name: 'Auxiliar Comercial' }], activeRoleIds: [id],
    permissions: ['commercial.reports.view', ...(editable ? ['commercial.reports.edit'] : [])], isActive: true, mustChangePassword: false })
  if (path === '/api/auth/csrf') return json({ token: 'reconciliation-csrf' })
  if (path.endsWith('/workspace')) { reads++; return json(dto()) }
  if (path.includes('/reconciliation') && request.method() === 'POST') {
    assert.ok(path.includes('/reconciliation/ops'))
    assert.equal(request.headers()['x-xsrf-token'], 'reconciliation-csrf')
    assert.match(request.headers()['content-type'], /^multipart\/form-data; boundary=/)
    const body = request.postDataBuffer().toString('utf8')
    assert.ok(body.includes(reconciled ? 'name="sourceId"\r\n\r\narchived-reference' : 'filename="Consolidado ficticio.xlsx"'))
    assert.ok(body.includes(`name="version"\r\n\r\n${report.version}`))
    if (path.endsWith('/preview')) {
      previewCalls++
      if (failPreview) return json({ message: 'Consulta ficticia interrumpida.' }, 503)
      return json(plan())
    }
    applies++
    assert.ok(body.includes('name="token"\r\n\r\nfixed-test-token'))
    if (conflict) { report.version++; return json({ message: 'El informe cambió en otra sesión.' }, 409) }
    if (holdApply) await holdApply
    for (const link of links) rows.find(r => r.id === link.rowId).documents = [{ rowId: link.rowId, documentType: 'RM01', documentNumber: link.documentNumber },
      { rowId: null, documentType: 'FE01', documentNumber: link.relatedNumber, reason: 'Documento comprobado con el informe consolidado.' }]
    for (const link of opLinks) rows.find(r => r.id === link.rowId).op = link.op
    report.findings = report.findings.filter(f => !opLinks.some(l => l.rowId === f.rowId)); report.totalPending = report.findings.length
    report.referenceSources = [{ id: 'archived-reference', fileName: 'Consolidado ficticio.xlsx', sha256: 'a'.repeat(64), sheet: 'Diario', linkedRecords: 7 }]
    reconciled = true
    report.version++
    return json(dto())
  }
  if (request.method() !== 'GET') { unexpected.push(path); return json({ message: 'Unexpected mutation' }, 500) }
  return json([])
})
const search = () => page.getByRole('searchbox', { name: 'Buscar en el resultado' })
const panel = () => page.getByRole('dialog', { name: 'Conciliar documentos y OP', exact: true })
const preview = () => panel().getByRole('button', { name: 'Ver coincidencias', exact: true })
const apply = () => panel().getByRole('button', { name: 'Aplicar conciliación', exact: true })
const file = { name: 'Consolidado ficticio.xlsx', mimeType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', buffer: Buffer.from('Fictitious bytes; API is mocked') }
async function open() { await page.getByRole('button', { name: 'Conciliar documentos y OP', exact: true }).click(); await panel().waitFor() }
async function choose() { await panel().getByLabel('Consolidado para conciliar').setInputFiles(file) }
async function ready() { await panel().getByRole('status').filter({ hasText: '7 documentos para vincular · 6 OP para completar' }).waitFor() }
try {
  await page.goto(`${base}/commercial/reports/generation/${id}`); await search().fill('7107'); await open()
  assert.equal(await preview().isDisabled(), true)
  await panel().getByLabel('Consolidado para conciliar').setInputFiles({ ...file, name: 'Incorrecto.txt' })
  await panel().getByRole('alert').waitFor(); assert.equal(await preview().isDisabled(), true)
  assert.equal(previewCalls, 0); assert.equal(applies, 0)
  checks.push('No preview or mutation without a valid .xlsx; invalid file shows an inline error')

  await choose(); failPreview = true; await preview().click(); await panel().getByRole('alert').filter({ hasText: 'interrumpida' }).waitFor()
  assert.equal(await preview().isEnabled(), true); assert.equal(applies, 0)
  failPreview = false; await preview().click(); await ready(); await panel().getByRole('button', { name: 'OP', exact: true }).click(); await panel().getByText('RM01 7101 · OP TEST-OP-1', { exact: true }).waitFor(); await panel().getByRole('button', { name: 'Documentos', exact: true }).click(); assert.equal(await panel().locator('.rmfc-reconcile-records article').count(), 5)
  await panel().getByRole('navigation', { name: 'Páginas de la conciliación' }).getByRole('button', { name: 'Página siguiente' }).click()
  assert.equal(await panel().locator('.rmfc-reconcile-records article').count(), 2)
  await panel().getByRole('searchbox', { name: 'Buscar en la vista previa' }).fill('9107')
  assert.equal(await panel().locator('.rmfc-reconcile-records article').count(), 1)
  await panel().getByRole('button', { name: 'Documentos pendientes', exact: true }).click()
  await panel().getByRole('searchbox', { name: 'Buscar en la vista previa' }).fill('7110')
  await panel().getByText('Dos facturas contradictorias.', { exact: true }).waitFor()
  assert.equal(applies, 0)
  checks.push('A failed preview retries with the same file; preview is read-only and supports search, five-row pagination and pending reasons')

  await panel().getByRole('button', { name: 'Documentos', exact: true }).click()
  await panel().getByRole('searchbox', { name: 'Buscar en la vista previa' }).fill('')
  const out = process.env.PORTAL_RMFC_ARTIFACT_DIR
  if (out) await fs.mkdir(out, { recursive: true })
  for (const width of [1440, 390, 320]) {
    await page.setViewportSize({ width, height: 1000 }); await ready()
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
    if (out) await page.screenshot({ path: `${out}/preview-${width}.png`, fullPage: true, animations: 'disabled' })
  }
  checks.push('The existing side-panel preview fits desktop and mobile at 1440/390/320 px without a second permanent table')
  await page.setViewportSize({ width: 1440, height: 1000 })

  conflict = true; await apply().click(); await panel().getByRole('alert').filter({ hasText: 'otra sesión' }).waitFor()
  assert.equal(await apply().count(), 0)
  await panel().getByRole('button', { name: 'Cargar última versión' }).click()
  await page.getByRole('button', { name: 'Conciliar documentos y OP', exact: true }).waitFor()
  assert.equal(await panel().count(), 0)
  checks.push('A version conflict discards the obsolete preview and requires a fresh authoritative version')

  conflict = false; await search().fill('7107'); await open(); await choose(); await preview().click(); await ready()
  holdApply = new Promise(resolve => { releaseApply = resolve })
  await apply().click(); await panel().getByRole('button', { name: 'Conciliando…', exact: true }).waitFor()
  assert.equal(await panel().getByRole('button', { name: 'Cerrar panel lateral' }).isDisabled(), true)
  await page.keyboard.press('Escape'); assert.equal(await panel().count(), 1)
  assert.equal(await panel().getByLabel('Consolidado para conciliar').isDisabled(), true)
  releaseApply(); await page.getByRole('status').filter({ hasText: 'Documentos y OP conciliados.' }).waitFor()
  assert.equal(await search().inputValue(), '7107'); assert.equal(applies, 2)
  const row = page.locator('.rmfc-table [data-row-id="record-7"]')
  await row.getByText('9107', { exact: true }).waitFor()
  const cells = await row.locator('td').allTextContents()
  assert.equal(cells[4].trim(), 'RM01FE01'); assert.equal(cells[5].trim(), '71079107'); assert.equal(cells[3].trim(), 'OP-HUMANA')
  observed.push({ id: 'two-documents-on-one-record', types: cells[4].trim(), numbers: cells[5].trim(), op: cells[3].trim(), version: report.version })
  await row.getByRole('button', { name: 'Editar', exact: true }).click()
  const editor = page.getByRole('dialog', { name: 'Editar registro', exact: true })
  assert.equal(await editor.getByLabel('Número documento 2', { exact: true }).inputValue(), '9107')
  assert.equal(await editor.getByLabel('OP', { exact: true }).inputValue(), 'OP-HUMANA')
  await editor.getByRole('button', { name: 'Cancelar', exact: true }).click()
  checks.push('Applying is guarded against closing or duplicate submission; the result, search and editor immediately show four document values and preserve the human OP')

  assert.match(await page.getByRole('button', { name: /Resolver incidencias de OP/ }).innerText(), /3$/)
  await search().fill('7101'); const first = page.locator('.rmfc-table [data-row-id="record-1"]')
  await first.getByText('TEST-OP-1', { exact: true }).waitFor()
  await open(); assert.equal(await preview().isEnabled(), true)
  assert.equal(await panel().getByLabel('Consolidado para consultar').inputValue(), 'archived-reference')
  await preview().click(); await panel().getByRole('status').filter({ hasText: '0 documentos para vincular · 0 OP para completar' }).waitFor()
  assert.equal(await apply().isDisabled(), true)
  await panel().getByRole('button', { name: 'OP pendientes', exact: true }).click()
  await panel().getByRole('searchbox', { name: 'Buscar en la vista previa' }).fill('7110')
  await panel().getByText('La OP histórica corresponde a otro cliente.', { exact: true }).waitFor()
  await panel().getByRole('button', { name: 'Cerrar panel lateral' }).click()
  checks.push('OPs and the incident counter refresh together; the archived source needs no upload and a repeated preview disables a no-change apply')
  editable = false; await page.reload(); await search().fill('9107')
  await row.getByText('9107', { exact: true }).waitFor()
  assert.equal(await page.getByRole('button', { name: 'Conciliar documentos y OP', exact: true }).count(), 0)
  assert.equal(await page.getByRole('button', { name: 'Editar', exact: true }).count(), 0)
  checks.push('A consultation-only user sees and searches reconciled documents without gaining reconciliation or edit actions')
  assert.deepEqual(errors, []); assert.deepEqual(unexpected, [])
  const result = { status: 'passed', checks, passed: checks.length, mockApplies: applies, workspaceReads: reads, browserErrors: errors, failures: [] }
  if (out) { await fs.writeFile(`${out}/result.json`, JSON.stringify(result, null, 2)); await fs.writeFile(`${out}/observed-ui.json`, JSON.stringify(observed, null, 2)) }
  console.log(JSON.stringify(result, null, 2))
} finally { releaseApply?.(); await browser.close() }
