import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
import os from 'node:os'
import path from 'node:path'

// Real Vue and installed browser, with fictitious reports and intercepted API only.
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5187'
assert.ok(['127.0.0.1', 'localhost'].includes(new URL(base).hostname), 'Use an isolated loopback frontend')
const artifactDir = process.env.PORTAL_REMISSIONS_ARTIFACT_DIR ?? path.join(os.tmpdir(), 'portal-monthly-remissions-browserqa')
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_BROWSER_CHANNEL || undefined })
const context = await browser.newContext({ viewport: { width: 1440, height: 1050 }, acceptDownloads: true })
const page = await context.newPage()
page.setDefaultTimeout(12000)
const errors = [], unexpected = [], requests = [], checks = []
page.on('pageerror', error => errors.push(error.message))
page.on('dialog', dialog => dialog.accept())
const guid = n => `91000000-0000-0000-0000-${String(n).padStart(12, '0')}`
const preparedId = guid(1), legacyId = guid(2), userId = guid(3)
const fields = [
  ['op', 'NUMERO OP'], ['factura', 'FACTURA'], ['number', 'NUMERO'], ['date', 'FECHA'], ['client', 'NOMBRE'],
  ['term', 'PLAZO'], ['amount', 'VALOR_BRUT'], ['detail', 'DETALLE'], ['line', 'LINEA'], ['seller', 'VENDEDOR'],
]
const values = { op: 'REM-OP-01', factura: 'REM-F01', number: 'REM-001', date: '2026-10-16', client: 'Cliente ficticio de remisión',
  term: 'CONTADO', amount: '125.5', detail: 'Detalle ficticio de remisión\nSegunda línea conservada', line: 'EMPAQUE', seller: 'Auxiliar ficticia' }
const allPermissions = ['commercial.reports.view', 'commercial.reports.edit', 'commercial.reports.export']
let exportCalls = 0, failResult = false
const downloadBytes = process.env.PORTAL_VENTAS_DOWNLOAD_FIXTURE ? await fs.readFile(process.env.PORTAL_VENTAS_DOWNLOAD_FIXTURE) : null
let permissions = [...allPermissions], failSave = false, holdSave = false, releaseSave, saves = 0, previews = 0, editSaves = 0, savedPayload, lastEditPayload
function fixture(id, prepared) {
  const details = [0, 1].map(i => ({ id: `source-${i}`, sourceId: id, sourceFile: 'Ventas ficticias.xlsx', sheet: 'Hoja1', sourceRow: i + 2,
    number: String(700 + i), date: '2026-10-01', client: `Cliente ficticio ${i + 1}`, term: 'CONTADO', rawAmount: (i + 1) * 100,
    detail: `Producto ficticio ${i + 1}`, line: 'EMPAQUE', seller: 'Vendedor ficticio', managerOp: `OP-${i + 1}`,
    documentId: `document-${i}`, matchKey: `source-${i}`, selectedOpId: null, selectedOpNumber: '', selectedProduct: '',
    usePortalCode: false, manualGroup: null, reviewed: false, excluded: false, reason: '' }))
  const groups = details.map((r, i) => ({ key: `row-${i}`, documentId: r.documentId, number: r.number, date: r.date,
    op: r.managerOp, product: '', client: r.client, term: r.term, amount: r.rawAmount, factura: 'F01', line: r.line,
    seller: r.seller, details: [r.detail], detailIds: [r.id], issues: [], modified: false }))
  const report = { id, name: 'Ventas mensuales ficticias', reportNumber: prepared ? 12 : 11, version: 1,
    createdAt: '2026-10-01T14:00:00Z', updatedAt: '2026-10-15T14:00:00Z', lastExportedVersion: null,
    historySnapshotId: prepared ? guid(4) : null,
    data: { currentSourceId: id, sourceFile: 'Ventas ficticias.xlsx', sha256: 'synthetic', details,
      documents: [], edits: [], unappliedEdits: [], warnings: [], sourceWarningEvidence: [] },
    groups, controls: [], canExport: prepared, canExportDraft: true, canApprove: false, canExportFinal: prepared }
  if (prepared) report.data.preparation = { ruleVersion: 4, status: 'generated', historyFingerprint: 'synthetic', identityKey: 'synthetic',
    history: [], automaticRows: structuredClone(groups), rows: structuredClone(groups), rowEdits: [], changes: [],
    review: { schemaVersion: 1, policyVersion: 1, cases: groups.map(r => ({ id: `case-${r.key}`, rowKey: r.key, scope: 'row', classification: 'automatic', findings: [] })),
      decisions: [], approvals: [{ actor: userId, occurredAt: '2026-10-15T14:00:00Z', reportVersion: 1, contentFingerprint: 'synthetic', valid: true }],
      summary: { sourceRows: 2, finalRows: 2, automaticRows: 2, humanResolvedRows: 0, validationRows: 0, conflictRows: 0, filePendingCases: 0, pendingCases: 0, pendingFindings: 0 } } }
  return report
}
const reports = new Map([[preparedId, fixture(preparedId, true)], [legacyId, fixture(legacyId, false)]])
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
    if (pathname.startsWith('/api/commercial/report-jobs/by-request/')) return json({ message: 'No existe' }, 404)
    if (pathname === '/api/commercial/report-jobs/export' && method === 'POST') {
      const input = request.postDataJSON(); assert.equal(input.kind, 'sales-export'); assert.equal(input.reportId, preparedId)
      assert.equal(input.version, reports.get(preparedId).version); exportCalls++
      return json({ id: guid(8), kind: input.kind, status: 'Completed', progress: 100, createdAt: '2026-10-30T20:00:00Z', updatedAt: '2026-10-30T20:00:00Z' }, 202)
    }
    if (pathname === `/api/commercial/report-jobs/${guid(8)}/result`) {
      if (failResult) return json({ message: 'Descarga ficticia temporalmente no disponible' }, 503)
      assert.ok(downloadBytes, 'Provide the API-tested synthetic Excel fixture')
      return route.fulfill({ contentType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', body: downloadBytes })
    }
    if (pathname === '/api/auth/me') return json({ id: userId, documentNumber: 'SYNTHETIC', firstName: 'Auxiliar', lastName: 'Ficticia',
      email: 'browser@example.invalid', area: null, roles: ['Auxiliar comercial'], availableRoles: [{ id: userId, name: 'Auxiliar comercial' }],
      activeRoleIds: [userId], permissions, isActive: true, mustChangePassword: false })
    if (pathname === '/api/auth/csrf') return json({ token: 'synthetic-csrf' })
    if (method !== 'GET') assert.equal(request.headers()['x-xsrf-token'], 'synthetic-csrf')
    if (pathname === '/api/commercial/reports/page' && method === 'GET') {
      const search = (url.searchParams.get('search') ?? '').toLowerCase()
      const items = [...reports.values()].map(({ id, name, reportNumber, createdAt, updatedAt, version, lastExportedVersion }) =>
        ({ id, name, reportNumber, createdAt, updatedAt, version, lastExportedVersion }))
        .filter(report => `${report.name} ${report.reportNumber}`.toLowerCase().includes(search))
      return json({ items, page: 1, pageSize: 5, totalCount: items.length, totalPages: Math.ceil(items.length / 5) })
    }
    const workspace = pathname.match(/^\/api\/commercial\/reports\/([^/]+)\/workspace$/)
    if (workspace && method === 'GET') { assert.ok(reports.has(workspace[1])); return json(reports.get(workspace[1])) }
    const edit = pathname.match(/^\/api\/commercial\/reports\/([^/]+)\/prepared(\/preview)?$/)
    if (edit && ['POST', 'PUT'].includes(method)) {
      const current = reports.get(edit[1]), next = structuredClone(current), body = request.postDataJSON()
      assert.equal(body.version, current.version); assert.equal(url.searchParams.get('compact'), 'true')
      assert.deepEqual(body.decisions, []); assert.equal(body.rowEdits.length, 1)
      lastEditPayload = body.rowEdits[0]
      assert.deepEqual(Object.keys(lastEditPayload).sort(), ['key', 'op', 'amount', 'setAmount'].sort())
      assert.equal(lastEditPayload.setAmount, true)
      const row = next.groups.find(row => row.key === lastEditPayload.key)
      assert.equal(row.isRemission, true); assert.equal(row.amountMode, 'remission')
      row.op = lastEditPayload.op; row.amount = lastEditPayload.amount
      if (next.data.preparation) next.data.preparation.rows = structuredClone(next.groups)
      if (edit[2]) { previews++; return json(next) }
      editSaves++; next.version++; reports.set(next.id, next); return json(next)
    }
    const remission = pathname.match(/^\/api\/commercial\/reports\/([^/]+)\/remissions$/)
    if (remission && method === 'POST') {
      saves++; savedPayload = request.postDataJSON()
      const report = reports.get(remission[1]); assert.ok(report)
      assert.equal(url.searchParams.get('compact'), 'true')
      assert.equal(savedPayload.version, report.version)
      assert.deepEqual(Object.keys(savedPayload).sort(), ['version', ...fields.map(([key]) => key)].sort(), 'Only the ten existing fields and concurrency version are submitted')
      for (const [key] of fields) assert.ok(key === 'amount' ? typeof savedPayload[key] === 'number' && Number.isFinite(savedPayload[key]) : savedPayload[key].trim())
      if (holdSave) await new Promise(resolve => { releaseSave = resolve })
      if (failSave) return json({ message: 'Conflicto ficticio. Los datos de la remisión se conservan.' }, 409)
      const { version, detail, amount, ...row } = savedPayload
      report.groups.push({ ...row, amount, key: `remission-${report.groups.length}`, documentId: '', product: '', details: detail.split('\n'),
        detailIds: [], issues: [], modified: true, isRemission: true, amountMode: 'remission', opCount: 1 })
      report.version = version + 1; report.updatedAt = '2026-10-16T14:00:00Z'; report.canExportFinal = false; report.canExport = false
      if (report.data.preparation) {
        report.data.preparation.rows = structuredClone(report.groups)
        report.data.preparation.review.summary.finalRows = report.groups.length
        report.data.preparation.review.summary.humanResolvedRows++
        report.data.preparation.review.approvals.forEach(approval => { approval.valid = false })
        report.canApprove = true
      }
      return json(report)
    }
    unexpected.push(`${method} ${pathname}`); return json({ message: `Unexpected fixture route ${pathname}` }, 500)
  } catch (error) { unexpected.push(error.stack); return json({ message: error.message }, 500) }
})

const dialog = page.getByRole('dialog', { name: 'Agregar remisión', exact: true })
const table = page.locator('.rw-excel-table')
async function open(id) { await page.goto(`${base}/commercial/reports/monthly/${id}`); await table.waitFor() }
async function add() { await page.getByRole('button', { name: 'Agregar remisión', exact: true }).click(); await dialog.waitFor() }
async function fill(row = values) { for (const [key, label] of fields) await dialog.getByLabel(label, { exact: true }).fill(row[key]) }
async function fits(label) {
  const geometry = await page.evaluate(() => ({ page: document.documentElement.scrollWidth <= innerWidth + 1,
    scrollers: [...document.querySelectorAll('.rw-workspace *, .rw-row-dialog, .rw-row-dialog *')].filter(element => {
      const style = getComputedStyle(element)
      return element.clientWidth > 0 && element.getClientRects().length && style.display !== 'none' && style.visibility !== 'hidden'
        && ['auto', 'scroll'].includes(style.overflowX) && element.scrollWidth > element.clientWidth + 1
    }).map(element => element.className) }))
  assert.equal(geometry.page, true, `Page overflow: ${label}`)
  assert.deepEqual(geometry.scrollers, [], `Horizontal scroll: ${label}`)
}
async function shot(name) { await page.screenshot({ path: path.join(artifactDir, `${name}.png`), fullPage: true, animations: 'disabled' }) }
async function retained(row = values) {
  for (const [key, label] of fields) {
    const expected = key === 'amount' ? new Intl.NumberFormat('es-CO', { maximumFractionDigits: 12 }).format(Number(row[key].replace(',', '.'))) : row[key]
    assert.equal(await dialog.getByLabel(label, { exact: true }).inputValue(), expected, `Retain ${label}`)
  }
}
async function editRemission(number, amount, total) {
  await page.getByRole('button', { name: 'Editar otros campos', exact: true }).click()
  await table.locator('tbody tr').filter({ hasText: number }).getByRole('button', { name: /^Editar fila de OP / }).click()
  const editor = page.getByRole('dialog', { name: 'Editar fila', exact: true })
  await editor.waitFor()
  await editor.getByLabel('NUMERO OP', { exact: true }).fill('REM-OP-CORREGIDA')
  assert.equal(await editor.getByLabel('VALOR_BRUT', { exact: true }).getAttribute('readonly'), null, 'Changing remission OP keeps its manual amount editable')
  await editor.getByLabel('VALOR_BRUT', { exact: true }).fill(amount)
  await editor.getByLabel('NOMBRE', { exact: true }).fill('')
  const before = previews
  await editor.getByRole('button', { name: 'Previsualizar', exact: true }).click()
  await editor.getByRole('alert').filter({ hasText: 'Completa NOMBRE' }).waitFor(); assert.equal(previews, before)
  await editor.getByLabel('NOMBRE', { exact: true }).fill(values.client)
  assert.equal(await editor.getByText('Ver datos de origen', { exact: true }).count(), 0)
  assert.equal(await editor.getByText('Ver referencia histórica', { exact: true }).count(), 0)
  await editor.getByRole('button', { name: 'Previsualizar', exact: true }).click()
  await editor.getByRole('region', { name: 'Vista previa del ajuste', exact: true }).waitFor()
  await editor.getByRole('button', { name: 'Guardar cambios', exact: true }).click()
  await editor.waitFor({ state: 'hidden' })
  assert.equal(lastEditPayload.op, 'REM-OP-CORREGIDA'); assert.equal(lastEditPayload.amount, Number(amount))
  assert.equal(await page.getByLabel('Total de VALOR_BRUT', { exact: true }).locator('strong').innerText(), total)
}
try {
  await fs.mkdir(artifactDir, { recursive: true })
  await page.goto(`${base}/commercial/reports/monthly`)
  await page.locator('.rw-saved-report').first().waitFor()
  assert.deepEqual(await page.locator('.rw-saved-report strong').allTextContents(), ['Informe mensual 12', 'Informe mensual 11'])
  for (const row of await page.locator('.rw-saved-report').all()) {
    assert.ok((await row.innerText()).includes('Ventas mensuales ficticias'))
    assert.ok((await row.innerText()).includes('Creado'))
    assert.ok((await row.innerText()).includes('Actualizado'))
  }
  for (const width of [320, 1440]) {
    await page.setViewportSize({ width, height: 960 }); await fits(`numbered monthly list ${width}`); await shot(`monthly-list-${width}`)
  }
  await page.getByPlaceholder('Buscar por nombre o número', { exact: true }).fill('11')
  await page.getByText('Informe mensual 12', { exact: true }).waitFor({ state: 'hidden' })
  await page.getByText('Informe mensual 11', { exact: true }).waitFor()
  assert.equal(await page.locator('.rw-saved-report').count(), 1)
  checks.push('Two reports with the same source name have distinct stable numbers, creation/update dates and numeric search')
  await open(preparedId)
  assert.equal(await page.getByRole('link', { name: /Ver reporte de ventas|Abrir reporte de ventas/ }).count(), 0)
  assert.equal(await page.getByRole('button', { name: 'Descargar borrador', exact: true }).count(), 0)
  assert.equal(await page.getByText('Para cambiar FACTURA, pulsa Editar en su campo. Las demás correcciones son opcionales.', { exact: true }).count(), 0)
  assert.equal(await page.locator('.rw-result-identity > .rw-file-icon').count(), 0)
  assert.equal(await page.locator('.rw-result-identity svg').count(), 1)
  if (downloadBytes) {
    const [download] = await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: 'Descargar informe', exact: true }).click()])
    assert.equal(download.suggestedFilename(), `VENTAS-MES-${preparedId}.xlsx`)
    const file = path.join(artifactDir, 'downloaded-ventas.xlsx'); await download.saveAs(file)
    assert.deepEqual(await fs.readFile(file), downloadBytes); assert.equal(exportCalls, 1)
    failResult = true
    await page.getByRole('button', { name: 'Descargar informe', exact: true }).click()
    await page.getByRole('alert').filter({ hasText: 'Descarga ficticia temporalmente no disponible' }).waitFor()
    failResult = false
    assert.equal(await table.locator('tbody tr').count(), 2)
    checks.push('Final download requests the saved version with CSRF, saves the validated Excel and retains the report on a recoverable download failure')
  }
  checks.push('Monthly header has one file icon, without redundant report/draft buttons or FACTURA hint')
  for (const width of [1440, 390, 320]) { await page.setViewportSize({ width, height: 960 }); await fits(`clean monthly ${width}`); await shot(`monthly-clean-${width}`) }
  assert.equal(await table.locator('thead th').count(), 10)
  assert.equal(await table.locator('tbody tr').count(), 2)
  await add()
  assert.equal(await dialog.locator('input, textarea, select').count(), 10)
  assert.equal(await dialog.locator('input[required], textarea[required]').count(), 10)
  assert.equal(await dialog.getByLabel('NUMERO OP', { exact: true }).evaluate(element => document.activeElement === element), true)
  await dialog.getByRole('button', { name: 'Agregar remisión', exact: true }).click()
  assert.equal(saves, 0, 'Empty form never calls the API')
  await fill()
  for (const [key, label] of fields) {
    await dialog.getByLabel(label, { exact: true }).fill('')
    await dialog.getByRole('button', { name: 'Agregar remisión', exact: true }).click()
    assert.equal(saves, 0, `Missing ${label} blocks save`)
    await dialog.getByLabel(label, { exact: true }).fill(values[key])
  }
  await dialog.getByLabel('NOMBRE', { exact: true }).fill('   ')
  await dialog.getByRole('button', { name: 'Agregar remisión', exact: true }).click()
  await dialog.getByRole('alert').filter({ hasText: 'Completa NOMBRE' }).waitFor()
  assert.equal(saves, 0, 'Whitespace cannot satisfy a required text field')
  await dialog.getByLabel('NOMBRE', { exact: true }).fill(values.client)
  checks.push('The panel contains exactly the ten table fields; every blank field and whitespace are blocked before mutation')
  for (const width of [320, 390, 768, 1024, 1440]) {
    await page.setViewportSize({ width, height: 960 }); await fits(`required panel ${width}`)
    if ([320, 1440].includes(width)) await shot(`remission-panel-${width}`)
  }
  await dialog.getByRole('button', { name: 'Cancelar', exact: true }).click()
  await dialog.waitFor({ state: 'hidden' }); assert.equal(saves, 0); assert.equal(reports.get(preparedId).groups.length, 2)
  await add(); await fill()
  await dialog.getByRole('button', { name: 'Cancelar y cerrar remisión', exact: true }).click()
  await dialog.waitFor({ state: 'hidden' }); assert.equal(saves, 0)
  await add(); await fill(); await dialog.getByLabel('NUMERO OP', { exact: true }).press('Escape')
  await dialog.waitFor({ state: 'hidden' }); assert.equal(saves, 0)
  checks.push('Cancel, close and Escape add no rows')
  await add(); await fill(); failSave = true
  await dialog.getByRole('button', { name: 'Agregar remisión', exact: true }).click()
  await dialog.getByRole('alert').filter({ hasText: 'Conflicto ficticio' }).waitFor()
  await retained(); assert.equal(reports.get(preparedId).groups.length, 2)
  failSave = false; holdSave = true
  const beforeDoubleClick = saves
  await dialog.getByRole('button', { name: 'Agregar remisión', exact: true }).evaluate(button => { button.click(); button.click() })
  await dialog.getByRole('button', { name: 'Guardando…', exact: true }).waitFor()
  assert.equal(saves, beforeDoubleClick + 1, 'A rapid double click submits once')
  assert.equal(await dialog.locator('input:disabled, textarea:disabled').count(), 10)
  assert.equal(await dialog.getByRole('button', { name: 'Cancelar', exact: true }).isDisabled(), true)
  assert.equal(await dialog.getByRole('button', { name: 'Cancelar y cerrar remisión', exact: true }).isDisabled(), true)
  releaseSave(); holdSave = false
  await dialog.waitFor({ state: 'hidden' })
  await page.getByRole('status').filter({ hasText: /Remisión (guardada|agregada)/ }).waitFor()
  assert.equal(await table.locator('tbody tr').count(), 3)
  const added = table.locator('tbody tr').filter({ hasText: values.number })
  await added.waitFor(); assert.ok((await added.innerText()).includes(values.detail))
  assert.ok((await added.getAttribute('class')).includes('rw-remission-row'))
  assert.equal(await added.locator('td[data-label]').count(), 10, 'A remission uses the same ten table columns')
  assert.equal(await added.locator('td').first().getByText('Remisión:', { exact: true }).count(), 1, 'Assistive technology can distinguish a remission')
  const colors = await table.locator('tbody tr').evaluateAll(rows => rows.map(row => getComputedStyle(row.querySelector('.rw-cell-value')).color))
  assert.notEqual(colors[0], colors[2], 'Remission values preserve the red visual distinction')
  assert.equal(await page.getByLabel('Total de VALOR_BRUT', { exact: true }).locator('strong').innerText(), '425,5')
  assert.equal(await page.getByRole('button', { name: 'Descargar informe', exact: true }).count(), 0)
  assert.equal(await page.getByRole('button', { name: 'Aprobar informe', exact: true }).count(), 1)
  checks.push('A failed save retains all ten values; retry/double click creates one row, updates total and invalidates the final approval')
  await page.reload(); await added.waitFor(); assert.equal(await table.locator('tbody tr').count(), 3)
  for (const width of [320, 390, 768, 1024, 1440]) { await page.setViewportSize({ width, height: 960 }); await fits(`saved prepared result ${width}`) }
  await shot('prepared-remission-saved')
  await editRemission(values.number, '250.75', '550,75')
  checks.push('The saved prepared row survives reload and fits 320–1440 px')
  await open(legacyId); await add()
  const legacyValues = { ...values, number: 'REM-LEGACY-001', amount: '0' }
  await fill(legacyValues)
  await dialog.getByRole('button', { name: 'Agregar remisión', exact: true }).click()
  await dialog.waitFor({ state: 'hidden' }); await table.locator('tbody tr').filter({ hasText: legacyValues.number }).waitFor()
  assert.equal(reports.get(legacyId).groups.length, 3); assert.equal(reports.get(legacyId).data.preparation, undefined)
  assert.equal(savedPayload.amount, 0, 'Zero is a valid completed numeric field')
  assert.equal(await table.locator('thead th').count(), 10)
  await page.reload(); await table.locator('tbody tr').filter({ hasText: legacyValues.number }).waitFor()
  assert.equal(await page.getByLabel('Total de VALOR_BRUT', { exact: true }).locator('strong').innerText(), '300')
  await page.setViewportSize({ width: 320, height: 960 }); await fits('legacy result 320'); await shot('legacy-remission-mobile')
  assert.equal(await page.getByRole('button', { name: 'Aprobar informe', exact: true }).count(), 0)
  await editRemission(legacyValues.number, '75', '375')
  checks.push('The same ten-field panel adds legacy rows without preparing the report; numeric zero remains valid')
  checks.push('Prepared and legacy remission editing requires complete fields and saves OP plus its manual amount together')
  permissions = ['commercial.reports.view']
  for (const id of [preparedId, legacyId]) {
    await open(id); assert.equal(await page.getByRole('button', { name: 'Agregar remisión', exact: true }).count(), 0)
    assert.equal(await table.locator('tbody tr').count(), 3)
  }
  checks.push('Read-only users can consult prepared and legacy rows but have no add-remission button')
  assert.deepEqual(errors, []); assert.deepEqual(unexpected, [])
  const result = { status: 'passed', mode: 'real-vue-synthetic-intercepted-api', checks, saves, previews, editSaves, requests, responsiveWidths: [320, 390, 768, 1024, 1440], artifactDir }
  await fs.writeFile(path.join(artifactDir, 'result.json'), JSON.stringify(result, null, 2)); console.log(JSON.stringify(result))
} catch (error) {
  console.error(JSON.stringify({ url: page.url(), errors, unexpected, saves, text: (await page.locator('body').innerText()).slice(0, 6000) }))
  throw error
} finally { await browser.close() }
