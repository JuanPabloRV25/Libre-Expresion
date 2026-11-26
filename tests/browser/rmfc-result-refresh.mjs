import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5203'
assert.ok(['127.0.0.1', 'localhost'].includes(new URL(base).hostname))
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_BROWSER_CHANNEL || undefined })
const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } })
page.setDefaultTimeout(12000)
const id = '95000000-0000-0000-0000-000000000001', historyId = '95000000-0000-0000-0000-000000000002'
const rowId = '95000000-0000-0000-0000-000000000006'
const rows = Array.from({ length: 6 }, (_, i) => ({ id: i === 5 ? rowId : `row-${i + 1}`, sourceRowIds: [], date: '2026-10-30', client: 'Cliente ficticio',
  product: 'Caja ficticia', productCode: 'PRUEBA', op: '', selectedHistoryId: null, documentType: 'RM01', documentNumber: String(7011 + i), quantity: 5,
  partial: 1250, balance: 'saldo conservado', candidateIds: i === 5 ? [historyId] : [], findings: [] }))
const finding = { id: 'finding-6', rowId, field: 'op', code: 'repeated_source_pair', message: 'Confirma la OP de esta remisión ficticia.', sourceRowIds: [] }
const report = { id, name: 'RMFC ficticio para actualización', version: 1, updatedAt: '2026-10-30T20:00:00Z', sourceFile: 'Actualización ficticia.xlsx',
  sourceRows: [], history: [], rows, retainedDecisions: [], findings: [finding], totalPending: 1, canRefreshOpMatches: false }
let editable = true, workspaceReads = 0, readFailure = false, staleRead = false
const writes = [], errors = [], checks = [], facts = [], workspaceCacheModes = []
const dto = () => structuredClone({ ...report, canEdit: editable })
function resolveOp(op) { rows[5].op = op; rows[5].selectedHistoryId = historyId; report.findings = []; report.totalPending = 0; report.version++ }
page.on('pageerror', e => errors.push(e.message)); page.on('dialog', dialog => dialog.accept())
await page.exposeFunction('recordWorkspaceCache', value => workspaceCacheModes.push(value))
await page.addInitScript(() => {
  const originalFetch = window.fetch
  window.fetch = (input, init) => {
    const request = new Request(input, init)
    if (/\/api\/commercial\/rmfc\/[^/]+\/workspace$/.test(new URL(request.url).pathname)) void window.recordWorkspaceCache(request.cache)
    return originalFetch(input, init)
  }
})
await page.route('**/api/**', async route => {
  const request = route.request(), path = new URL(request.url()).pathname
  const json = (body, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
  if (path === '/api/auth/me') return json({ id, firstName: 'Auxiliar', lastName: 'Ficticia', roles: ['Auxiliar Comercial'], availableRoles: [{ id, name: 'Auxiliar Comercial' }], activeRoleIds: [id],
    permissions: ['commercial.reports.view', ...(editable ? ['commercial.reports.edit'] : [])], isActive: true, mustChangePassword: false })
  if (path === '/api/auth/csrf') return json({ token: 'refresh-test' })
  if (path === `/api/commercial/rmfc/${id}/workspace`) {
    workspaceReads++
    if (readFailure) return json({ message: 'Consulta ficticia no disponible.' }, 503)
    const value = dto()
    if (staleRead) { value.version--; value.rows[5].op = '' }
    return json(value)
  }
  if (path.endsWith('/history/page')) return json({ items: [{ id: historyId, revision: 1, op: 'OP-90006', client: 'Cliente ficticio', reference: 'Caja ficticia', productCode: 'PRUEBA', product: 'Caja ficticia', nit: '' }], totalCount: 1, page: 1, pageSize: 5, totalPages: 1 })
  if (request.method() === 'PUT' && path === `/api/commercial/rmfc/${id}`) {
    const body = request.postDataJSON(); writes.push(body)
    assert.deepEqual(body, { action: 'op', rowId, historyId, version: report.version })
    assert.equal(request.headers()['x-xsrf-token'], 'refresh-test')
    resolveOp('OP-90006'); return json(dto())
  }
  if (request.method() !== 'GET') { writes.push({ unexpected: path }); return json({ message: 'Unexpected business write' }, 500) }
  return json([])
})
const search = () => page.getByRole('searchbox', { name: 'Buscar en el resultado' })
const refresh = () => page.getByRole('button', { name: 'Actualizar', exact: true, includeHidden: true })
const panel = () => page.getByRole('dialog', { name: 'Resolver incidencias', exact: true })
const row = () => page.locator(`[data-row-id="${rowId}"]:visible`)
async function expectOp(value) { await row().getByText(value, { exact: true }).waitFor() }
async function snapshot(name) {
  const op = await page.locator(`.rmfc-table [data-row-id="${rowId}"] td`).nth(3).innerText()
  const version = Number(await page.locator('.rmfc-file-meta strong').nth(1).innerText())
  const pending = Number(await page.getByRole('button', { name: /Resolver incidencias/ }).locator('.rmfc-count').innerText())
  assert.equal(pending, 0)
  facts.push({ id: name, op: op.trim(), version, pending })
}
async function openReview() { await page.getByRole('button', { name: /Resolver incidencias/ }).click(); await panel().waitFor() }
async function waitIdle() { await refresh().waitFor(); assert.equal(await refresh().isEnabled(), true) }
try {
  await page.goto(`${base}/commercial/reports/generation/${id}`); await search().fill('7016'); await expectOp('Sin verificar')
  await openReview(); resolveOp('OP-EXTERNA')
  const beforeClose = workspaceReads
  await page.keyboard.press('Escape'); await expectOp('OP-EXTERNA'); await waitIdle()
  assert.equal(workspaceReads, beforeClose + 1); assert.equal(writes.length, 0)
  assert.equal(await search().inputValue(), '7016'); await snapshot('close-review-rereads')
  checks.push('Closing an open review rereads the authoritative report and synchronizes a stale row, version and count without a business write')

  rows[5].op = ''; report.findings = [finding]; report.totalPending = 1; report.version++
  await refresh().click(); await expectOp('Sin verificar'); await waitIdle()
  await openReview(); await panel().getByRole('radio').check(); await panel().getByRole('button', { name: 'Guardar OP', exact: true }).click()
  await panel().getByRole('status').filter({ hasText: 'OP guardada' }).waitFor()
  assert.equal((await page.locator(`.rmfc-table [data-row-id="${rowId}"] td`).nth(3).innerText()).trim(), 'OP-90006')
  const readsBeforeResult = workspaceReads
  await panel().getByRole('button', { name: 'Ver registro actualizado' }).click(); await expectOp('OP-90006'); await waitIdle()
  assert.equal(workspaceReads, readsBeforeResult + 1); assert.equal(writes.length, 1)
  assert.equal(rows[5].partial, 1250); assert.equal(rows[5].balance, 'saldo conservado')
  await snapshot('saved-incidence-shown')
  checks.push('Guardar OP updates the result immediately; Ver registro actualizado rereads once and retains the actual row ID, amount and balance')

  await openReview(); const beforeX = workspaceReads
  await panel().getByRole('button', { name: 'Cerrar panel lateral', exact: true }).click(); await waitIdle()
  assert.equal(workspaceReads, beforeX + 1)
  await openReview(); const beforeButton = workspaceReads
  await panel().getByRole('button', { name: 'Cerrar revisión', exact: true }).click(); await waitIdle()
  assert.equal(workspaceReads, beforeButton + 1)
  checks.push('Escape, the X button, Cerrar revisión and Ver registro actualizado all refresh the result on leaving review')

  readFailure = true; await refresh().click()
  await page.getByRole('alert').filter({ hasText: 'No se pudo actualizar el resultado' }).waitFor(); await waitIdle(); await expectOp('OP-90006')
  await snapshot('failed-read-keeps-result')
  readFailure = false; staleRead = true; await refresh().click()
  await page.getByRole('alert').filter({ hasText: 'versión anterior' }).waitFor(); await waitIdle(); await expectOp('OP-90006')
  await snapshot('old-version-rejected')
  staleRead = false; await refresh().click(); await waitIdle(); await expectOp('OP-90006')
  assert.equal(await page.getByRole('alert').count(), 0); assert.equal(await search().inputValue(), '7016')
  checks.push('Failed or older reads preserve the last confirmed data and show a retryable error; manual refresh retains the search')

  await row().getByRole('button', { name: 'Editar', exact: true }).click()
  const editor = page.getByRole('dialog', { name: 'Editar registro', exact: true })
  await editor.getByLabel('Cliente', { exact: true }).fill('Borrador sin guardar')
  await editor.getByRole('status').filter({ hasText: 'Tienes cambios sin guardar' }).waitFor()
  assert.equal(await refresh().isDisabled(), true)
  const beforeCancel = workspaceReads
  await editor.getByRole('button', { name: 'Cancelar', exact: true }).click()
  assert.equal(workspaceReads, beforeCancel); assert.equal(writes.length, 1)
  checks.push('A draft blocks manual refresh and cancelling it neither reloads nor writes business data')

  editable = false; await page.reload(); await search().fill('7016'); await expectOp('OP-90006')
  assert.equal(await page.getByRole('button', { name: 'Editar', exact: true }).count(), 0)
  resolveOp('OP-NUEVA'); await refresh().click(); await expectOp('OP-NUEVA'); await waitIdle(); await snapshot('readonly-refresh')
  checks.push('Consultation-only users can refresh without gaining edit access')
  const target = process.env.PORTAL_RMFC_ARTIFACT_DIR
  if (target) await fs.mkdir(target, { recursive: true })
  for (const width of [1440, 390, 320]) {
    await page.setViewportSize({ width, height: 1000 }); await expectOp('OP-NUEVA')
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
    if (target) await page.screenshot({ path: `${target}/rmfc-refresh-${width}.png`, fullPage: true, animations: 'disabled' })
  }
  assert.ok(workspaceCacheModes.length > 1 && workspaceCacheModes.every(mode => mode === 'no-store'))
  assert.deepEqual(errors, []); assert.equal(writes.length, 1)
  checks.push('Desktop/mobile result and refresh action fit 1440/390/320 px; workspace GETs bypass cache and searches add no writes')
  const result = { status: 'passed', passed: checks.length, checks, mockBusinessWrites: writes.length, workspaceReads, browserErrors: errors }
  if (target) { await fs.writeFile(`${target}/result.json`, JSON.stringify(result, null, 2)); await fs.writeFile(`${target}/observed-ui.json`, JSON.stringify(facts, null, 2)) }
  console.log(JSON.stringify(result, null, 2))
} finally { await browser.close() }
