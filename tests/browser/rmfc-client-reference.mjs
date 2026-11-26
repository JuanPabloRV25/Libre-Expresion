import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
import os from 'node:os'
import path from 'node:path'

// Real Vue with a fully intercepted synthetic API; never edits business data.
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5187'
assert.ok(['127.0.0.1', 'localhost'].includes(new URL(base).hostname))
const artifacts = process.env.PORTAL_RMFC_ARTIFACT_DIR ?? path.join(os.tmpdir(), 'portal-rmfc-client-reference')
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_BROWSER_CHANNEL || undefined })
const page = await browser.newPage({ viewport: { width: 1440, height: 1050 } })
page.setDefaultTimeout(12000)
const id = '90000000-0000-0000-0000-000000000001'
const historyId = '90000000-0000-0000-0000-000000000002'
const errors = [], unexpected = [], commands = []
let editable = true, fail = 0, legacy = true
page.on('pageerror', error => errors.push(error.message))
let report = {
  id, name: 'RMFC ficticio', version: 4, updatedAt: '2026-10-20T14:00:00Z', sourceFile: 'Remisiones ficticias.xlsx',
  history: [], historySnapshotId: historyId, retainedDecisions: [],
  sourceRows: [{ id: 'source-1', sheet: 'Hoja1', excelRow: 2, vinNombre: 'Cliente ficticio', proNombre: 'Caja ficticia', sourceCells: {} }],
  rows: [{ id: 'row-1', sourceRowIds: ['source-1'], date: '2026-10-20', client: 'Cliente ficticio', productCode: 'P001', product: 'Caja ficticia', op: '', selectedHistoryId: null,
    documentType: 'RM01', documentNumber: '00042', quantity: 5, partial: 100.5, balance: '001 saldo', candidateIds: [historyId], findings: [] }],
  findings: [{ id: 'finding-1', rowId: 'row-1', field: 'op', code: 'confirmation_required', message: 'Confirma la OP.', sourceRowIds: ['source-1'] }], totalPending: 1,
}
function dto() { return { ...report, canEdit: editable && !legacy, canRefreshOpMatches: editable && legacy } }
await page.route('**/api/**', async route => {
  const request = route.request(), url = new URL(request.url()), method = request.method()
  const json = (value, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(value) })
  try {
    if (url.pathname === '/api/auth/me') return json({ id, documentNumber: 'SYNTHETIC', firstName: 'Auxiliar', lastName: 'Ficticia', email: 'qa@example.invalid',
      roles: ['Auxiliar comercial'], availableRoles: [{ id, name: 'Auxiliar comercial' }], activeRoleIds: [id], isActive: true, mustChangePassword: false,
      permissions: ['commercial.reports.view', ...(editable ? ['commercial.reports.edit'] : [])] })
    if (url.pathname === '/api/auth/csrf') return json({ token: 'synthetic' })
    if (url.pathname === `/api/commercial/rmfc/${id}/workspace` && method === 'GET') return json(dto())
    if (url.pathname === `/api/commercial/rmfc/${id}` && method === 'PUT') {
      const body = request.postDataJSON(); commands.push(body)
      assert.equal(request.headers()['x-xsrf-token'], 'synthetic'); assert.equal(url.searchParams.get('compact'), 'true')
      assert.deepEqual(body, { action: 'matchOps', version: 4 }); assert.ok(editable && legacy)
      if (fail) { const status = fail; fail = 0; return json({ message: 'Fallo sintético.' }, status) }
      await new Promise(resolve => setTimeout(resolve, 250))
      report = { ...report, version: 5, findings: [], totalPending: 0, rows: [{ ...report.rows[0], op: 'OP-UNICA', selectedHistoryId: historyId }] }; legacy = false
      return json(dto())
    }
    unexpected.push(`${method} ${url.pathname}`); return json({ message: 'Unexpected route' }, 500)
  } catch (error) { unexpected.push(error.message); return json({ message: error.message }, 500) }
})
const button = () => page.getByRole('button', { name: 'Actualizar cruce de OP', exact: true })
const open = async () => { await page.goto(`${base}/commercial/reports/generation/${id}`); await page.getByRole('heading', { name: 'Resultado del informe', exact: true }).waitFor() }
try {
  await fs.mkdir(artifacts, { recursive: true }); await open()
  assert.ok(await button().isEnabled()); assert.equal(await page.getByRole('button', { name: 'Editar', exact: true }).count(), 0)
  fail = 500; await button().click(); await page.getByRole('alert').filter({ hasText: 'Tu edición sigue aquí' }).waitFor()
  assert.ok(await button().isEnabled()); assert.equal(report.version, 4)
  fail = 409; await button().click(); await page.getByRole('alert').filter({ hasText: 'otra sesión' }).waitFor()
  assert.ok(await button().isDisabled()); await page.getByRole('button', { name: 'Cargar última versión', exact: true }).click()
  await button().waitFor(); await button().click(); assert.ok(await button().isDisabled())
  await page.getByRole('status').filter({ hasText: 'Cruce de OP actualizado' }).waitFor()
  assert.equal(await button().count(), 0); assert.equal(report.version, 5); assert.equal(report.rows[0].balance, '001 saldo')
  assert.equal(report.rows[0].quantity, 5); assert.equal(report.rows[0].partial, 100.5)
  assert.equal(await page.locator('.rmfc-table tbody tr').getByText('OP-UNICA', { exact: true }).count(), 1)
  for (const width of [1440, 390]) {
    await page.setViewportSize({ width, height: 1050 }); await page.screenshot({ path: path.join(artifacts, `updated-${width}.png`), fullPage: true })
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
  }
  editable = false; legacy = true; await page.reload(); await page.getByRole('heading', { name: 'Resultado del informe', exact: true }).waitFor()
  assert.equal(await button().count(), 0); assert.equal(await page.getByRole('button', { name: 'Editar', exact: true }).count(), 0)
  assert.equal(commands.length, 3); assert.deepEqual(errors, []); assert.deepEqual(unexpected, [])
  const result = { status: 'passed', syntheticApiOnly: true, legacyRefresh: true, csrfAndVersion: true, compactResponse: true, errorRetry: true,
    conflictRequiresReload: true, busyButtonDisabled: true, preservedBalanceQuantityAndPartial: true, readOnlyProtected: true, widths: [1440, 390], commands: commands.length, errors, unexpected }
  await fs.writeFile(path.join(artifacts, 'result.json'), JSON.stringify(result, null, 2)); console.log(JSON.stringify(result))
} finally { await browser.close() }
