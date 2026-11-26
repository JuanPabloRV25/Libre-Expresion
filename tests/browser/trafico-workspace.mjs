import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
import path from 'node:path'
import os from 'node:os'

const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5193'
assert.ok(['127.0.0.1', 'localhost'].includes(new URL(base).hostname))
const artifacts = process.env.PORTAL_TRAFICO_ARTIFACT_DIR ?? path.join(os.tmpdir(), 'portal-trafico-browser')
await fs.mkdir(artifacts, { recursive: true })
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_BROWSER_CHANNEL || undefined })
const context = await browser.newContext({ viewport: { width: 1440, height: 1000 } })
const page = await context.newPage()
const errors = [], unexpected = [], checks = []
page.on('pageerror', error => errors.push(error.message)); page.on('dialog', dialog => dialog.accept())
page.setDefaultTimeout(12000)
let readOnly = false, conflict = false, puts = 0, applications = 0
const id = '94000000-0000-0000-0000-000000000001', batchId = '94000000-0000-0000-0000-000000000002'
const rows = [{ id, op: '00123', version: 1, ingressDate: '2026-10-19', status: 'PDE PLANEACION', observation: '', updatedAt: '2026-10-19T18:00:00Z', values: { client: 'Cliente ficticio', reference: 'Volantes ficticios', productCode: 'P001', executive: 'Ejecutiva ficticia', delivery: '2026-10-30', quantity: 4000000, unitPrice: 2, orderValue: 8000000, managerIngress: '2026-10-10' } }]
const initialTiming = { asOf: '2026-10-27', closedOn: null, plannedBusinessDays: 9, elapsedBusinessDays: 6, remainingBusinessDays: 3, overdueBusinessDays: 0, state: 'onTrack', message: 'Faltan 3 días hábiles' }
rows[0].timing = { ...initialTiming }
rows[0].values.agreedDelivery = rows[0].values.delivery
rows[0].schedule = { asOf: '2026-10-27', firstClosedOn: null, transitBusinessDays: 6, agreedBusinessDays: 9, state: 'onTrack', message: 'En curso' }
const statusGroups = [
  { id: 'preparacion', name: 'Preparación', statuses: ['PDE PLANEACION', 'PDTE DE APROBACION', 'ESPERANDO MATERIAL'] },
  { id: 'produccion', name: 'Producción', statuses: ['PROGRAMADO PARA IMPRESIÓN', 'EN TERMINADOS', 'TROQUELANDO', 'DESBASURANDO', 'PEGANDO'] },
  { id: 'entrega', name: 'Despacho y entrega', statuses: ['LISTO PARA DESPACHO', 'INVENTARIO ENTREGA PARCIAL', 'ENTREGADO'] },
  { id: 'novedades', name: 'Novedades', statuses: ['EN REPROCESO', 'ANULADA', 'POR CONFIRMAR'] },
]
const statuses = statusGroups.flatMap(group => group.statuses)
const facts = Array.from({ length: 25 }, (_, index) => ({ op: '00123', file: 'InfoProd ficticio.xlsx', sheet: 'Origen variable', row: index + 2, client: 'Cliente ficticio', productCode: 'P001', reference: 'Volantes ficticios', quantity: 4000000, unitPrice: 2, remission: `RM${index + 1}`, remissionDate: '2026-10-12', remissionValue: 8000000, invoice: `FE${index + 1}`, invoiceDate: '2026-10-12', invoiceValue: 8000000 }))
const sourceValues = { ...rows[0].values }
const events = []
let batch = { id: batchId, kind: 'infoprod', fileName: 'Fuente con otro nombre.xlsx', state: 'Preview', version: 1, sourceRows: 25, ignoredRows: 0, newOrders: 0, updatedOrders: 1, unchangedOrders: 0, totalOrders: 1 }
const jobs = new Map()
const remote = (values, current = 1, size = 20) => ({ items: values.slice((current - 1) * size, current * size), page: current, pageSize: size, totalCount: values.length, totalPages: Math.ceil(values.length / size) })
await context.route('**/*', route => {
  const url = new URL(route.request().url())
  return ['http:', 'https:'].includes(url.protocol) && !['127.0.0.1', 'localhost'].includes(url.hostname) ? route.abort('blockedbyclient') : route.continue()
})
await page.route('**/api/**', async route => {
  const req = route.request(), url = new URL(req.url()), pathname = url.pathname, method = req.method()
  const json = (data, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(data) })
  try {
    if (pathname === '/api/auth/me') return json({ id, documentNumber: 'FICTICIO', firstName: 'Auxiliar', lastName: 'Ficticia', email: 'fictitious@example.invalid', roles: ['Prueba'], availableRoles: [{ id, name: 'Prueba' }], activeRoleIds: [id], permissions: ['commercial.reports.view', ...(readOnly ? [] : ['commercial.reports.edit', 'commercial.reports.export'])], isActive: true, mustChangePassword: false })
    if (pathname === '/api/auth/csrf') return json({ token: 'synthetic-csrf' })
    if (pathname === '/api/commercial/rmfc/page' && method === 'GET') return json(remote([]))
    if (method !== 'GET') assert.equal(req.headers()['x-xsrf-token'], 'synthetic-csrf')
    if (pathname.startsWith('/api/commercial/report-jobs/by-request/')) return json({ message: 'No existe' }, 404)
    if (pathname === '/api/commercial/report-jobs' && method === 'POST') {
      assert.match(req.postData() || '', /trafico-infoprod/)
      const job = { id: 'preview-job', kind: 'trafico-infoprod', status: 'Completed', progress: 100, resultReportId: batchId, createdAt: '', updatedAt: '' }
      jobs.set(job.id, job); return json(job, 202)
    }
    if (pathname === '/api/commercial/report-jobs/export') {
      assert.equal(req.postDataJSON().kind, 'trafico-export')
      const job = { id: 'export-job', kind: 'trafico-export', status: 'Completed', progress: 100, downloadUrl: '/api/commercial/report-jobs/export-job/result', createdAt: '', updatedAt: '' }
      jobs.set(job.id, job); return json(job, 202)
    }
    if (pathname === '/api/commercial/report-jobs/export-job/result') return route.fulfill({ status: 200, contentType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', body: 'Synthetic download; workbook structure tested in backend' })
    if (pathname.startsWith('/api/commercial/report-jobs/') && method === 'GET') return json(jobs.get(pathname.split('/').at(-1)))
    if (pathname === `/api/commercial/trafico/batches/${batchId}/apply`) {
      const value = req.postDataJSON(); assert.equal(value.version, batch.version); assert.ok(value.requestKey)
      applications++; batch = { ...batch, state: 'Applied', version: batch.version + 1 }
      const job = { id: 'apply-job', kind: 'trafico-apply', status: 'Completed', progress: 100, resultReportId: batchId, message: 'Datos de Tráfico incorporados.', createdAt: '', updatedAt: '' }
      jobs.set(job.id, job); return json(job, 202)
    }
    if (pathname === `/api/commercial/trafico/batches/${batchId}`) return json(batch)
    if (pathname === `/api/commercial/trafico/batches/${batchId}/preview`) return json(remote([{ op: '00123', action: 'Actualizar', partCount: 25 }]))
    if (pathname === '/api/commercial/trafico/status-groups') return json(statusGroups)
    if (pathname === '/api/commercial/trafico/' && method === 'GET') {
      const term = (url.searchParams.get('search') || '').toLowerCase(), status = url.searchParams.get('status')
      const group = statusGroups.find(group => group.id === url.searchParams.get('statusGroup'))
      assert.equal(url.searchParams.get('pageSize'), '10')
      return json(remote(rows.filter(row => `${row.op} ${row.values.client} ${row.values.reference}`.toLowerCase().includes(term) && (!status || row.status === status) && (!group || group.statuses.includes(row.status))), Number(url.searchParams.get('page') || 1), Number(url.searchParams.get('pageSize'))))
    }
    if (pathname === `/api/commercial/trafico/${id}/history`) return json(remote(events, Number(url.searchParams.get('page') || 1), 10))
    if (pathname === `/api/commercial/trafico/${id}/sources/infoprod`) return json(remote(facts, Number(url.searchParams.get('page') || 1)))
    if (pathname === `/api/commercial/trafico/${id}` && method === 'GET') return json({ entry: rows[0], sourceValues, statuses, statusGroups, sources: { infoprod: facts.slice(0, 20) }, sourceCounts: { infoprod: 25 }, canEdit: !readOnly })
    if (pathname === `/api/commercial/trafico/${id}` && method === 'PUT') {
      const value = req.postDataJSON(); puts++
      assert.equal('op' in value, false)
      assert.ok(Object.keys(value).every(key => ['version', 'ingressDate', 'status', 'observation', 'edits', 'restoreSource'].includes(key)))
      assert.equal(value.version, rows[0].version)
      if (conflict) return json({ message: 'La OP cambió en otra ventana. Conserva tus cambios.' }, 409)
      if (value.restoreSource) { rows[0].values = { ...sourceValues }; rows[0].manualFields = [] }
      for (const field of value.edits?.fields || []) rows[0].values[field] = value.edits.values[field]
      rows[0].manualFields = [...new Set([...(rows[0].manualFields || []), ...(value.edits?.fields || [])])]
      Object.assign(rows[0], { ingressDate: value.ingressDate, status: value.status, observation: value.observation, version: rows[0].version + 1 })
      events.unshift({ id: `event-${puts}`, occurredAt: '2026-10-19T18:00:00Z', actor: 'Auxiliar ficticia', ...value, values: { ...rows[0].values }, changedFields: value.edits?.fields || [] })
      return json(rows[0])
    }
    unexpected.push(`${method} ${pathname}`); return json({ message: 'Unexpected synthetic route' }, 500)
  } catch (error) { unexpected.push(error.message); return json({ message: error.message }, 500) }
})
try {
  await page.goto(`${base}/commercial/reports/generation/trafico`)
  await page.waitForURL('**/commercial/reports/trafico')
  await page.getByRole('heading', { name: 'Tráfico', exact: true }).waitFor()
  await page.locator('.sidebar').getByRole('link', { name: 'Remisión y facturas', exact: true }).click()
  await page.getByRole('heading', { name: 'Remisión y facturas', exact: true }).waitFor()
  assert.match(await page.title(), /Remisión y facturas/)
  assert.equal(await page.locator('main').getByRole('link', { name: 'Tráfico', exact: true }).count(), 0)
  await page.locator('.sidebar').getByRole('link', { name: 'Tráfico', exact: true }).click()
  await page.getByRole('heading', { name: 'Tráfico', exact: true }).waitFor()
  assert.equal(await page.locator('.sidebar a.active').count(), 1)
  assert.equal(await page.locator('.sidebar a.active').innerText(), 'Tráfico')
  checks.push('sibling-submodules-renamed-rmfc-and-legacy-route-redirect')
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).waitFor()
  assert.ok((await page.locator('.trafico-table').innerText()).includes('4.000.000'))
  assert.equal(await page.getByRole('columnheader', { name: 'Plazo de entrega', exact: true }).count(), 0)
  assert.equal(await page.locator('.trafico-table thead th').count(), 12)
  for (const column of ['Nueva fecha acordada', 'Días en tránsito', 'Días acordados hábiles', 'Semáforo']) assert.equal(await page.getByRole('columnheader', { name: column, exact: true }).count(), 1)
  assert.equal(await page.locator('.trafico-table td[data-label="Días en tránsito"]').innerText(), '6')
  assert.equal(await page.locator('.trafico-table td[data-label="Días acordados hábiles"]').innerText(), '9')
  await page.locator('.trafico-table .trafico-signal').getByText('En curso', { exact: true }).waitFor()
  assert.equal(await page.locator('.trafico-timing').count(), 0)
  checks.push('four-independent-schedule-columns-and-old-plazo-stays-removed')
  for (const width of [320, 390, 1024, 1440]) {
    await page.setViewportSize({ width, height: 1000 })
    await page.waitForFunction(() => document.documentElement.scrollWidth <= innerWidth + 1)
    await page.waitForFunction(() => { const box = document.querySelector('.sidebar').getBoundingClientRect(); return innerWidth <= 820 ? box.right <= 0 : box.left >= -1 })
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), `No page overflow at ${width}`)
    await page.screenshot({ path: path.join(artifacts, `table-${width}.png`), fullPage: true })
  }
  assert.equal(await page.getByRole('button', { name: 'Editar seguimiento 00123' }).innerText(), '')
  const iconBox = await page.getByRole('button', { name: 'Editar seguimiento 00123' }).boundingBox()
  assert.equal(iconBox.width, 36); assert.equal(iconBox.height, 36)
  const board = page.locator('.trafico-board-scroll')
  await board.evaluate(el => { el.scrollLeft = el.scrollWidth })
  const frame = await board.boundingBox(), opBox = await page.locator('.trafico-table tbody td').first().boundingBox()
  const stickyIconBox = await page.getByRole('button', { name: 'Editar seguimiento 00123' }).boundingBox()
  assert.ok(opBox.x >= frame.x - 1)
  assert.ok(stickyIconBox.x + stickyIconBox.width <= frame.x + frame.width + 1)
  await page.screenshot({ path: path.join(artifacts, 'desktop-schedule-scroll.png'), fullPage: true })
  await board.evaluate(el => { el.scrollLeft = 0 })
  checks.push('responsive-table-and-number-formatting-and-compact-icon-only-action')
  const filterGroup = page.locator('.trafico-filters').getByLabel('Grupo de estados', { exact: true })
  const filterStatus = page.locator('.trafico-filters').getByLabel('Estado', { exact: true })
  assert.equal(await filterGroup.locator('option').count(), 5)
  assert.equal(await filterStatus.isDisabled(), true)
  await filterGroup.selectOption('preparacion')
  await filterStatus.selectOption('PDE PLANEACION')
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).waitFor()
  await filterGroup.selectOption('entrega')
  assert.equal(await filterStatus.inputValue(), '')
  await page.getByText('No hay OP que coincidan con estos filtros.').waitFor()
  await filterGroup.selectOption('')
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).waitFor()
  checks.push('four-group-server-filter-and-state-reset')
  assert.equal(await page.locator('.trafico-table td[data-label="Ejecutivo"]').innerText(), 'Ejecutiva ficticia')
  rows[0].values.executive = ''
  await page.reload()
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).waitFor()
  assert.equal(await page.locator('.trafico-table td[data-label="Ejecutivo"]').innerText(), '—')
  rows[0].values.executive = 'Ejecutiva ficticia'
  await page.reload()
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).waitFor()
  checks.push('executive-name-and-missing-name-without-incidence')
  await page.getByPlaceholder('Buscar en Tráfico').fill('sin coincidencia')
  await page.getByText('No hay OP que coincidan con estos filtros.').waitFor()
  await page.getByPlaceholder('Buscar en Tráfico').fill('00123')
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).click()
  let dialog = page.getByRole('dialog')
  await dialog.getByRole('button', { name: 'Guardar seguimiento', exact: true }).waitFor()
  await dialog.getByLabel('Fecha de entrega', { exact: true }).waitFor()
  assert.equal(await dialog.getByLabel('OP', { exact: true }).getAttribute('readonly'), '')
  for (const label of ['Cliente', 'Referencia', 'Código de producto', 'Ejecutivo comercial', 'Fecha de ingreso', 'Fecha de entrega', 'Nueva fecha acordada', 'Cantidad pedida', 'Valor unitario', 'Valor pedido', 'Observación']) assert.equal(await dialog.getByLabel(label, { exact: true }).isEditable(), true)
  assert.equal(await page.locator('.trafico-table td[data-label="Entrega"]').innerText(), '30/10/2026')
  assert.equal(await dialog.locator('.trafico-timing').count(), 0)
  assert.equal(await dialog.getByText('Plazo acordado', { exact: true }).count(), 0)
  await page.screenshot({ path: path.join(artifacts, 'detail-without-plazo.png'), fullPage: true })
  checks.push('delivery-date-preserved-and-term-removed-from-detail')
  await dialog.getByLabel('Observación', { exact: true }).fill('Cambio descartado')
  await dialog.getByText('Tienes cambios sin guardar.', { exact: true }).waitFor()
  await dialog.getByRole('button', { name: 'Cerrar panel lateral' }).click()
  assert.equal(puts, 0)
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).click()
  await dialog.getByLabel('Fecha de ingreso', { exact: true }).fill('2026-10-15')
  const selectedStatuses = []
  for (const group of statusGroups) {
    await dialog.getByLabel('Grupo de estados', { exact: true }).selectOption(group.id)
    const state = dialog.getByLabel('Estado actual', { exact: true })
    assert.equal(await state.inputValue(), '')
    assert.deepEqual(await state.locator('option').evaluateAll(options => options.map(option => option.value).filter(Boolean)), group.statuses)
    for (const status of group.statuses) {
      await state.selectOption(status); selectedStatuses.push(await state.inputValue())
    }
  }
  assert.equal(new Set(selectedStatuses).size, 14)
  await dialog.getByLabel('Grupo de estados', { exact: true }).selectOption('produccion')
  await dialog.getByLabel('Estado actual', { exact: true }).selectOption('PROGRAMADO PARA IMPRESIÓN')
  await page.screenshot({ path: path.join(artifacts, 'grouped-statuses.png'), fullPage: true })
  checks.push('all-fourteen-state-values-selectable-in-four-groups')
  await dialog.getByLabel('Observación', { exact: true }).fill('Nota ficticia conservada')
  await dialog.getByRole('button', { name: 'Guardar seguimiento', exact: true }).click()
  await page.getByText('Seguimiento guardado.', { exact: true }).waitFor()
  assert.equal(rows[0].observation, 'Nota ficticia conservada')
  await page.locator('.trafico-table').getByText('Nota ficticia conservada', { exact: true }).waitFor()
  checks.push('manual-save-cancel-and-exact-payload')
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).click()
  await dialog.getByRole('button', { name: 'Documentos y valores' }).click()
  assert.equal(await dialog.locator('input[type="date"], textarea, select').count(), 0)
  assert.equal(await dialog.getByRole('button', { name: 'Guardar seguimiento', exact: true }).count(), 0)
  await dialog.getByText('InfoProd · 25 registros', { exact: true }).waitFor()
  assert.equal(await dialog.locator('.trafico-source article').count(), 20)
  await dialog.getByRole('button', { name: 'Página siguiente' }).click()
  await dialog.getByText('Remisión RM25', { exact: false }).waitFor()
  assert.equal(await dialog.locator('.trafico-source article').count(), 5)
  await page.screenshot({ path: path.join(artifacts, 'documents.png'), fullPage: true })
  await dialog.getByRole('button', { name: 'Seguimiento', exact: true }).click()
  await dialog.getByText('Auxiliar ficticia', { exact: false }).waitFor()
  await dialog.locator('.trafico-history').getByText('Nota ficticia conservada', { exact: true }).waitFor()
  await dialog.getByLabel('Cliente', { exact: true }).fill('Cliente corregido ficticio')
  await dialog.getByLabel('Referencia', { exact: true }).fill('Referencia corregida ficticia')
  await dialog.getByLabel('Código de producto', { exact: true }).fill('P2')
  await dialog.getByLabel('Ejecutivo comercial', { exact: true }).fill('Asesor corregido ficticio')
  await dialog.getByLabel('Fecha de entrega', { exact: true }).fill('2026-11-12')
  await dialog.getByLabel('Nueva fecha acordada', { exact: true }).fill('2026-11-20')
  await dialog.getByLabel('Cantidad pedida', { exact: true }).fill('7')
  await dialog.getByLabel('Valor unitario', { exact: true }).fill('3')
  assert.equal(await dialog.getByLabel('Valor pedido', { exact: true }).inputValue(), '21')
  await dialog.getByLabel('Valor pedido', { exact: true }).fill('20')
  for (const width of [320, 390, 1024, 1440]) {
    await page.setViewportSize({ width, height: 1000 })
    await page.screenshot({ path: path.join(artifacts, `editor-${width}.png`), fullPage: true })
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1))
  }
  await dialog.getByRole('button', { name: 'Guardar seguimiento', exact: true }).click()
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).click()
  await dialog.getByRole('button', { name: 'Restaurar datos de origen', exact: true }).waitFor()
  assert.equal(await dialog.getByLabel('OP', { exact: true }).inputValue(), '00123')
  assert.equal(await dialog.getByLabel('Cliente', { exact: true }).inputValue(), 'Cliente corregido ficticio')
  assert.equal(await dialog.getByLabel('Valor pedido', { exact: true }).inputValue(), '20')
  assert.equal(await dialog.getByLabel('Nueva fecha acordada', { exact: true }).inputValue(), '2026-11-20')
  await dialog.locator('.trafico-history details').first().locator('summary').click()
  await dialog.locator('.trafico-history').getByText('Cliente corregido ficticio', { exact: true }).waitFor()
  await dialog.getByRole('button', { name: 'Restaurar datos de origen', exact: true }).click()
  assert.equal(await dialog.getByLabel('Cliente', { exact: true }).inputValue(), sourceValues.client)
  await dialog.getByRole('button', { name: 'Guardar seguimiento', exact: true }).click()
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).click()
  await dialog.getByLabel('Observación', { exact: true }).waitFor()
  checks.push('all-fields-editable-except-op-save-reopen-history-restore')
  conflict = true
  await dialog.getByLabel('Observación', { exact: true }).fill('Cambios que debo conservar')
  await dialog.getByRole('button', { name: 'Guardar seguimiento', exact: true }).click()
  await dialog.getByRole('alert').waitFor()
  assert.equal(await dialog.getByLabel('Observación', { exact: true }).inputValue(), 'Cambios que debo conservar')
  conflict = false
  await dialog.getByRole('button', { name: 'Cerrar panel lateral' }).click()
  checks.push('lazy-part-pagination-history-and-conflict-preservation')
  await page.getByRole('button', { name: 'Actualizar datos', exact: true }).click()
  dialog = page.getByRole('dialog')
  await dialog.getByRole('combobox', { name: /^Tipo de archivo/ }).waitFor()
  assert.deepEqual(await dialog.getByRole('combobox', { name: /^Tipo de archivo/ }).locator('option').evaluateAll(options => options.map(option => option.value)), ['infoprod', 'remisiones'])
  await dialog.getByLabel('Archivo Excel', { exact: true }).setInputFiles({ name: 'Fuente con otro nombre.xlsx', mimeType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', buffer: Buffer.from('Synthetic file') })
  await dialog.getByRole('button', { name: 'Preparar vista previa', exact: true }).click()
  await dialog.getByRole('button', { name: 'Confirmar e incorporar datos', exact: true }).waitFor()
  assert.equal(applications, 0)
  await page.screenshot({ path: path.join(artifacts, 'preview.png'), fullPage: true })
  await dialog.getByRole('button', { name: 'Confirmar e incorporar datos', exact: true }).click()
  await page.locator('.rw-success').filter({ hasText: 'Datos de Tráfico incorporados.' }).waitFor()
  assert.equal(applications, 1); assert.equal(rows[0].observation, 'Nota ficticia conservada')
  checks.push('preview-before-durable-application')
  const download = page.waitForEvent('download')
  await page.getByRole('button', { name: 'Descargar Tráfico', exact: true }).click()
  assert.equal((await download).suggestedFilename(), 'TRAFICO.xlsx')
  rows[0].status = 'POR CONFIRMAR'
  for (let index = 1; index < 23; index++) rows.push({ ...rows[0], id: `synthetic-${index}`, op: String(123 + index).padStart(5, '0'), observation: 'Nota sintética de seguimiento', values: { ...rows[0].values } })
  await page.getByPlaceholder('Buscar en Tráfico').fill('')
  await page.getByRole('button', { name: 'Actualizar consulta', exact: true }).click()
  const pagination = page.getByRole('navigation', { name: 'Páginas de Tráfico', exact: true })
  await pagination.getByText('10 filas por página', { exact: true }).waitFor()
  await page.getByRole('button', { name: 'Editar seguimiento 00124' }).waitFor()
  assert.equal(await page.locator('.trafico-table tbody tr').count(), 10)
  assert.match(await pagination.innerText(), /1–10 de 23/)
  assert.equal(await pagination.getByRole('button', { name: 'Página anterior' }).isDisabled(), true)
  assert.equal(await page.locator('.trafico-status-unconfirmed').first().innerText(), 'OK')
  await pagination.getByRole('button', { name: 'Página siguiente' }).click()
  await page.getByRole('button', { name: 'Editar seguimiento 00133' }).waitFor()
  assert.match(await pagination.innerText(), /11–20 de 23/)
  assert.equal(await page.locator('.trafico-table tbody tr').count(), 10)
  await pagination.getByRole('button', { name: 'Página siguiente' }).click()
  await page.getByRole('button', { name: 'Editar seguimiento 00143' }).waitFor()
  assert.equal(await page.locator('.trafico-table tbody tr').count(), 3)
  assert.match(await pagination.innerText(), /21–23 de 23/)
  assert.equal(await pagination.getByRole('button', { name: 'Página siguiente' }).isDisabled(), true)
  await filterGroup.selectOption('novedades')
  await filterStatus.selectOption({ label: 'OK' })
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).waitFor()
  assert.equal(await filterStatus.inputValue(), 'POR CONFIRMAR')
  assert.equal(await pagination.getByRole('spinbutton', { name: 'Ir a la página' }).inputValue(), '1')
  await page.getByRole('button', { name: 'Editar seguimiento 00123' }).click()
  await page.getByRole('dialog').getByLabel('Estado actual', { exact: true }).waitFor()
  assert.equal(await page.getByRole('dialog').getByLabel('Estado actual', { exact: true }).inputValue(), 'POR CONFIRMAR')
  assert.equal(await page.getByRole('dialog').getByLabel('Estado actual', { exact: true }).locator('option:checked').innerText(), 'OK')
  await page.getByRole('dialog').getByLabel('Observación', { exact: true }).fill('Nota sintética sin cambiar el estado')
  await page.getByRole('dialog').getByRole('button', { name: 'Guardar seguimiento', exact: true }).click()
  await page.getByText('Seguimiento guardado.', { exact: true }).waitFor()
  assert.equal(rows[0].status, 'POR CONFIRMAR')
  for (const width of [1440, 1024, 390, 320]) {
    await page.setViewportSize({ width, height: 1000 })
    await page.waitForFunction(() => document.documentElement.scrollWidth <= innerWidth + 1)
    await page.waitForFunction(() => { const box = document.querySelector('.sidebar').getBoundingClientRect(); return innerWidth <= 820 ? box.right <= 0 : box.left >= -1 })
    assert.equal(await page.locator('.trafico-table tbody tr').count(), 10)
    if (width <= 820) await page.getByRole('navigation', { name: 'Páginas de Tráfico al inicio', exact: true }).getByText('10 filas por página', { exact: true }).waitFor()
    await page.screenshot({ path: path.join(artifacts, `ten-rows-${width}.png`), fullPage: true })
    if (width > 820) {
      await board.evaluate(el => { el.scrollTop = el.scrollHeight; el.scrollLeft = el.scrollWidth })
      const box = await board.boundingBox(), header = await page.locator('.trafico-table thead th').first().boundingBox()
      assert.ok(header.y >= box.y - 1 && header.y < box.y + 2, 'Column headings stay visible when scrolling')
      await board.evaluate(el => { el.scrollTop = 0; el.scrollLeft = 0 })
    }
  }
  checks.push('ten-row-server-pagination-last-page-filter-reset-and-sticky-headings')
  checks.push('ok-label-in-table-filter-editor-keeps-unconfirmed-api-value-on-save')
  rows.splice(1)
  readOnly = true
  await page.reload()
  await page.getByRole('button', { name: 'Consultar OP 00123' }).waitFor()
  assert.equal(await page.getByRole('button', { name: 'Actualizar datos', exact: true }).count(), 0)
  assert.equal(await page.getByRole('button', { name: 'Descargar Tráfico', exact: true }).count(), 0)
  await page.getByRole('button', { name: 'Consultar OP 00123' }).click()
  await page.getByRole('dialog').getByLabel('Observación', { exact: true }).waitFor()
  assert.equal(await page.getByRole('dialog').getByLabel('Observación', { exact: true }).isDisabled(), true)
  assert.equal(await page.getByRole('dialog').getByLabel('Grupo de estados', { exact: true }).isDisabled(), true)
  assert.equal(await page.getByRole('dialog').getByRole('button', { name: 'Guardar seguimiento', exact: true }).count(), 0)
  for (const label of ['Cliente', 'Fecha de entrega', 'Nueva fecha acordada', 'Cantidad pedida', 'Valor pedido']) assert.equal(await page.getByRole('dialog').getByLabel(label, { exact: true }).isDisabled(), true)
  checks.push('download-and-read-only-permissions')
  assert.deepEqual(errors, []); assert.deepEqual(unexpected, [])
  const result = { status: 'passed', syntheticApiOnly: true, checks, widths: [320, 390, 1024, 1440], puts, applications, errors, unexpected }
  await fs.writeFile(path.join(artifacts, 'result.json'), JSON.stringify(result, null, 2)); console.log(JSON.stringify(result))
} catch (error) {
  await fs.writeFile(path.join(artifacts, 'failure.json'), JSON.stringify({ message: error.message, errors, unexpected, body: await page.locator('body').innerText() }, null, 2))
  await page.screenshot({ path: path.join(artifacts, 'failure.png'), fullPage: true }); throw error
} finally { await browser.close() }
