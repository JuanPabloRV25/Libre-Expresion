import assert from 'node:assert/strict'
import { mkdir } from 'node:fs/promises'
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_TEST_CHROME_CHANNEL || undefined })
const page = await browser.newPage({ viewport: { width: 1440, height: 1080 } })
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5197'
const id = '10000000-0000-0000-0000-000000000001', aux = '20000000-0000-0000-0000-000000000001'
const person = { id, name: 'Asesor Prueba' }, reviewer = { id: aux, name: 'Auxiliar Prueba' }
const errors = [], mutations = []
let readOnly = false
let order = { id, code: 'OP-2026-00001', revisionNumber: 1, version: 8, status: 'externalProduction', sourceOrderId: null,
  operationGroupId: id, commercialOwner: person, currentAssignee: reviewer, reviewOwner: reviewer, productionOwner: null,
  commercial: { customerOrderNumber: 'PED-TEST', quotationNumber: 'COT-TEST', clientName: 'Cliente original ficticio', productName: 'Caja', deliveryDate: '2026-11-05', quantity: 100, unitValue: 100, totalValue: 10000, workType: 'new', dieType: 'none', qualityCertificateMode: 'none', technicalSheetMode: 'none' },
  production: {}, materials: [], printLines: [], finishes: [], history: [], documents: [], relatedOrders: [],
  checklist: { quotationReady: true, purchaseOrder: 'notApplicable', design: 'notApplicable', complete: true },
  externalDelivery: { id, recipient: 'produccion@example.test', status: 'Sent', attempts: 1, createdAt: '2026-10-30T20:00:00Z', sentAt: '2026-10-30T20:01:00Z', lastError: null, canRetry: false },
  allowedActions: ['view', 'createRevision'], createdAt: '2026-10-29T12:00:00Z', updatedAt: '2026-10-30T20:01:00Z' }
const original = structuredClone(order)
page.on('pageerror', error => errors.push(error.message))
await page.route('**/api/**', async route => {
  const path = new URL(route.request().url()).pathname, method = route.request().method()
  const json = (body, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
  if (path === '/api/auth/me') return json({ id, documentNumber: 'TEST', firstName: 'Asesor', lastName: 'Prueba', email: 'asesor@example.test', roles: ['Asesor Comercial'], availableRoles: [{ id, name: 'Asesor Comercial' }], activeRoleIds: [id], permissions: ['commercial.production_orders.view', 'commercial.production_orders.edit_commercial', 'commercial.production_orders.submit_for_review'], isActive: true, mustChangePassword: false })
  if (path === '/api/auth/csrf') return json({ token: 'revision-test-csrf' })
  if (path.endsWith('/page')) return json({ items: [{ ...order, clientName: order.commercial.clientName, productName: 'Caja', quantity: 100, deliveryDate: order.commercial.deliveryDate, allowedActions: readOnly ? ['view'] : order.allowedActions }], page: 1, pageSize: 25, totalItems: 1, totalPages: 1 })
  if (path.endsWith('/versions') && method === 'POST') {
    const body = route.request().postDataJSON(); mutations.push({ path, body })
    assert.equal(route.request().headers()['x-xsrf-token'], 'revision-test-csrf'); assert.equal(body.version, 8)
    order = { ...order, revisionNumber: 2, version: 9, status: 'draft', currentAssignee: person, externalDelivery: null, allowedActions: ['view', 'editCommercial', 'submitForReview'] }
    return json(order)
  }
  if (path.endsWith('/commercial') && method === 'PUT') {
    const body = route.request().postDataJSON(); mutations.push({ path, body }); assert.equal(body.version, 9)
    order = { ...order, version: 10, commercial: { ...order.commercial, ...body } }; return json(order)
  }
  if (path.endsWith('/versions')) return json([{ revisionNumber: 1, approvedBy: 'Auxiliar Prueba', approvedAt: original.updatedAt, delivery: original.externalDelivery, files: [{ id: aux, name: '01_cotizacion_original.pdf', type: 'Cotización', size: 100 }] }])
  if (path.endsWith('/versions/1/pdf')) return route.fulfill({ contentType: 'application/pdf', headers: { 'Content-Disposition': 'attachment; filename="OP-2026-00001.pdf"' }, body: '%PDF-1.4\nSynthetic original V1\n%%EOF' })
  if (path === `/api/commercial/production-orders/${id}`) return json(order)
  return json([])
})
try {
  await page.goto(`${base}/commercial/production-orders`)
  await page.getByRole('button', { name: 'Crear nueva versión' }).click()
  await page.getByRole('heading', { name: 'Editar versión 2', exact: true }).waitFor()
  assert.equal(new URL(page.url()).pathname, `/commercial/production-orders/${id}/edit`)
  const client = page.getByLabel('Nombre del cliente', { exact: false })
  assert.equal(await client.inputValue(), 'Cliente original ficticio')
  await client.fill('Cliente editado ficticio')
  await page.getByRole('button', { name: 'Guardar borrador', exact: true }).click()
  await page.getByRole('heading', { name: 'OP-2026-00001', exact: true }).waitFor()
  assert.equal(mutations.length, 2)
  assert.equal(order.commercial.customerOrderNumber, 'PED-TEST')
  const history = page.getByRole('region', { name: 'Versiones de la OP' })
  await history.getByText('Versión 1', { exact: true }).waitFor()
  assert.equal(await history.getByRole('link', { name: 'PDF V1', exact: true }).getAttribute('href'), `/api/commercial/production-orders/${id}/versions/1/pdf`)
  assert.equal(await history.getByRole('link', { name: 'Excel V1', exact: true }).getAttribute('href'), `/api/commercial/production-orders/${id}/versions/1/excel`)
  await history.locator('summary').click()
  assert.equal(await history.getByRole('link', { name: '01_cotizacion_original.pdf' }).getAttribute('href'), `/api/commercial/production-orders/${id}/versions/1/documents/${aux}`)
  assert.equal(await page.getByRole('button', { name: 'Aprobar y enviar a Producción', exact: true }).count(), 0)
  assert.equal(await page.getByRole('button', { name: 'Crear nueva versión', exact: true }).count(), 0)
  const target = process.env.PORTAL_EXTERNAL_SCREENSHOTS
  if (target) await mkdir(target, { recursive: true })
  for (const width of [1440, 390, 320]) {
    await page.setViewportSize({ width, height: 900 })
    await page.waitForTimeout(350)
    assert.equal(await history.evaluate(el => el.scrollWidth <= el.clientWidth), true)
    if (target) await page.screenshot({ path: `${target}/versiones-${width}.png`, fullPage: true, animations: 'disabled' })
  }
  order = original; readOnly = true
  await page.goto(`${base}/commercial/production-orders`)
  await page.getByRole('link', { name: 'OP-2026-00001', exact: true }).waitFor()
  assert.equal(await page.getByRole('button', { name: 'Crear nueva versión' }).count(), 0)
  assert.deepEqual(errors, [])
  console.log(JSON.stringify({ passed: 5, scenarios: ['tabla crea V2 en la misma OP con CSRF', 'edición conserva datos y guarda con concurrencia', 'historial PDF Excel y originales V1', 'permisos y borrador sin envío directo', 'versiones sin desbordamiento a 1440 390 y 320 px'], pageErrors: errors }, null, 2))
} finally { await browser.close() }
