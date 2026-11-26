import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_BROWSER_CHANNEL || undefined })
const page = await browser.newPage({ viewport: { width: 1440, height: 1050 } })
page.setDefaultTimeout(10000)
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5181'
const artifactDir = process.env.PORTAL_RMFC_ARTIFACT_DIR ?? 'artifacts/rmfc'
const id = '10000000-0000-0000-0000-000000000001', userId = '20000000-0000-0000-0000-000000000001'
let permissions = ['commercial.reports.view', 'commercial.reports.edit', 'commercial.reports.export']
const errors = [], routes = [], dialogs = []
let creates = 0, saves = 0, failure = 0, rejectDialog = false
page.on('pageerror', error => errors.push(error.message))
page.on('dialog', async dialog => { dialogs.push(dialog.message()); if (rejectDialog) { rejectDialog = false; await dialog.dismiss() } else await dialog.accept() })
const history = Array.from({ length: 12 }, (_, i) => ({ id: `history-${i}`, revision: 1, op: `50${i}`, client: 'Cliente ficticio', nit: 'TEST', reference: `Referencia de prueba ${i}`, productCode: 'PRUEBA', product: `Producto ficticio ${i}` }))
const sourceRows = Array.from({ length: 12 }, (_, i) => ({ id: `source-${i}`, excelRow: i + 2, sheet: 'Hoja1', sourceCells: { MCNPRODUCT: i === 2 ? '' : 'PRUEBA', MCNNUMEDOC: String(900 + i), MCNPARCI_O: i === 2 ? '0' : '50' }, mcnVincula: i === 2 ? null : 'TEST', vinNombre: i === 2 ? null : 'Cliente ficticio', mcnProduct: i === 2 ? null : 'PRUEBA', proNombre: i === 2 ? null : `Referencia ${i}`, mcnFecha: '2026-10-14', mcnTipoDoc: i === 2 ? 'FE01' : 'RM01', mcnNumeDoc: String(900 + i), mcnCantid: i === 2 ? 0 : 5, mcnParciO: i === 2 ? 0 : 50 }))
const finding = (i, field, code = 'confirmation_required') => ({ id: `finding-${i}-${field}`, rowId: `row-${i}`, field, code, message: field === 'op' ? 'Verifica la OP que pertenece a este documento.' : field === 'quantity' ? 'Las cantidades son diferentes. Confirma la cantidad de entrega.' : 'Completa los datos de esta partida.', sourceRowIds: [sourceRows[i].id] })
const rows = Array.from({ length: 9 }, (_, i) => ({ id: `row-${i}`, sourceRowIds: i === 0 ? ['source-0', 'source-9'] : [sourceRows[i].id], date: '2026-10-14', client: sourceRows[i].vinNombre ?? '', productCode: sourceRows[i].mcnProduct ?? '', product: sourceRows[i].proNombre ?? '', op: i === 0 ? '' : '501', selectedHistoryId: i === 0 ? null : 'history-1', documentType: sourceRows[i].mcnTipoDoc, documentNumber: sourceRows[i].mcnNumeDoc, quantity: i === 0 ? null : sourceRows[i].mcnCantid, partial: i === 0 ? 100 : sourceRows[i].mcnParciO, balance: '', candidateIds: history.map(value => value.id), findings: [] }))
let report = { id, name: 'Informe RMFC ficticio', version: 1, updatedAt: '2026-10-14T14:00:00Z', sourceFile: 'Remisiones ficticias.xlsx', sourceRows, history, rows, findings: [finding(0, 'op'), finding(0, 'quantity'), finding(2, 'productCode', 'missing_or_invalid'), ...Array.from({ length: 5 }, (_, i) => finding(i + 3, 'op'))], retainedDecisions: [{ id: 'retained-1', rowId: 'old-group', field: 'balance', value: 'Saldo anterior ficticio', sourceRowIds: ['source-1'], reviewed: false, reason: 'Las partidas cambiaron de grupo.' }], canEdit: true, totalPending: 0 }
report.findings.push({ id: 'retained-finding', rowId: 'old-group', field: 'balance', code: 'retained_decision', message: 'Revisa el saldo anterior conservado.', sourceRowIds: ['source-1'], retainedId: 'retained-1' })
function summarize() { report.totalPending = report.findings.length; for (const row of report.rows) row.findings = report.findings.filter(value => value.rowId === row.id); report.canEdit = permissions.includes('commercial.reports.edit'); return report }
summarize()
await page.route('**/api/**', async route => {
  try {
    const request = route.request(), path = new URL(request.url()).pathname, method = request.method()
    const json = (value, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(value) })
    if (path === '/api/auth/me') return json({ id: userId, documentNumber: 'TEST', firstName: 'Auxiliar', lastName: 'Ficticia', email: 'rmfc@example.test', area: null, roles: ['Auxiliar comercial'], availableRoles: [{ id: userId, name: 'Auxiliar comercial' }], activeRoleIds: [userId], permissions, isActive: true, mustChangePassword: false })
    if (path === '/api/auth/csrf') return json({ token: 'synthetic-csrf' })
    if (method !== 'GET') assert.equal(request.headers()['x-xsrf-token'], 'synthetic-csrf')
    if (path === '/api/commercial/rmfc' && method === 'GET') return json(Array.from({ length: 7 }, (_, i) => ({ id, name: `Informe RMFC ficticio ${i}`, version: report.version, updatedAt: report.updatedAt, totalRows: report.rows.length, totalPending: report.totalPending })))
    if (path === '/api/commercial/rmfc' && method === 'POST') { creates++; return json(summarize()) }
    if (path === `/api/commercial/rmfc/${id}` && method === 'GET') return json(summarize())
    if (path === `/api/commercial/rmfc/${id}` && method === 'PUT') {
      saves++; const body = request.postDataJSON(); assert.equal(body.version, report.version)
      if (failure) { const status = failure; failure = 0; return json({ message: status === 409 ? 'Versión diferente.' : 'No se pudo guardar.' }, status) }
      if (body.action === 'op') { const row = report.rows.find(value => value.id === body.rowId); assert.ok(row); row.op = history.find(value => value.id === body.historyId).op; row.selectedHistoryId = body.historyId; report.findings = report.findings.filter(value => value.rowId !== row.id || value.field !== 'op') }
      else if (body.action === 'quantity') { const row = report.rows.find(value => value.id === body.rowId); row.quantity = body.quantity; report.findings = report.findings.filter(value => value.rowId !== row.id || value.field !== 'quantity') }
      else if (body.action === 'balance') { const row = report.rows.find(value => value.id === body.rowId); assert.equal(typeof body.balance, 'string'); row.balance = body.balance }
      else if (body.action === 'source') { const source = report.sourceRows.find(value => value.id === body.sourceRowId); assert.ok(source); assert.deepEqual(body.sourceValues.sourceCells, source.sourceCells); Object.assign(source, body.sourceValues); const row = report.rows.find(value => value.sourceRowIds.includes(source.id)); row.productCode = source.mcnProduct; row.product = source.proNombre; row.client = source.vinNombre; assert.equal(row.partial, 0, 'FE01 must not inherit another partial'); report.findings = report.findings.filter(value => value.sourceRowIds[0] !== source.id || value.field !== 'productCode') }
      else if (body.action === 'dismissRetained') { assert.equal(body.retainedId, 'retained-1'); report.retainedDecisions[0].reviewed = true; report.findings = report.findings.filter(value => value.retainedId !== body.retainedId) }
      else assert.fail(`Unexpected save action ${body.action}`)
      report.version++; return json(summarize())
    }
    routes.push(`${method} ${path}`); return json({ message: 'Unexpected synthetic route' }, 500)
  } catch (error) { routes.push(error.stack); return route.fulfill({ status: 500, contentType: 'application/json', body: JSON.stringify({ message: error.message }) }) }
})
const visible = selector => page.locator(selector).filter({ visible: true })
const rowAction = (rowId, name) => visible(`[data-row-id="${rowId}"]`).getByRole('button', { name, exact: true })
const sidePanel = name => page.getByRole('dialog', { name, exact: true })
async function assertIconActions(rowId) {
  const group = visible(`[data-row-id="${rowId}"]`).getByRole('group', { name: /^Acciones del documento / })
  assert.equal(await group.count(), 1, `${rowId}: one accessible action group`)
  const bounds = []
  for (const name of ['Editar', 'Ver filas de origen', 'Ver incidencias']) {
    const action = group.getByRole('button', { name, exact: true })
    assert.equal((await action.textContent()).trim(), '', `${name}: only the icon is displayed`)
    assert.equal(await action.getAttribute('aria-label'), name, `${name}: retains its accessible name`)
    assert.ok((await action.getAttribute('title'))?.trim(), `${name}: has an explanatory tooltip`)
    assert.equal(await action.locator('svg').count(), 1, `${name}: displays one icon`)
    assert.equal(await action.locator('svg').getAttribute('aria-hidden'), 'true', `${name}: decorative icon does not repeat its name`)
    const box = await action.boundingBox()
    assert.ok(box, `${name}: icon button is visible`)
    bounds.push(box)
  }
  for (let index = 1; index < bounds.length; index++) {
    const previous = bounds[index - 1], current = bounds[index]
    assert.ok(Math.abs((current.y + current.height / 2) - (previous.y + previous.height / 2)) <= 2, `${rowId}: actions stay on one horizontal line`)
    assert.ok(current.x >= previous.x + previous.width - 1, `${rowId}: action buttons do not overlap`)
  }
}
async function assertPanel(name) {
  const panel = sidePanel(name)
  await panel.waitFor({ state: 'visible' })
  await panel.evaluate(async element => { await Promise.all(element.getAnimations().map(animation => animation.finished.catch(() => undefined))) })
  assert.equal(await panel.getAttribute('aria-modal'), 'true')
  assert.equal(await panel.evaluate(element => element.contains(document.activeElement)), true, `${name}: focus enters the panel`)
  return panel
}
async function openRowIncidence(rowId) { await rowAction(rowId, 'Ver incidencias').click(); return assertPanel('Resolver incidencias') }
async function closeReview() {
  const close = page.getByRole('button', { name: 'Cerrar panel lateral', exact: true })
  if (await close.isVisible()) { await close.click(); await page.getByRole('dialog').waitFor({ state: 'hidden' }) }
}
try {
  await fs.mkdir(artifactDir, { recursive: true })
  await page.goto(`${base}/commercial/reports/generation`)
  await page.getByRole('heading', { name: 'Remisión y facturas', exact: true }).waitFor()
  assert.equal(await page.locator('.rmfc-saved').count(), 5)
  await page.getByRole('navigation', { name: 'Páginas de informes RMFC guardados' }).getByRole('button', { name: 'Página siguiente' }).click()
  assert.equal(await page.locator('.rmfc-saved').count(), 2)
  await page.locator('#rmfc-upload-file').setInputFiles({ name: 'Remisiones ficticias.xlsx', mimeType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', buffer: Buffer.from('synthetic-only') })
  await page.getByRole('button', { name: 'Preparar informe', exact: true }).click()
  await page.waitForURL(`**/generation/${id}`)
  await page.getByRole('heading', { name: 'Resultado del informe', exact: true }).waitFor()
  assert.equal(creates, 1); assert.equal(await visible('.rmfc-table tbody tr').count(), 5)
  assert.equal(await page.getByRole('button', { name: 'Descargar informe', exact: true }).count(), 0)
  const headers = page.locator('.rmfc-table thead th')
  assert.equal(await headers.count(), 10)
  assert.equal((await headers.last().textContent()).trim(), 'Acciones')
  const firstCells = visible('[data-row-id="row-0"]').locator('td')
  assert.equal(await firstCells.count(), 10)
  for (let index = 0; index < 9; index++) assert.equal(await firstCells.nth(index).locator('button, input').count(), 0, `Data cell ${index + 1} has no actions`)
  assert.equal(await firstCells.last().getByRole('button').count(), 3)
  for (const name of ['Editar', 'Ver filas de origen', 'Ver incidencias']) assert.equal(await firstCells.last().getByRole('button', { name, exact: true }).count(), 1)
  await assertIconActions('row-0')
  assert.equal(await page.getByRole('button', { name: 'Ver partidas', exact: true }).count(), 0)
  const sourceAction = rowAction('row-0', 'Ver filas de origen')
  await sourceAction.click()
  let panel = await assertPanel('Filas de origen')
  assert.equal(await panel.locator('.rmfc-source-preview .rmfc-source-card').count(), 2)
  for (let index = 0; index < 10; index++) {
    await page.keyboard.press('Tab')
    const focusState = await panel.evaluate(element => ({ inside: element.contains(document.activeElement), active: document.activeElement?.outerHTML.slice(0, 300), documentFocused: document.hasFocus() }))
    assert.equal(focusState.inside, true, `Tab stays inside the modal panel: ${JSON.stringify(focusState)}`)
  }
  await page.keyboard.press('Escape')
  await panel.waitFor({ state: 'hidden' })
  assert.equal(await sourceAction.evaluate(element => element === document.activeElement), true, 'Closing restores focus to its row action')
  await sourceAction.click()
  panel = await assertPanel('Filas de origen')
  await page.mouse.click(10, 300)
  await panel.waitFor({ state: 'hidden' })
  await openRowIncidence('row-0')
  assert.equal(await page.locator('.rmfc-candidate').count(), 5)
  assert.equal(await page.locator('.rmfc-candidate input:checked').count(), 0, 'No automatic OP selection')
  await page.locator('.rmfc-candidate input').first().check()
  const before = report.totalPending
  await page.getByRole('button', { name: 'Guardar OP', exact: true }).click()
  await page.getByRole('status').filter({ hasText: 'OP guardada' }).waitFor()
  assert.equal(report.totalPending, before - 1)
  assert.ok(report.findings.some(value => value.rowId === 'row-0' && value.field === 'quantity'))
  await page.getByLabel('Cantidad final de entrega').fill('12')
  failure = 500
  await page.getByRole('button', { name: 'Guardar cantidad', exact: true }).click()
  await page.getByRole('alert').filter({ hasText: 'Tu edición sigue aquí' }).waitFor()
  assert.equal(await page.getByLabel('Cantidad final de entrega').inputValue(), '12')
  await page.getByRole('button', { name: 'Guardar cantidad', exact: true }).click()
  await page.getByRole('status').filter({ hasText: 'Cantidad guardada' }).waitFor()
  assert.equal(report.rows[0].quantity, 12)
  await closeReview()
  assert.equal(await rowAction('row-0', 'Ver incidencias').isDisabled(), true, 'Resolved rows retain a disabled incidence action')
  const editAction = rowAction('row-0', 'Editar')
  await editAction.click()
  panel = await assertPanel('Editar registro')
  const balanceInput = panel.getByLabel('Saldo pendiente del documento 900', { exact: true })
  await balanceInput.fill('25')
  const unsavedVersion = report.version, savesBeforeCancel = saves
  for (const close of ['escape', 'button', 'backdrop']) {
    rejectDialog = true
    if (close === 'escape') await page.keyboard.press('Escape')
    else if (close === 'button') await panel.getByRole('button', { name: 'Cerrar panel lateral', exact: true }).click()
    else await page.mouse.click(10, 300)
    assert.equal(await panel.isVisible(), true, `Declining ${close} preserves the open editor`)
    assert.equal(await balanceInput.inputValue(), '25')
  }
  await panel.getByRole('button', { name: 'Cancelar', exact: true }).click()
  await panel.waitFor({ state: 'hidden' })
  assert.equal(report.version, unsavedVersion)
  assert.equal(report.rows[0].balance, '')
  assert.equal(saves, savesBeforeCancel, 'Cancel does not save or change the report')
  await editAction.click()
  panel = await assertPanel('Editar registro')
  await panel.getByLabel('Saldo pendiente del documento 900', { exact: true }).fill('0')
  failure = 500
  await panel.getByRole('button', { name: 'Guardar saldo pendiente', exact: true }).click()
  await page.getByRole('alert').filter({ hasText: 'Tu edición sigue aquí' }).waitFor()
  assert.equal(await panel.getByLabel('Saldo pendiente del documento 900', { exact: true }).inputValue(), '0', 'Failed balance save preserves the editor input')
  assert.equal(report.rows[0].balance, '')
  await panel.getByRole('button', { name: 'Guardar saldo pendiente', exact: true }).click()
  await page.getByRole('status').filter({ hasText: 'Saldo pendiente guardado' }).waitFor()
  assert.equal(report.rows[0].balance, '0')
  await closeReview()
  await openRowIncidence('row-2')
  await page.getByRole('button', { name: 'Corregir partida', exact: true }).click()
  await page.getByLabel('Código del producto', { exact: true }).fill('FE-EXPLICITA')
  await page.getByLabel('Referencia del producto', { exact: true }).fill('Referencia confirmada de factura')
  await page.getByLabel('Cliente', { exact: true }).fill('Cliente confirmado')
  await page.getByRole('button', { name: 'Guardar corrección', exact: true }).click()
  await page.getByRole('status').filter({ hasText: 'Corrección guardada' }).waitFor()
  assert.equal(report.rows[2].partial, 0)
  await closeReview()
  await page.getByRole('button', { name: /Resolver incidencias/ }).click()
  const incidents = page.getByRole('navigation', { name: 'Páginas de incidencias RMFC' })
  await incidents.getByRole('button', { name: 'Página siguiente' }).click()
  await page.getByRole('button', { name: /Saldo pendiente · Documento sin número/ }).click()
  await page.getByRole('button', { name: 'No aplicar este dato anterior', exact: true }).click()
  await page.getByRole('status').filter({ hasText: 'Dato anterior revisado' }).waitFor()
  assert.equal(report.retainedDecisions[0].reviewed, true)
  await closeReview()
  for (const width of [320, 390, 768, 1024, 1440]) {
    await page.setViewportSize({ width, height: 1050 })
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `No horizontal page scroll at ${width}`)
    const visibleRows = await visible('.rmfc-table tbody tr, .rmfc-result-card').count()
    assert.equal(visibleRows, 5, `Five result records at ${width}`)
    assert.equal(await visible('[data-row-id="row-0"]').getByRole('button').count(), 3, `Row actions stay grouped at ${width}`)
    await assertIconActions('row-0')
    await page.screenshot({ path: `${artifactDir}/result-${width}.png`, fullPage: true })
    await rowAction('row-1', 'Ver filas de origen').click()
    panel = await assertPanel('Filas de origen')
    assert.equal(await panel.evaluate(element => { const rect = element.getBoundingClientRect(); return rect.left >= 0 && rect.right <= innerWidth && rect.top >= 0 && rect.bottom <= innerHeight }), true, `Panel fits viewport at ${width}`)
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `Panel adds no horizontal page scroll at ${width}`)
    await page.screenshot({ path: `${artifactDir}/source-panel-${width}.png`, fullPage: true })
    await closeReview()
  }
  await page.setViewportSize({ width: 1440, height: 1050 })
  await openRowIncidence('row-3')
  await page.locator('.rmfc-candidate input').first().check()
  failure = 409
  await page.getByRole('button', { name: 'Guardar OP', exact: true }).click()
  await page.getByRole('alert').filter({ hasText: 'otra sesión' }).waitFor()
  assert.equal(await page.locator('.rmfc-candidate input:checked').count(), 1, '409 preserves the chosen OP')
  assert.equal(await page.getByRole('button', { name: 'Guardar OP', exact: true }).isDisabled(), true)
  const navigationDialogs = dialogs.length
  rejectDialog = true
  await page.goBack()
  await page.waitForURL(`**/generation/${id}`)
  assert.equal(dialogs.length, navigationDialogs + 1, 'Browser back protects an unsaved modal correction')
  await sidePanel('Resolver incidencias').getByRole('button', { name: 'Cargar última versión', exact: true }).click()
  await page.getByRole('heading', { name: 'Resultado del informe', exact: true }).waitFor()
  await page.getByRole('button', { name: /Resolver incidencias/ }).click()
  await page.locator('.rmfc-candidate input').first().check()
  rejectDialog = true
  await page.getByRole('button', { name: 'Cerrar revisión', exact: true }).click()
  assert.equal(await page.locator('.rmfc-case-content').count(), 1)
  await page.getByRole('button', { name: 'Cancelar edición', exact: true }).click()
  await closeReview()
  report.findings = []; summarize()
  await page.reload()
  await page.getByRole('heading', { name: 'Resultado del informe', exact: true }).waitFor()
  assert.equal(await page.getByRole('button', { name: /Descargar/ }).count(), 0)
  const beforeReadOnly = { saves, creates }
  permissions = ['commercial.reports.view']
  report.findings = [finding(3, 'op')]
  await page.reload()
  await page.getByRole('heading', { name: 'Resultado del informe', exact: true }).waitFor()
  assert.equal(await page.getByRole('button', { name: 'Editar', exact: true }).count(), 0)
  assert.equal(await page.getByRole('button', { name: 'Descargar informe', exact: true }).count(), 0)
  panel = await openRowIncidence('row-3')
  assert.equal(await panel.locator('.rmfc-candidate input').count(), 5)
  for (const input of await panel.locator('.rmfc-candidate input').all()) assert.equal(await input.isDisabled(), true)
  assert.equal(await panel.getByRole('button', { name: 'Guardar OP', exact: true }).count(), 0)
  await closeReview()
  await rowAction('row-0', 'Ver filas de origen').click()
  await assertPanel('Filas de origen')
  await closeReview()
  await page.goto(`${base}/commercial/reports/generation`)
  await page.getByRole('heading', { name: 'Remisión y facturas', exact: true }).waitFor()
  assert.equal(await page.locator('#rmfc-upload-file').count(), 0)
  assert.deepEqual({ saves, creates }, beforeReadOnly)
  assert.deepEqual(errors, []); assert.deepEqual(routes, [])
  const result = { status: 'passed', syntheticApiOnly: true, creates, saves, downloadUnavailable: true, actionsColumn: true, iconOnlyRowActions: true, accessibleActionTooltips: true, horizontalActionGroup: true, sourceRowsRenamed: true, accessibleSidePanels: true, modalFocusTrapped: true, escapeAndBackdropClose: true, dirtyPanelCloseProtected: true, cancelDoesNotSave: true, exactFindingCorrection: true, independentQuantity: true, noAutomaticOp: true, balanceZeroPreserved: true, noFePartialInheritance: true, retainedDecisionExplicit: true, fivePerPage: true, widths: [320, 390, 768, 1024, 1440], conflictInputPreserved: true, dirtyNavigationProtected: true, readOnlyProtected: true, errors, routes }
  await fs.writeFile(`${artifactDir}/result.json`, JSON.stringify(result, null, 2))
  console.log(JSON.stringify(result))
} catch (error) {
  await fs.writeFile(`${artifactDir}/failure.json`, JSON.stringify({ message: error.message, creates, saves, failure, errors, routes, body: await page.locator('body').innerText().catch(() => '') }, null, 2))
  await page.screenshot({ path: `${artifactDir}/failure.png`, fullPage: true }).catch(() => {})
  throw error
} finally { await browser.close() }
