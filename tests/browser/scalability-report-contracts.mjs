import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
import os from 'node:os'
import path from 'node:path'

// Real Vue, synthetic API only. This is UI/contract QA, not a capacity benchmark.
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5186'
assert.ok(['127.0.0.1', 'localhost'].includes(new URL(base).hostname), 'Use an isolated loopback frontend')
const artifactDir = process.env.PORTAL_SCALABILITY_ARTIFACT_DIR ?? path.join(os.tmpdir(), 'portal-scalability-browserqa')
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_BROWSER_CHANNEL || undefined })
const context = await browser.newContext({ viewport: { width: 1440, height: 1050 }, acceptDownloads: true })
const page = await context.newPage()
page.setDefaultTimeout(12000)
const errors = [], unexpected = [], requests = [], checks = []
page.on('pageerror', error => errors.push(error.message))
page.on('dialog', dialog => dialog.accept())
const guid = n => `90000000-0000-0000-0000-${String(n).padStart(12, '0')}`
const salesId = guid(1), rmfcId = guid(2), userId = guid(3), snapshotId = guid(4)
const date = '2026-10-15T14:00:00Z'
const permissions = ['commercial.reports.view', 'commercial.reports.edit', 'commercial.reports.export']
const history = Array.from({ length: 13 }, (_, i) => ({
  id: guid(100 + i), number: `ANTIGUA-${String(i + 1).padStart(3, '0')}`, code: '', client: 'Cliente ficticio', product: `Producto ficticio ${i + 1}`,
  capturedAt: '2023-01-01T12:00:00Z', orderVersion: null, origin: 'Histórico sintético', registryVersion: 1, previousRecordId: null,
  data: { cells: Array.from({ length: 21 }, (_, col) => col === 0 ? `ANTIGUA-${String(i + 1).padStart(3, '0')}` : col === 5 ? 'Cliente ficticio' : col === 6 || col === 9 ? `Producto ficticio ${i + 1}` : ''), portalCode: null, registryVersion: 1 },
}))
const rmfcHistory = history.map(r => ({ id: r.id, revision: 1, op: r.number, client: r.client, nit: '', reference: r.data.cells[6], productCode: 'P001', product: r.product }))
const details = Array.from({ length: 7 }, (_, i) => ({ id: `source-${i}`, sourceId: salesId, sourceFile: 'Ventas ficticias.xlsx', sheet: 'Hoja1', sourceRow: i + 2,
  number: String(700 + i), date: '2026-10-01', client: 'Cliente ficticio', term: 'CONTADO', rawAmount: i === 1 ? 0 : 100,
  detail: `Producto ficticio ${i + 1}`, line: 'EMPAQUE', seller: 'Vendedor ficticio', managerOp: i === 0 ? '' : history[i].number,
  documentId: `document-${i}`, matchKey: `source-${i}`, selectedOpId: null, selectedOpNumber: '', selectedProduct: '', usePortalCode: false, manualGroup: null, reviewed: false, excluded: false, reason: '' }))
const groups = details.map((r, i) => ({ key: `row-${i}`, documentId: '', number: r.number, date: r.date, op: i === 0 ? 'N/A' : r.managerOp, product: '', client: r.client,
  term: r.term, amount: r.rawAmount, factura: 'F01', line: r.line, seller: r.seller, details: [r.detail], detailIds: [r.id], issues: [], modified: false }))
const finding = { id: 'op-finding', code: 'op_not_informed', field: 'NUMERO OP', rule: 'confirmed_explicit_op_decision', initialClassification: 'validation', resolution: 'pending',
  provenance: 'automatic', proposal: 'N/A', reason: 'Selecciona explícitamente una OP del histórico utilizado.', detailIds: ['source-0'],
  evidence: [{ detailId: 'source-0', original: details[0].detail, segment: details[0].detail, normalizedProduct: 'PRODUCTO FICTICIO',
    candidates: history.map(r => ({ historyId: r.id, number: r.number, matchedFields: ['REFERENCIA'] })) }], sourceRows: [], archivedEvidence: [],
  allowedActions: ['select_candidates', 'set_manual_op', 'keep_na'], decisionId: null }
let sales = { id: salesId, name: 'Informe mensual ficticio', version: 1, updatedAt: date, lastExportedVersion: null, historySnapshotId: snapshotId,
  data: { currentSourceId: salesId, sourceFile: 'Ventas ficticias.xlsx', sha256: 'synthetic', details, documents: [], edits: [], unappliedEdits: [], warnings: [], sourceWarningEvidence: [],
    preparation: { ruleVersion: 4, status: 'generated', historyFingerprint: 'synthetic', identityKey: 'synthetic', history: [], automaticRows: structuredClone(groups), rows: structuredClone(groups), rowEdits: [], changes: [],
      review: { schemaVersion: 1, policyVersion: 1, cases: groups.map((r, i) => ({ id: `case-${i}`, rowKey: r.key, scope: 'row', classification: i ? 'automatic' : 'validation', automaticRule: i ? 'source_singleton_op' : '', findings: i ? [] : [finding] })), decisions: [], approvals: [],
        summary: { sourceRows: 7, finalRows: 7, automaticRows: 6, humanResolvedRows: 0, validationRows: 1, conflictRows: 0, filePendingCases: 0, pendingCases: 1, pendingFindings: 1 } } } },
  groups: structuredClone(groups), controls: [], canExport: false, canExportDraft: true, canApprove: false, canExportFinal: false }
const rmfcSources = Array.from({ length: 7 }, (_, i) => ({ id: guid(300 + i), excelRow: i + 2, sheet: 'Hoja1', sourceCells: { MCNPRODUCT: 'P001', MCNPARCI_O: '0.1234567890123456789' },
  mcnVincula: 'TEST', vinNombre: 'Cliente ficticio', mcnProduct: 'P001', proNombre: `Producto ficticio ${i + 1}`, mcnFecha: '2026-10-01', mcnTipoDoc: 'RM01', mcnNumeDoc: String(800 + i), mcnCantid: 2, mcnParciO: 0.12345678901234568 }))
const rmfcRows = rmfcSources.map((source, i) => ({ id: guid(400 + i), sourceRowIds: [source.id], date: source.mcnFecha, client: source.vinNombre, productCode: 'P001', product: source.proNombre,
  op: i ? history[i].number : '', selectedHistoryId: i ? history[i].id : null, documentType: 'RM01', documentNumber: source.mcnNumeDoc, quantity: 2, partial: source.mcnParciO, balance: '',
  candidateIds: history.map(r => r.id), findings: [], opFingerprint: 'fixed', quantityFingerprint: 'fixed', balanceFingerprint: 'fixed' }))
let rmfc = { id: rmfcId, name: 'RMFC ficticio', version: 1, updatedAt: date, sourceFile: 'Remisiones ficticias.xlsx', historySnapshotId: guid(5), history: [], sourceRows: rmfcSources,
  rows: rmfcRows, findings: [{ id: 'rmfc-finding', rowId: rmfcRows[0].id, field: 'op', code: 'confirmation_required', message: 'Elige la OP del histórico guardado.', sourceRowIds: [rmfcSources[0].id] }], retainedDecisions: [], totalPending: 1, canEdit: true }
rmfc.rows[0].findings = rmfc.findings
const savedSales = Array.from({ length: 7 }, (_, i) => ({ id: i ? guid(20 + i) : salesId, name: `Informe mensual ${i + 1}`, version: 1, updatedAt: date, lastExportedVersion: null }))
const savedRmfc = Array.from({ length: 7 }, (_, i) => ({ id: i ? guid(40 + i) : rmfcId, name: `Informe RMFC ${i + 1}`, version: 1, updatedAt: date, totalRows: 7, totalPending: 1 }))
const jobs = new Map(), keys = new Map()
let holdJobs = false, acceptedJobs = 0, failedSave = false
const envelope = (items, url, extra = {}) => { const current = Number(url.searchParams.get('page') || 1), size = Number(url.searchParams.get('pageSize') || 5)
  return { items: items.slice((current - 1) * size, current * size), page: current, pageSize: size, totalCount: items.length, totalPages: Math.ceil(items.length / size), ...extra } }
function createJob(kind, key) {
  const job = { id: guid(600 + acceptedJobs++), kind, status: 'Pending', progress: 0, resultReportId: null, error: null, message: null, downloadUrl: null, createdAt: date, updatedAt: date, polls: 0, hold: holdJobs }
  jobs.set(job.id, job); keys.set(key, job.id); return job
}
await context.route('**/*', async route => {
  const url = new URL(route.request().url())
  if (['http:', 'https:'].includes(url.protocol) && !['127.0.0.1', 'localhost'].includes(url.hostname)) return route.abort('blockedbyclient')
  return route.continue()
})
await page.route('**/api/**', async route => {
  const request = route.request(), url = new URL(request.url()), pathname = url.pathname, method = request.method()
  if (!pathname.startsWith('/api/')) return route.continue()
  const json = (value, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(value) })
  requests.push({ method, path: pathname, query: url.search })
  try {
    if (pathname === '/api/auth/me') return json({ id: userId, documentNumber: 'SYNTHETIC', firstName: 'Auxiliar', lastName: 'Ficticia', email: 'browser@example.invalid', area: null, roles: ['Auxiliar comercial'], availableRoles: [{ id: userId, name: 'Auxiliar comercial' }], activeRoleIds: [userId], permissions, isActive: true, mustChangePassword: false })
    if (pathname === '/api/auth/csrf') return json({ token: 'synthetic-csrf' })
    if (method !== 'GET') assert.equal(request.headers()['x-xsrf-token'], 'synthetic-csrf')
    if (pathname === '/api/commercial/reports/page') return json(envelope(savedSales.filter(r => r.name.toLowerCase().includes((url.searchParams.get('search') || '').toLowerCase())), url))
    if (pathname === '/api/commercial/reports/ops/page') return json(envelope(history.filter(r => `${r.number} ${r.data.cells.join(' ')}`.toLowerCase().includes((url.searchParams.get('search') || '').toLowerCase())), url))
    if (pathname === '/api/commercial/rmfc/page') return json(envelope(savedRmfc, url))
    if (pathname === `/api/commercial/reports/${salesId}/workspace`) { assert.equal(sales.data.preparation.history.length, 0); return json(sales) }
    if (pathname === `/api/commercial/rmfc/${rmfcId}/workspace`) { assert.equal(rmfc.history.length, 0); return json(rmfc) }
    if (pathname.endsWith('/history/page')) {
      const isRmfc = pathname.includes('/rmfc/'), value = isRmfc ? rmfc : sales
      assert.equal(Number(url.searchParams.get('version')), value.version)
      let items = isRmfc ? rmfcHistory : history
      if (url.searchParams.has('ids')) { const ids = url.searchParams.get('ids').split(','); assert.ok(ids.length <= 5, 'Sales requests only the displayed candidate details'); items = items.filter(r => ids.includes(r.id)) }
      if (url.searchParams.has('candidateRowId')) assert.equal(url.searchParams.get('candidateRowId'), rmfc.rows[0].id)
      const term = (url.searchParams.get('search') || '').toLowerCase()
      if (term) items = items.filter(r => JSON.stringify(r).toLowerCase().includes(term))
      return json(envelope(items, url, { version: value.version, historySnapshotId: value.historySnapshotId }))
    }
    if (pathname === `/api/commercial/reports/${salesId}/prepared` && method === 'PUT') {
      const body = request.postDataJSON(); assert.equal(body.version, sales.version); assert.equal(url.searchParams.get('compact'), 'true')
      if (failedSave) { failedSave = false; return json({ message: 'Fallo sintético: conserva lo escrito.' }, 500) }
      for (const edit of body.rowEdits) { const row = sales.groups.find(r => r.key === edit.key); if (edit.factura !== undefined) row.factura = edit.factura }
      sales.version++; sales.data.preparation.rows = structuredClone(sales.groups); return json(sales)
    }
    if (pathname === `/api/commercial/rmfc/${rmfcId}` && method === 'PUT') {
      const body = request.postDataJSON(); assert.equal(body.version, rmfc.version); assert.equal(url.searchParams.get('compact'), 'true')
      if (failedSave) { failedSave = false; return json({ message: 'Fallo sintético: conserva lo escrito.' }, 500) }
      const row = rmfc.rows.find(r => r.id === body.rowId)
      if (body.action === 'op') { row.op = rmfcHistory.find(r => r.id === body.historyId).op; row.selectedHistoryId = body.historyId; row.findings = []; rmfc.findings = []; rmfc.totalPending = 0 }
      else if (body.action === 'balance') { assert.equal(typeof body.balance, 'string'); row.balance = body.balance }
      else assert.fail(`Unexpected RMFC action ${body.action}`)
      rmfc.version++; return json(rmfc)
    }
    const jobsBase = '/api/commercial/report-jobs'
    if (pathname.startsWith(`${jobsBase}/by-request/`)) { const existing = keys.get(pathname.split('/').at(-1)); return existing ? json(jobs.get(existing)) : json({ message: 'No existe esa solicitud sintética.' }, 404) }
    if (pathname === jobsBase && method === 'POST') {
      const text = request.postDataBuffer().toString('utf8'), field = name => text.match(new RegExp(`name="${name}"\\r\\n\\r\\n([^\\r]+)`))?.[1]
      const kind = field('kind'), key = field('requestKey'); assert.ok(kind); assert.match(key, /^[0-9a-f-]{36}$/i)
      return json(createJob(kind, key), 202)
    }
    if (pathname === `${jobsBase}/export` && method === 'POST') { const body = request.postDataJSON(); assert.equal(body.version, sales.version); return json(createJob(body.kind, body.requestKey), 202) }
    const jobMatch = pathname.match(/^\/api\/commercial\/report-jobs\/([^/]+)(?:\/(cancel|result))?$/)
    if (jobMatch) {
      const job = jobs.get(jobMatch[1]); assert.ok(job, 'Known synthetic job')
      if (jobMatch[2] === 'cancel') { job.status = 'Cancelled'; return json(job) }
      if (jobMatch[2] === 'result') { assert.equal(job.status, 'Completed'); return route.fulfill({ contentType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', body: Buffer.from('synthetic-browser-download-only') }) }
      if (!job.hold && ['Pending', 'Running'].includes(job.status)) {
        job.polls++; job.status = job.polls > 1 ? 'Completed' : 'Running'; job.progress = job.status === 'Completed' ? 100 : 25
        if (job.status === 'Completed') { if (job.kind.endsWith('prepare')) job.resultReportId = job.kind === 'rmfc-prepare' ? rmfcId : salesId; else job.downloadUrl = `${jobsBase}/${job.id}/result` }
      }
      return json(job)
    }
    unexpected.push(`${method} ${pathname}`); return json({ message: `Unexpected fixture route ${pathname}` }, 500)
  } catch (error) { unexpected.push(error.stack); return json({ message: error.message }, 500) }
})
async function shot(name) { await page.screenshot({ path: path.join(artifactDir, `${name}.png`), fullPage: true, animations: 'disabled' }) }
async function rows(count, selector) { await page.locator(selector).first().waitFor(); await page.waitForFunction(([s, n]) => document.querySelectorAll(s).length === n, [selector, count]) }
try {
  await fs.mkdir(artifactDir, { recursive: true })
  await page.goto(`${base}/commercial/reports/monthly`)
  await rows(5, '.rw-saved-report')
  await page.getByRole('navigation', { name: 'Páginas de informes preparados' }).getByRole('button', { name: 'Página siguiente' }).click()
  await rows(2, '.rw-saved-report')
  await page.getByPlaceholder('Buscar informe').fill('mensual 7'); await rows(1, '.rw-saved-report')
  assert.ok(requests.some(r => r.path.endsWith('/reports/page') && r.query.includes('page=2')))
  checks.push('Monthly list pages and search use the paginated endpoint')
  await page.goto(`${base}/commercial/reports/ops`); await rows(5, '.rw-registry-table tbody tr')
  const registryPages = page.getByRole('navigation', { name: 'Páginas del Informe de OPs' })
  await registryPages.getByRole('button', { name: 'Página siguiente' }).click(); await registryPages.getByText('6–10 de 13').waitFor()
  await page.getByPlaceholder('Buscar OP, cliente o referencia').fill('ANTIGUA-013'); await rows(1, '.rw-registry-table tbody tr')
  await shot('registry-remote-page'); checks.push('OP register paginates and locates old records without the legacy array')
  await page.goto(`${base}/commercial/reports/sales`)
  await page.locator('#rw-manager-file').setInputFiles({ name: 'Ventas ficticias.xlsx', mimeType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', buffer: Buffer.from('synthetic-only') })
  await page.getByRole('button', { name: 'Preparar reporte', exact: true }).click()
  await page.getByText('En espera', { exact: true }).waitFor()
  await page.reload()
  await page.waitForURL(`**/ventas/${salesId}`, { timeout: 15000 })
  assert.equal(acceptedJobs, 1, 'Reload resumes the accepted job rather than creating another')
  await page.getByRole('button', { name: 'Ver incidencias', exact: true }).click()
  await page.getByRole('button', { name: 'Elegir OPs', exact: true }).click()
  await rows(5, '.rw-history-option'); await page.locator('.rw-history-option').first().getByText('Cliente ficticio', { exact: true }).waitFor()
  await page.getByRole('navigation', { name: 'Páginas de OPs compatibles' }).getByRole('button', { name: 'Página siguiente' }).click()
  await page.locator('.rw-history-option').first().getByText('Referencia: Producto ficticio 6', { exact: true }).waitFor()
  assert.ok(requests.some(r => r.path.includes('/reports/') && r.path.endsWith('/history/page') && r.query.includes('ids=')))
  checks.push('Accepted preparation survives reload; workspace omits history and candidate detail is fetched by page')
  await page.goto(`${base}/commercial/reports/monthly/${salesId}`)
  await rows(5, '.rw-excel-table tbody tr')
  await page.getByRole('button', { name: 'Editar factura de venta 700', exact: true }).click()
  await page.getByLabel('FACTURA de venta 700', { exact: true }).fill('F00')
  failedSave = true
  await page.getByRole('button', { name: 'Guardar factura de venta 700', exact: true }).click()
  await page.getByRole('alert').filter({ hasText: 'Fallo sintético' }).waitFor()
  assert.equal(await page.getByLabel('FACTURA de venta 700', { exact: true }).inputValue(), 'F00')
  await page.getByRole('button', { name: 'Guardar factura de venta 700', exact: true }).click()
  await page.waitForFunction(() => !document.querySelector('input[aria-label="FACTURA de venta 700"]'))
  assert.equal(sales.groups[0].factura, 'F00'); assert.equal(sales.data.preparation.history.length, 0)
  const download = page.waitForEvent('download', { timeout: 15000 })
  await page.getByRole('button', { name: 'Descargar borrador', exact: true }).click()
  assert.match((await download).suggestedFilename(), /^BORRADOR-VENTAS-MES-/)
  checks.push('Compact save preserves failed local edits and downloads through a durable export job')
  await page.goto(`${base}/commercial/reports/generation`); await rows(5, '.rmfc-saved')
  await page.getByRole('navigation', { name: 'Páginas de informes RMFC guardados' }).getByRole('button', { name: 'Página siguiente' }).click(); await rows(2, '.rmfc-saved')
  await page.goto(`${base}/commercial/reports/generation/${rmfcId}`)
  await page.getByRole('heading', { name: 'Resultado del informe', exact: true }).waitFor()
  await page.locator(`[data-row-id="${rmfc.rows[0].id}"]`).getByRole('button', { name: 'Ver incidencias', exact: true }).click()
  await rows(5, '.rmfc-candidate')
  assert.equal(await page.locator('.rmfc-candidate input:checked').count(), 0)
  await page.getByRole('navigation', { name: 'Páginas de OP del histórico' }).getByRole('button', { name: 'Página siguiente' }).click()
  await page.locator('.rmfc-candidate').first().getByText('OP ANTIGUA-006', { exact: true }).waitFor()
  await page.getByRole('button', { name: 'Consultar todo el histórico', exact: true }).click()
  await page.getByPlaceholder('Número OP, cliente o producto').fill('ANTIGUA-013'); await rows(1, '.rmfc-candidate')
  await page.locator('.rmfc-candidate input').check()
  await page.getByRole('button', { name: 'Guardar OP', exact: true }).click()
  await page.getByRole('status').filter({ hasText: 'OP guardada' }).waitFor()
  assert.equal(rmfc.rows[0].op, 'ANTIGUA-013'); assert.equal(rmfc.history.length, 0)
  assert.equal(await page.getByRole('button', { name: /Descargar/ }).count(), 0)
  await page.getByRole('button', { name: 'Cerrar panel lateral', exact: true }).click()
  for (const width of [1440, 390, 320]) {
    await page.setViewportSize({ width, height: 920 })
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), true, `${width}px document fits`)
    await shot(`rmfc-workspace-${width}`)
  }
  assert.ok(requests.some(r => r.path.includes('/rmfc/') && r.path.endsWith('/history/page') && r.query.includes('candidateRowId=')))
  checks.push('RMFC uses remote snapshot candidates, whole historical search, explicit OP selection and has no download')
  await page.setViewportSize({ width: 1440, height: 1050 }); holdJobs = true
  await page.goto(`${base}/commercial/reports/sales`)
  await page.locator('#rw-manager-file').setInputFiles({ name: 'Cancelar ficticio.xlsx', mimeType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', buffer: Buffer.from('synthetic-only') })
  await page.getByRole('button', { name: 'Preparar reporte', exact: true }).click()
  await page.getByRole('button', { name: 'Cancelar proceso', exact: true }).click()
  await page.getByText('Cancelado', { exact: true }).waitFor()
  assert.equal(page.url(), `${base}/commercial/reports/sales`)
  checks.push('Explicit cancellation is distinct from leaving or reloading the view')
  assert.deepEqual(errors, []); assert.deepEqual(unexpected, [])
  const result = { status: 'passed', checks, apiRequests: requests.length, acceptedJobs, apiContract: 'synthetic-only', screenshots: artifactDir, errors, unexpected }
  await fs.writeFile(path.join(artifactDir, 'result.json'), JSON.stringify({ ...result, requests }, null, 2))
  console.log(JSON.stringify(result))
} catch (error) {
  await fs.mkdir(artifactDir, { recursive: true }); await shot('failure').catch(() => {})
  await fs.writeFile(path.join(artifactDir, 'failure.json'), JSON.stringify({ error: error.stack, errors, unexpected, requests }, null, 2))
  throw error
} finally { await browser.close() }
