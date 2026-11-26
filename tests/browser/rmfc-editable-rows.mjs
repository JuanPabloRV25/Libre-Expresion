import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_BROWSER_CHANNEL || undefined })
const page = await browser.newPage({ viewport: { width: 1440, height: 1050 } })
page.setDefaultTimeout(12000)
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5197'
assert.ok(['127.0.0.1', 'localhost'].includes(new URL(base).hostname))
const id = '93000000-0000-0000-0000-000000000001', historyId = '93000000-0000-0000-0000-000000000002'
const errors = [], commands = [], checks = []
let editable = true, failSave = false, holdSave = false, release
let report = { id, name: 'RMFC ficticio', version: 1, updatedAt: '2026-10-30T20:00:00Z', sourceFile: 'Remisiones ficticias.xlsx',
  unlinkedDocuments: [{ rowId: '93000000-0000-0000-0000-000000000003', documentType: 'FE01', documentNumber: '0009352' }], history: [], historySnapshotId: historyId, sourceRows: [], retainedDecisions: [], findings: [], totalPending: 0,
  rows: [{ id, sourceRowIds: [id], date: '2026-10-30', client: 'Cliente ficticio', product: 'Referencia ficticia', productCode: 'P001',
    op: 'OP-90001', selectedHistoryId: historyId, documentType: 'RM01', documentNumber: '1.234.567', quantity: 2, partial: 30, balance: '', candidateIds: [historyId], findings: [] }] }
const dto = () => ({ ...report, canEdit: editable, canRefreshOpMatches: false })
page.on('pageerror', error => errors.push(error.message))
page.on('dialog', dialog => dialog.accept())
await page.route('**/api/**', async route => {
  const request = route.request(), path = new URL(request.url()).pathname
  const json = (body, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
  if (path === '/api/auth/me') return json({ id, firstName: 'Auxiliar', lastName: 'Ficticia', roles: ['Auxiliar Comercial'], availableRoles: [{ id, name: 'Auxiliar Comercial' }], activeRoleIds: [id], permissions: ['commercial.reports.view', ...(editable ? ['commercial.reports.edit'] : [])], isActive: true, mustChangePassword: false })
  if (path === '/api/auth/csrf') return json({ token: 'rmfc-edit-test' })
  if (path.endsWith('/history/page')) return json({ items: [{ id: historyId, revision: 1, op: 'OP-90001', client: 'Cliente ficticio', reference: 'Referencia ficticia', product: 'Caja', productCode: 'P001', nit: '' }], totalCount: 1, page: 1, pageSize: 5, totalPages: 1 })
  if (path === `/api/commercial/rmfc/${id}` && request.method() === 'PUT') {
    const body = request.postDataJSON(); commands.push(body)
    assert.equal(request.headers()['x-xsrf-token'], 'rmfc-edit-test'); assert.equal(body.version, report.version)
    if (holdSave) await new Promise(resolve => { release = resolve })
    if (failSave) return json({ message: 'Fallo ficticio; conserva la edición.' }, 503)
    assert.equal(body.action, 'documents')
    const row = report.rows[0]
    for (const field of body.rowFields) row[field] = body.rowValues[field]
    row.documents = [{ rowId: id, documentType: row.documentType, documentNumber: row.documentNumber }, row.documents?.[1] ?? { rowId: null, documentType: '', documentNumber: '' }]
    if (body.relatedDocument) { row.documents[1] = { rowId: body.relatedDocument.linkedRowId, documentType: body.relatedDocument.documentType, documentNumber: body.relatedDocument.documentNumber }; report.unlinkedDocuments = report.unlinkedDocuments.filter(d => d.rowId !== body.relatedDocument.linkedRowId) }
    if (body.rowFields.includes('op')) row.selectedHistoryId = body.rowValues.selectedHistoryId
    if (row.op !== 'OP-90001') report.findings = [{ id: 'unknown-op', rowId: id, field: 'op', code: 'not_registered', message: 'La OP no está registrada en el histórico del informe.', sourceRowIds: [] }]
    else report.findings = []
    row.findings = report.findings; report.totalPending = report.findings.length; report.version++
    return json(dto())
  }
  if (path.startsWith(`/api/commercial/rmfc/${id}`)) return json(dto())
  return json([])
})
const visit = async () => { await page.goto(`${base}/commercial/reports/generation/${id}`); await page.getByRole('heading', { name: 'Resultado del informe', exact: true }).waitFor() }
const edit = () => page.locator('.rmfc-table').getByRole('button', { name: 'Editar', exact: true }).first().click()
const panel = () => page.getByRole('dialog', { name: 'Editar registro', exact: true })
try {
  await visit()
  assert.equal((await page.locator('.rmfc-table tbody tr td').nth(5).innerText()).trim(), '1234567\nSin documento vinculado')
  const unlinkedSummaryCount = await page.getByText(/facturas sin vincular/).count()
  assert.equal(unlinkedSummaryCount, 0)
  const uiFacts = [{ id: 'standalone-unlinked-invoice-summary', visible: unlinkedSummaryCount > 0 }]
  checks.push('NUMERO DOCUMENTO renders without thousands separators')
  await edit(); assert.equal(await panel().locator('input:visible').count(), 11)
  await panel().getByLabel('Fecha', { exact: true }).fill('2026-11-07')
  await panel().getByLabel('Cliente', { exact: true }).fill('Cliente corregido')
  await panel().getByLabel('Referencia producto', { exact: true }).fill('Referencia corregida')
  await panel().getByLabel('OP', { exact: true }).fill('OP-90001')
  await panel().getByRole('button', { name: 'Buscar OP en el histórico', exact: true }).click()
  await panel().getByRole('button', { name: 'Usar OP OP-90001', exact: true }).click()
  await panel().getByLabel('Tipo documento 1', { exact: true }).fill('FE01')
  await panel().getByLabel('Número documento 1', { exact: true }).fill('00012345')
  await panel().getByLabel('Entrega parcial o total', { exact: true }).fill('0')
  await panel().getByLabel('Valor parcial o total', { exact: true }).fill('1.234,5')
  await panel().getByLabel('Saldo pendiente', { exact: true }).fill('N/A')
  await panel().getByText('Vincular factura del informe', { exact: true }).click()
  await panel().getByLabel('Factura', { exact: true }).selectOption('93000000-0000-0000-0000-000000000003')
  checks.push('The standalone unlinked block is absent while invoice selection remains available inside Edit')
  await panel().getByLabel('Tipo documento 2', { exact: true }).fill('FE02')
  await panel().getByLabel('Número documento 2', { exact: true }).fill('00056789')
  failSave = true
  await panel().getByRole('button', { name: 'Guardar cambios', exact: true }).click()
  await panel().getByRole('alert').filter({ hasText: 'Fallo ficticio' }).waitFor()
  assert.equal(await panel().getByLabel('Cliente', { exact: true }).inputValue(), 'Cliente corregido')
  assert.equal(await panel().getByLabel('Número documento 1', { exact: true }).inputValue(), '00012345')
  failSave = false; holdSave = true
  await panel().getByRole('button', { name: 'Guardar cambios', exact: true }).click()
  await panel().getByRole('button', { name: 'Guardando…', exact: true }).waitFor()
  assert.equal(await panel().getByRole('button', { name: 'Cancelar', exact: true }).isDisabled(), true)
  await page.keyboard.press('Escape'); assert.equal(await panel().isVisible(), true)
  for (let i = 0; !release && i < 100; i++) await new Promise(resolve => setTimeout(resolve, 10))
  assert.ok(release); release(); holdSave = false
  await panel().getByRole('status').filter({ hasText: 'Registro guardado' }).waitFor()
  assert.deepEqual([...commands.at(-1).rowFields].sort(), ['date', 'client', 'product', 'op', 'documentType', 'documentNumber', 'quantity', 'partial', 'balance'].sort())
  assert.equal(commands.at(-1).rowValues.quantity, 0); assert.equal(commands.at(-1).rowValues.partial, 1234.5)
  checks.push('Both document pairs and common fields save atomically with CSRF, selected historical OP, numeric zero and a text identifier with leading zeros')
  checks.push('A failed save preserves all inputs; in-flight save blocks duplicate actions and closing')
  await panel().getByRole('button', { name: 'Cancelar', exact: true }).click(); await visit()
  assert.equal((await page.locator('.rmfc-table tbody tr td').nth(5).innerText()).trim(), '00012345\n00056789')
  assert.equal((await page.locator('.rmfc-table tbody tr td').nth(7).innerText()).trim(), '1.234,5')
  assert.equal(await page.locator('.rmfc-table tbody tr').count(), 1)
  assert.equal((await page.locator('.rmfc-table tbody tr td').nth(4).innerText()).trim(), 'FE01\nFE02')
  checks.push('One result row stacks both aligned document pairs after reload without duplicating common values')
  await edit(); assert.equal(await panel().getByLabel('Número documento 2', { exact: true }).inputValue(), '00056789'); await panel().getByLabel('OP', { exact: true }).fill('NO-REGISTRADA')
  await panel().getByRole('button', { name: 'Guardar cambios', exact: true }).click()
  await panel().getByRole('status').filter({ hasText: '1 incidencia de OP pendiente' }).waitFor()
  await panel().getByRole('button', { name: 'Cancelar', exact: true }).click()
  await page.getByRole('button', { name: /Resolver incidencias/ }).click()
  await page.getByRole('dialog', { name: 'Resolver incidencias', exact: true }).getByText('La OP no está registrada en el histórico del informe.').first().waitFor()
  assert.equal(await page.locator('.rmfc-case').count(), 1)
  checks.push('An unregistered OP produces an OP-only incidence; quantity, date and amount are not prioritized as incidents')
  await page.getByRole('dialog', { name: 'Resolver incidencias', exact: true }).getByRole('button', { name: 'Cerrar revisión', exact: true }).click()
  const target = process.env.PORTAL_RMFC_ARTIFACT_DIR
  if (target) await fs.mkdir(target, { recursive: true })
  for (const width of [1440, 390, 320]) {
    await page.setViewportSize({ width, height: 1000 }); await page.waitForTimeout(350)
    const button = width > 800 ? page.locator('.rmfc-table').getByRole('button', { name: 'Editar', exact: true }).first() : page.locator('.rmfc-card-results').getByRole('button', { name: 'Editar', exact: true }).first()
    await button.click(); assert.equal(await panel().evaluate(el => el.scrollWidth <= el.clientWidth), true)
    if (target) await page.screenshot({ path: `${target}/rmfc-edit-${width}.png`, fullPage: true, animations: 'disabled' })
    await panel().getByRole('button', { name: 'Cancelar', exact: true }).click()
  }
  checks.push('The complete editor fits desktop and 390/320 px mobile views')
  editable = false; await visit(); assert.equal(await page.getByRole('button', { name: 'Editar', exact: true }).count(), 0)
  checks.push('Read-only users have no edit action')
  assert.deepEqual(errors, [])
  const result = { status: 'passed', passed: checks.length, checks, requests: commands.length, pageErrors: errors }
  if (target) { await fs.writeFile(`${target}/result.json`, JSON.stringify(result, null, 2)); await fs.writeFile(`${target}/observed-ui.json`, JSON.stringify(uiFacts, null, 2)) }
  console.log(JSON.stringify(result, null, 2))
} finally { await browser.close() }
