import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
import path from 'node:path'
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5197'
const artifacts = process.env.PORTAL_REPORT_ARTIFACT_DIR
assert.ok(artifacts)
await fs.mkdir(artifacts, { recursive: true })
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_BROWSER_CHANNEL || undefined })
const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } })
const id = '11111111-1111-1111-1111-111111111111'
const history = ['7900', '7901', '7902', '7903', '7904', '7905'].map(number => ({ id: `00000000-0000-0000-0000-${number.padStart(12, '0')}`, number, client: 'Cliente ficticio', product: `Producto ficticio ${number}`, data: { cells: Array.from({ length: 21 }, (_, i) => i === 0 ? number : i === 5 ? 'Cliente ficticio' : i === 6 ? `Referencia ${number}` : '') } }))
const details = [1, 2].map(n => ({ id: `source-${n}`, number: 'FICT-1', date: '2026-10-27', client: 'Cliente ficticio', term: '30', rawAmount: 4800000, detail: `Producto ficticio / venta ${n}`, line: 'EMPAQUE', seller: 'Asesora ficticia', managerOp: '7900', sourceRow: n + 1, sourceFile: 'ficticio.xlsx', sheet: 'Ventas' }))
const row = { key: 'row', documentId: '', number: 'FICT-1', date: '2026-10-27', op: 'N/A', product: '', client: 'Cliente ficticio', term: '30', amount: 4800000, factura: 'F01', line: 'EMPAQUE', seller: 'Asesora ficticia', details: details.map(d => d.detail), detailIds: details.map(d => d.id), issues: ['Confirma las OP de esta venta.'], modified: false, amountMode: 'legacy', opCount: 0 }
const finding = { id: 'finding', code: 'op_relationship_undetermined', field: 'NUMERO OP', rule: 'explicit_op', initialClassification: 'validation', resolution: 'pending', provenance: 'automatic', proposal: 'N/A', reason: row.issues[0], detailIds: row.detailIds, evidence: [], allowedActions: ['set_manual_op', 'keep_na'] }
let report = { id, name: 'Informe ficticio de prueba', version: 1, updatedAt: '2026-10-27T17:00:00Z', lastExportedVersion: null, groups: [structuredClone(row)], controls: [], canExport: false, canExportDraft: true, canApprove: false, canExportFinal: false,
  data: { currentSourceId: id, sourceFile: 'ficticio.xlsx', sha256: 'synthetic', details, documents: [], edits: [], unappliedEdits: [], warnings: [], preparation: { ruleVersion: 4, status: 'generated_with_observations', historyFingerprint: 'synthetic', history: [], automaticRows: [structuredClone(row)], rows: [structuredClone(row)], changes: [], rowEdits: [], review: { schemaVersion: 1, policyVersion: 1, cases: [{ id: 'case', rowKey: 'row', scope: 'row', classification: 'validation', findings: [finding] }], decisions: [], approvals: [], summary: { sourceRows: 2, finalRows: 1, automaticRows: 0, humanResolvedRows: 0, validationRows: 1, conflictRows: 0, filePendingCases: 0, pendingCases: 1, pendingFindings: 1 } } } } }
let previews = 0, saves = 0, failSave = false, lastPayload, editable = true
const checks = [], errors = [], unexpected = []
page.on('pageerror', e => errors.push(e.message))
function result(body) {
  const next = structuredClone(report), correction = body.saleCorrections[0]
  next.groups = correction.parts.map((part, n) => ({ ...row, key: `corrected-${n}`, op: history.find(h => h.id === part.historyId).number, amount: part.amount, amountMode: 'corrected', opCount: 1, saleCorrection: true, modified: true, issues: [], detailIds: part.detailIds, details: details.filter(d => part.detailIds.includes(d.id)).map(d => d.detail) }))
  next.data.preparation.rows = structuredClone(next.groups)
  next.data.preparation.review.cases = next.groups.map(r => ({ id: r.key, rowKey: r.key, scope: 'row', classification: 'validation', findings: [{ ...finding, id: `finding-${r.key}`, resolution: 'resolved', provenance: 'human' }] }))
  Object.assign(next.data.preparation.review.summary, { finalRows: 2, validationRows: 0, pendingCases: 0, pendingFindings: 0, humanResolvedRows: 2 })
  next.canApprove = true
  return next
}
await page.route('**/api/**', async route => {
  const req = route.request(), url = new URL(req.url()), pathname = url.pathname
  const json = (data, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(data) })
  if (pathname === '/api/auth/me') return json({ id, firstName: 'Auxiliar', lastName: 'Ficticia', roles: ['Auxiliar Comercial'], availableRoles: [{ id, name: 'Auxiliar Comercial' }], activeRoleIds: [id], permissions: ['commercial.reports.view', ...(editable ? ['commercial.reports.edit'] : [])], isActive: true, mustChangePassword: false })
  if (pathname === '/api/auth/csrf') return json({ token: 'synthetic-csrf' })
  if (pathname === `/api/commercial/reports/${id}/workspace`) return json(report)
  if (pathname === `/api/commercial/reports/${id}/history/page`) {
    assert.equal(url.searchParams.get('version'), String(report.version))
    const search = (url.searchParams.get('search') || '').toLowerCase(), current = Number(url.searchParams.get('page')), size = Number(url.searchParams.get('pageSize'))
    const values = history.filter(h => [h.number, h.client, h.data.cells[6]].join(' ').toLowerCase().includes(search))
    return json({ items: values.slice((current - 1) * size, current * size), page: current, pageSize: size, totalCount: values.length, totalPages: Math.ceil(values.length / size) })
  }
  if (pathname === `/api/commercial/reports/${id}/prepared/preview`) { previews++; lastPayload = req.postDataJSON(); return json(result(lastPayload)) }
  if (pathname === `/api/commercial/reports/${id}/prepared` && req.method() === 'PUT') {
    saves++; lastPayload = req.postDataJSON()
    if (failSave) return json({ message: 'Versión desactualizada. Los cambios no se guardaron.' }, 409)
    report = result(lastPayload); report.version++; return json(report)
  }
  unexpected.push(pathname); return json({ message: 'Unexpected route' }, 500)
})
try {
  await page.goto(`${base}/commercial/reports/ventas/${id}?review=1`)
  await page.getByRole('button', { name: 'Corregir OP y valor bruto', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: 'Corregir OP y valor bruto', exact: true })
  await dialog.getByRole('checkbox').check()
  assert.equal(await dialog.getByLabel('Valor bruto venta 1', { exact: true }).inputValue(), '')
  assert.equal(await dialog.getByLabel('Valor bruto venta 2', { exact: true }).inputValue(), '')
  assert.equal(await dialog.getByRole('button', { name: 'Guardar corrección', exact: true }).isDisabled(), true)
  assert.equal(await dialog.getByRole('radio', { checked: true }).count(), 0)
  await dialog.getByRole('button', { name: 'Previsualizar corrección', exact: true }).click()
  assert.equal(previews, 0)
  checks.push('explicit-split-keeps-source-identities-and-requires-op-and-amount-per-sale')
  await dialog.getByLabel('Valor bruto venta 1', { exact: true }).fill('3000000')
  await dialog.getByLabel('Valor bruto venta 2', { exact: true }).fill('1800000')
  await dialog.getByRole('radio').first().check()
  await dialog.getByRole('button', { name: 'Venta 2 · fila 3 · Elegir OP', exact: true }).click()
  await dialog.getByLabel('Buscar OP para corregir venta').fill('7901')
  await dialog.getByRole('radio').waitFor()
  await dialog.getByRole('radio').check()
  const reason = dialog.getByLabel('Motivo de la corrección de ventas')
  assert.equal(await reason.inputValue(), '')
  assert.equal(await reason.getAttribute('minlength'), null)
  await dialog.getByText('Motivo de la corrección (opcional)', { exact: true }).waitFor()
  for (const width of [1440, 1024, 390, 320]) {
    await page.setViewportSize({ width, height: 1000 })
    await page.waitForFunction(() => { const r = document.querySelector('.sidebar').getBoundingClientRect(); return innerWidth <= 820 ? r.right <= 0 : r.left >= -1 })
    assert.ok(await dialog.evaluate(d => d.scrollWidth <= d.clientWidth + 1), `Dialog overflow ${width}`)
    await page.screenshot({ path: path.join(artifacts, `correction-${width}.png`) })
  }
  checks.push('searchable-report-history-and-four-responsive-widths')
  await dialog.getByRole('button', { name: 'Previsualizar corrección', exact: true }).click()
  await dialog.getByRole('region', { name: 'Vista previa de ventas corregidas' }).waitFor()
  assert.equal(previews, 1); assert.equal(saves, 0)
  assert.deepEqual(lastPayload.rowEdits, [])
  assert.equal(lastPayload.version, 1)
  assert.deepEqual(lastPayload.saleCorrections[0].parts.map(p => [p.detailIds, p.historyId, p.amount]), [[['source-1'], history[0].id, 3000000], [['source-2'], history[1].id, 1800000]])
  assert.equal(lastPayload.saleCorrections[0].reason, '')
  await reason.fill('OK')
  await dialog.getByRole('button', { name: 'Previsualizar corrección', exact: true }).click()
  await dialog.getByRole('region', { name: 'Vista previa de ventas corregidas' }).waitFor()
  assert.equal(lastPayload.saleCorrections[0].reason, 'OK')
  await reason.fill('')
  await dialog.getByRole('button', { name: 'Previsualizar corrección', exact: true }).click()
  await dialog.getByRole('region', { name: 'Vista previa de ventas corregidas' }).waitFor()
  checks.push('optional-reason-empty-and-short-preview-preserve-rows-and-corrected-amounts-without-saving')
  failSave = true
  await dialog.getByRole('button', { name: 'Guardar corrección', exact: true }).click()
  await dialog.getByRole('alert').filter({ hasText: 'Versión desactualizada' }).waitFor()
  assert.equal(await dialog.getByLabel('Valor bruto venta 1', { exact: true }).inputValue(), '3.000.000')
  assert.equal(await dialog.getByRole('radio', { checked: true }).count(), 1)
  failSave = false
  await dialog.getByRole('button', { name: 'Guardar corrección', exact: true }).click()
  await dialog.waitFor({ state: 'hidden' })
  assert.equal(saves, 2); assert.equal(report.groups.length, 2)
  assert.equal(lastPayload.saleCorrections[0].reason, '')
  checks.push('empty-reason-saves-and-conflict-retains-local-corrections')
  await page.goto(`${base}/commercial/reports/monthly/${id}`)
  await page.getByRole('button', { name: 'Editar otros campos', exact: true }).click()
  await page.getByRole('button', { name: /Editar fila/ }).first().click()
  await page.getByRole('dialog', { name: 'Editar fila', exact: true }).waitFor()
  assert.equal(await page.getByRole('button', { name: 'Recuperar propuesta automática', exact: true }).count(), 0)
  await page.getByRole('dialog').getByText('Corregido por la auxiliar', { exact: true }).waitFor()
  await page.getByRole('button', { name: 'Corregir OP y valor bruto', exact: true }).click()
  await dialog.waitFor()
  await dialog.getByRole('button', { name: 'Cancelar', exact: true }).click()
  checks.push('reopened-monthly-result-retains-correction-and-can-be-reviewed-again')
  assert.deepEqual(errors, []); assert.deepEqual(unexpected, [])
  await fs.writeFile(path.join(artifacts, 'result.json'), JSON.stringify({ status: 'passed', checks, syntheticApiOnly: true, previews, saves, errors, unexpected }, null, 2))
  console.log(JSON.stringify({ status: 'passed', checks }))
} catch (e) {
  await fs.writeFile(path.join(artifacts, 'failure.json'), JSON.stringify({ message: e.message, body: await page.locator('body').innerText(), errors, unexpected }, null, 2))
  await page.screenshot({ path: path.join(artifacts, 'failure.png'), fullPage: true }); throw e
} finally { await browser.close() }
