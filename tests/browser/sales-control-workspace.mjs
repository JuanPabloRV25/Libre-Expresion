import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
import path from 'node:path'
import os from 'node:os'
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5193'
assert.ok(['127.0.0.1', 'localhost'].includes(new URL(base).hostname))
const artifacts = process.env.PORTAL_CONTROL_ARTIFACT_DIR ?? path.join(os.tmpdir(), 'portal-control-browser')
await fs.mkdir(artifacts, { recursive: true })
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_BROWSER_CHANNEL || undefined })
const context = await browser.newContext({ viewport: { width: 1440, height: 1000 } })
const page = await context.newPage(); const errors = [], unexpected = [], checks = []
page.on('pageerror', e => errors.push(e.message)); page.on('dialog', dialog => dialog.accept()); page.setDefaultTimeout(12000)
const id = '82000000-0000-0000-0000-000000000001', previewId = '82000000-0000-0000-0000-000000000002', rmfcId = '82000000-0000-0000-0000-000000000003', monthlyId = '82000000-0000-0000-0000-000000000004'
let readOnly = false, conflict = false, puts = 0, prepares = 0, applications = 0
const statuses = ['Planta', 'Inventario', 'Entregado', 'Pendiente de Facturar']
const row = { id, op: '00123', version: 1, status: 'Planta', observation: '', forecast: [], updatedAt: '2026-10-19T18:00:00Z', calculated: { ingressDate: '2026-01-01', values: { client: 'Cliente ficticio', reference: 'Volantes ficticios', productCode: 'P001', executive: 'Ejecutiva ficticia', quantity: 4000000, unitPrice: 2, orderValue: 8000000, delivery: '2026-11-01' }, invoices: ['FE01 900', 'FE01 901'], months: ['2026-05', '2026-06'], invoiced: 3000000, pending: 5000000, pendingQuantity: 2500000, notes: [], inTraffic: true } }
const selection = { rmfcIds: [rmfcId], monthlyIds: [monthlyId] }
const sources = [{ id: rmfcId, kind: 'rmfc', name: 'RMFC final ficticio', version: 1 }, { id: monthlyId, kind: 'monthly', name: 'Mensual final ficticio', version: 1 }]
const info = { id, version: 1, updatedAt: '2026-10-19T18:00:00Z', selection, sources, statuses, summary: [{ status: 'Planta', orders: 1, pending: 5000000, withoutAmount: 0 }], canRebuild: true, rebuildMessage: null }
const preview = { id: previewId, version: 1, state: 'Preview', newOrders: 0, updatedOrders: 1, unchangedOrders: 0, unassignedDocuments: 0, sources }
const documents = Array.from({ length: 25 }, (_, i) => ({ reportId: rmfcId, reportName: 'RMFC final ficticio', rowKey: `R${i}`, op: '00123', type: 'FE01', number: `F${i + 1}`, date: '2026-05-01', client: 'Cliente ficticio', product: 'Producto ficticio', quantity: 10, amount: 120000, balance: '0' }))
const events = [], jobs = new Map()
const remote = (items, p = 1, size = 20) => ({ items: items.slice((p - 1) * size, p * size), page: p, pageSize: size, totalCount: items.length, totalPages: Math.ceil(items.length / size) })
await context.route('**/*', route => { const u = new URL(route.request().url()); return ['http:', 'https:'].includes(u.protocol) && !['127.0.0.1', 'localhost'].includes(u.hostname) ? route.abort('blockedbyclient') : route.continue() })
await page.route('**/api/**', async route => {
  const req = route.request(), url = new URL(req.url()), p = url.pathname, method = req.method()
  const json = (data, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(data) })
  const job = (kind, resultReportId = previewId) => { const value = { id: `83000000-0000-0000-0000-${String(jobs.size + 1).padStart(12, '0')}`, kind, status: 'Completed', progress: 100, resultReportId, message: kind === 'control-apply' ? 'Control actualizado.' : 'Proceso completado.', downloadUrl: kind === 'control-export' ? '/api/fictitious-result' : null }; jobs.set(value.id, value); return value }
  try {
    if (p === '/api/auth/me') return json({ id, documentNumber: 'FICTICIO', firstName: 'Auxiliar', lastName: 'Ficticia', email: 'synthetic@example.invalid', roles: ['Prueba'], availableRoles: [{ id, name: 'Prueba' }], activeRoleIds: [id], permissions: ['commercial.reports.view', ...(readOnly ? [] : ['commercial.reports.edit', 'commercial.reports.export'])], isActive: true, mustChangePassword: false })
    if (p === '/api/auth/csrf') return json({ token: 'synthetic-csrf' })
    if (method !== 'GET') assert.equal(req.headers()['x-xsrf-token'], 'synthetic-csrf')
    if (p.startsWith('/api/commercial/report-jobs/by-request/')) return json({ message: 'No existe' }, 404)
    if (p === '/api/commercial/control-ventas/info') return json(info)
    if (p === '/api/commercial/control-ventas/') return json(remote((!url.searchParams.get('search') || [row.op, row.calculated.values.client, row.calculated.values.reference, row.calculated.values.executive].some(value => value.toLowerCase().includes(url.searchParams.get('search').toLowerCase()))) && (!url.searchParams.get('status') || row.status === url.searchParams.get('status')) ? [row] : []))
    if (p === `/api/commercial/control-ventas/${id}` && method === 'GET') return json({ entry: row, canEdit: !readOnly })
    if (p === `/api/commercial/control-ventas/${id}` && method === 'PUT') {
      const value = req.postDataJSON(); assert.deepEqual(Object.keys(value).sort(), ['version', 'status', 'observation', 'forecast'].sort()); assert.equal(value.version, row.version); puts++
      if (conflict) return json({ message: 'El control cambió. Conserva tus cambios.' }, 409)
      Object.assign(row, value, { version: row.version + 1 }); info.version++
      info.summary = [{ status: row.status, orders: 1, pending: 5000000, withoutAmount: 0 }]
      events.unshift({ id: `E${puts}`, actor: 'Auxiliar ficticia', at: '2026-10-19T18:00:00Z', ...value }); return json(row)
    }
    if (p === `/api/commercial/control-ventas/${id}/documents`) return json(remote(documents, Number(url.searchParams.get('page') || 1)))
    if (p === `/api/commercial/control-ventas/${id}/history`) return json(remote(events, Number(url.searchParams.get('page') || 1), 10))
    if (p === '/api/commercial/rmfc/page') return json(remote([{ id: rmfcId, name: 'RMFC final ficticio', version: 1 }], 1, 10))
    if (p === '/api/commercial/reports/page') return json(remote([{ id: monthlyId, name: 'Mensual final ficticio', version: 1 }], 1, 10))
    if (p === '/api/commercial/control-ventas/prepare') { assert.deepEqual(req.postDataJSON().selection, selection); prepares++; return json(job('control-prepare'), 202) }
    if (p === `/api/commercial/control-ventas/previews/${previewId}`) return json(preview)
    if (p === `/api/commercial/control-ventas/previews/${previewId}/rows`) return json(remote([{ op: '00123', action: 'Actualizar', notes: [] }]))
    if (p === `/api/commercial/control-ventas/previews/${previewId}/apply`) { assert.equal(req.postDataJSON().version, preview.version); applications++; info.version++; preview.state = 'Applied'; return json(job('control-apply', id), 202) }
    if (p === '/api/commercial/report-jobs/export') { assert.equal(req.postDataJSON().kind, 'control-export'); assert.equal(req.postDataJSON().version, info.version); return json(job('control-export', id), 202) }
    if (p.match(/^\/api\/commercial\/report-jobs\/.+\/result$/)) return route.fulfill({ contentType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', body: Buffer.from('Synthetic download') })
    unexpected.push(`${method} ${p}`); return json({ message: 'Ruta no prevista en prueba sintética' }, 500)
  } catch (e) { unexpected.push(e.message); return json({ message: e.message }, 500) }
})
try {
  await page.goto(`${base}/commercial/reports/control-ventas`)
  await page.getByRole('heading', { name: 'Cuadro control de ventas', exact: true }).waitFor()
  assert.equal(await page.locator('.sidebar a.active').innerText(), 'Cuadro control de ventas')
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).waitFor()
  assert.ok((await page.locator('.control-table').innerText()).includes('5.000.000'))
  for (const width of [320, 390, 1440]) {
    await page.setViewportSize({ width, height: 1000 }); await page.waitForFunction(() => document.documentElement.scrollWidth <= innerWidth + 1)
    await page.waitForFunction(() => { const box = document.querySelector('.sidebar').getBoundingClientRect(); return innerWidth <= 820 ? box.right <= 0 : box.left >= -1 })
    await page.screenshot({ path: path.join(artifacts, `table-${width}.png`), fullPage: true })
  }
  checks.push('submodule-responsive-table-and-number-formatting')
  assert.equal(await page.locator('.control-table td[data-label="Ejecutivo"]').innerText(), 'Ejecutiva ficticia')
  await page.getByPlaceholder('Buscar en el control').fill('Ejecutiva ficticia')
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).waitFor()
  await page.getByPlaceholder('Buscar en el control').fill('')
  row.calculated.values.executive = ''
  await page.reload()
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).waitFor()
  assert.equal(await page.locator('.control-table td[data-label="Ejecutivo"]').innerText(), '—')
  row.calculated.values.executive = 'Ejecutiva ficticia'
  await page.reload()
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).waitFor()
  checks.push('executive-name-search-and-missing-name-without-incidence')
  await page.getByRole('button', { name: 'Actualizar control', exact: true }).click(); let dialog = page.getByRole('dialog')
  await dialog.getByRole('checkbox', { name: /RMFC final ficticio/ }).waitFor(); assert.equal(await dialog.locator('input[type=file]').count(), 0)
  assert.equal(await dialog.getByRole('checkbox', { name: /RMFC final ficticio/ }).isChecked(), true)
  await dialog.getByRole('combobox', { name: /^Tipo de informe/ }).selectOption('monthly')
  await dialog.getByRole('checkbox', { name: /Mensual final ficticio/ }).waitFor(); assert.equal(await dialog.getByRole('checkbox', { name: /Mensual final ficticio/ }).isChecked(), true)
  await dialog.getByRole('button', { name: 'Preparar vista previa', exact: true }).click()
  await dialog.getByRole('button', { name: 'Confirmar actualización', exact: true }).waitFor(); assert.equal(prepares, 1); assert.equal(applications, 0)
  await page.screenshot({ path: path.join(artifacts, 'preview.png'), fullPage: true })
  await dialog.getByRole('button', { name: 'Confirmar actualización', exact: true }).click(); await page.getByText('Control actualizado. El seguimiento manual se conserva.', { exact: true }).waitFor(); assert.equal(applications, 1)
  checks.push('saved-final-source-selection-preview-and-confirmation-without-file-upload')
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).click(); dialog = page.getByRole('dialog')
  await dialog.getByLabel('Observaciones', { exact: true }).fill('Cambio descartado'); await dialog.getByRole('button', { name: 'Cerrar panel lateral' }).click(); assert.equal(puts, 0)
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).click()
  await dialog.getByLabel('Estado de la OP', { exact: true }).selectOption('Inventario')
  await dialog.getByLabel('Observaciones', { exact: true }).fill('Nota ficticia conservada')
  await dialog.getByRole('button', { name: 'Agregar mes', exact: true }).click()
  await dialog.getByLabel('Mes previsto 1', { exact: true }).fill('2026-11')
  await dialog.getByLabel('Valor previsto 1', { exact: true }).fill('4000000'); await dialog.getByLabel('Valor previsto 1', { exact: true }).blur()
  assert.equal(await dialog.getByLabel('Valor previsto 1', { exact: true }).inputValue(), '4.000.000')
  await page.screenshot({ path: path.join(artifacts, 'tracking.png'), fullPage: true })
  await dialog.getByRole('button', { name: 'Guardar seguimiento', exact: true }).click(); await page.getByText('Seguimiento guardado.', { exact: true }).waitFor()
  await page.locator('.control-table').getByText('Nota ficticia conservada', { exact: true }).waitFor(); assert.deepEqual(row.forecast, [{ month: '2026-11', amount: 4000000 }])
  checks.push('manual-only-save-cancel-forecast-number-formatting-and-visible-observation')
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).click(); await dialog.locator('.trafico-history').getByText('Nota ficticia conservada', { exact: true }).waitFor()
  await dialog.getByRole('button', { name: 'Facturas y documentos', exact: true }).click(); await dialog.getByText('FE01 F1', { exact: true }).waitFor()
  assert.equal(await dialog.getByRole('button', { name: 'Guardar seguimiento', exact: true }).count(), 0); assert.equal(await dialog.locator('textarea, select').count(), 0)
  await dialog.getByRole('navigation', { name: 'Documentos de la OP' }).getByRole('button', { name: 'Página siguiente' }).click(); await dialog.getByText('FE01 F25', { exact: true }).waitFor()
  await page.screenshot({ path: path.join(artifacts, 'documents.png'), fullPage: true })
  await dialog.getByRole('button', { name: 'Seguimiento', exact: true }).click(); conflict = true
  await dialog.getByLabel('Observaciones', { exact: true }).fill('Borrador que debo conservar'); await dialog.getByRole('button', { name: 'Guardar seguimiento', exact: true }).click(); await dialog.getByRole('alert').waitFor()
  assert.equal(await dialog.getByLabel('Observaciones', { exact: true }).inputValue(), 'Borrador que debo conservar'); conflict = false
  await dialog.getByRole('button', { name: 'Cerrar panel lateral' }).click()
  checks.push('read-only-document-pages-history-and-409-draft-preservation')
  await page.getByPlaceholder('Buscar en el control').fill('no coincide'); await page.getByText('No hay OP que coincidan con esta vista.', { exact: true }).waitFor()
  await page.getByPlaceholder('Buscar en el control').fill('00123'); await page.getByRole('button', { name: 'Editar seguimiento 00123' }).waitFor()
  const download = page.waitForEvent('download'); await page.getByRole('button', { name: 'Descargar Excel', exact: true }).click(); assert.equal((await download).suggestedFilename(), 'CUADRO CONTROL DE VENTAS.xlsx')
  readOnly = true; await page.reload(); await page.getByRole('button', { name: 'Consultar OP 00123' }).waitFor()
  assert.equal(await page.getByRole('button', { name: 'Actualizar control', exact: true }).count(), 0); assert.equal(await page.getByRole('button', { name: 'Descargar Excel', exact: true }).count(), 0)
  await page.getByRole('button', { name: 'Consultar OP 00123' }).click(); await dialog.getByLabel('Observaciones', { exact: true }).waitFor(); assert.equal(await dialog.getByLabel('Observaciones', { exact: true }).isDisabled(), true)
  checks.push('search-download-and-read-only-permissions')
  await dialog.getByRole('button', { name: 'Cerrar panel lateral' }).click()
  readOnly = false; info.canRebuild = false; info.rebuildMessage = 'Los saldos conservan el corte del Excel importado.'
  await page.reload(); await page.getByText(info.rebuildMessage, { exact: true }).waitFor()
  assert.equal(await page.getByRole('button', { name: 'Actualizar control', exact: true }).count(), 0)
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).click()
  assert.equal(await dialog.getByLabel('Observaciones', { exact: true }).isDisabled(), false)
  assert.equal(await dialog.getByRole('button', { name: 'Guardar seguimiento', exact: true }).count(), 1)
  checks.push('imported-cut-keeps-tracking-editable-without-offering-partial-rebuild')
  assert.deepEqual(errors, []); assert.deepEqual(unexpected, [])
  const result = { status: 'passed', syntheticApiOnly: true, checks, widths: [320, 390, 1440], puts, prepares, applications, errors, unexpected }
  await fs.writeFile(path.join(artifacts, 'result.json'), JSON.stringify(result, null, 2)); console.log(JSON.stringify(result))
} catch (e) {
  await fs.writeFile(path.join(artifacts, 'failure.json'), JSON.stringify({ error: e.message, errors, unexpected, body: await page.locator('body').innerText() }, null, 2)); await page.screenshot({ path: path.join(artifacts, 'failure.png'), fullPage: true }); throw e
} finally { await browser.close() }
