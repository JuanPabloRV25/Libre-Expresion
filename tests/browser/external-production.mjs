import assert from 'node:assert/strict'
import { mkdir } from 'node:fs/promises'
const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_TEST_CHROME_CHANNEL || undefined })
const page = await browser.newPage({ viewport: { width: 1440, height: 1080 } })
await page.addInitScript(() => Object.defineProperty(globalThis.crypto, 'randomUUID', { value: undefined }))
const errors = [], results = []
page.on('pageerror', error => errors.push(error.message))
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5193'
const id = '10000000-0000-0000-0000-000000000001'
const draft = () => ({ id, code: 'OP-2026-00001', status: 'pendingCommercialReview', version: 2, sourceOrderId: null,
  operationGroupId: id, commercialOwner: { id, name: 'Agente Prueba' }, currentAssignee: { id, name: 'Auxiliar Prueba' },
  reviewOwner: { id, name: 'Auxiliar Prueba' }, productionOwner: null,
  commercial: { customerOrderNumber: null, quotationNumber: 'TEST', clientName: 'Cliente ficticio', productName: 'Caja',
    deliveryDate: '2026-10-15', quantity: 100, unitValue: 100, totalValue: 10000, workType: 'new', dieType: 'none',
    qualityCertificateMode: 'none', technicalSheetMode: 'none' }, production: {}, materials: [], printLines: [], finishes: [],
  history: [], documents: [], relatedOrders: [], externalDelivery: null,
  checklist: { quotationReady: true, purchaseOrder: 'notApplicable', design: 'notApplicable', complete: true },
  allowedActions: ['view', 'approveReview', 'returnForCorrection'], createdAt: '2026-10-05T12:00:00Z', updatedAt: '2026-10-05T12:00:00Z' })
let order = draft(), posts = [], mode = 'success', release, missing = [], enabled = true, loadFailure = false
const preview = () => ({ code: order.code, version: order.version, customerOrderNumber: order.commercial.customerOrderNumber,
  subject: 'Orden de producción', files: [{ name: 'OP-2026-00001.pdf', type: 'Orden de producción completa', size: 62000 },
    { name: 'OP-2026-00001.xlsx', type: 'Orden de producción completa · Excel', size: 24000 },
    { name: '01_cotización.pdf', type: 'Cotización', size: 46000 }], notApplicable: ['Orden de compra: No aplica', 'Diseño / arte: No requerido'],
  totalBytes: 132000, maximumBytes: 15728640, emailEnabled: enabled, missing, delivery: order.externalDelivery })
await page.route('**/api/**', async route => {
  const path = new URL(route.request().url()).pathname
  const json = (body, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
  if (path === '/api/auth/me') return json({ id, documentNumber: 'TEST', firstName: 'Auxiliar', lastName: 'Prueba', email: 'aux@example.test',
    area: null, roles: ['Auxiliar Comercial'], availableRoles: [{ id, name: 'Auxiliar Comercial' }], activeRoleIds: [id],
    permissions: ['commercial.production_orders.view', 'commercial.production_orders.review', 'commercial.production_orders.submit'], isActive: true, mustChangePassword: false })
  if (path === '/api/auth/csrf') return json({ token: 'external-test-csrf' })
  if (path.endsWith('/pdf')) return route.fulfill({ status: 200, contentType: 'application/pdf', headers: { 'Content-Disposition': 'attachment; filename="OP-2026-00001.pdf"' }, body: '%PDF-1.4\nSynthetic download fixture\n%%EOF' })
  if (path.endsWith('/excel')) return route.fulfill({ status: 200, contentType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', headers: { 'Content-Disposition': 'attachment; filename="OP-2026-00001.xlsx"' }, body: 'Synthetic Excel download fixture' })
  if (path.endsWith('/external-delivery/preview')) return loadFailure ? json({ message: 'Consulta temporalmente no disponible' }, 503) : json(preview())
  if (path.endsWith('/submit') || path.endsWith('/external-delivery/retry')) {
    const body = route.request().postDataJSON(); posts.push(body)
    assert.equal(route.request().headers()['x-xsrf-token'], 'external-test-csrf')
    assert.match(body.requestKey, /^[0-9a-f-]{36}$/i)
    if (mode === 'failure') return json({ message: 'Error controlado al registrar el envío.' }, 503)
    if (mode === 'delay') await new Promise(resolve => { release = resolve })
    order = { ...order, status: 'externalDeliveryPending', version: order.version + 1, allowedActions: ['view'],
      commercial: { ...order.commercial, customerOrderNumber: body.customerOrderNumber },
      externalDelivery: { id, recipient: body.supplierEmails.join(', '), recipients: body.supplierEmails, status: 'Pending', attempts: 0, createdAt: order.createdAt, sentAt: null, lastError: null, canRetry: false } }
    return json(order)
  }
  if (path === `/api/commercial/production-orders/${id}`) return json(order)
  return json([])
})
const visit = async () => { await page.goto(`${base}/commercial/production-orders/${id}`); await page.getByRole('heading', { name: 'OP-2026-00001', exact: true }).waitFor() }
const open = () => page.getByRole('button', { name: 'Aprobar y enviar a Producción', exact: true }).click()
const dialog = () => page.getByRole('dialog')
const confirm = () => dialog().getByRole('button', { name: 'Aprobar y enviar correo', exact: true })
const fill = async () => { await dialog().getByLabel('Correo del proveedor externo').fill('proveedor@example.test'); await dialog().getByLabel('Número de pedido').fill('PED-TEST') }
const screenshot = async name => { if (process.env.PORTAL_EXTERNAL_SCREENSHOTS) { await mkdir(process.env.PORTAL_EXTERNAL_SCREENSHOTS, { recursive: true }); await page.screenshot({ path: `${process.env.PORTAL_EXTERNAL_SCREENSHOTS}/${name}.png` }) } }
try {
  await visit()
  const mainDownload = page.waitForEvent('download'); await page.getByRole('link', { name: 'Descargar PDF', exact: true }).click()
  assert.equal((await mainDownload).suggestedFilename(), 'OP-2026-00001.pdf'); assert.equal(posts.length, 0)
  await open(); await dialog().getByText('01_cotización.pdf').waitFor()
  await dialog().getByText('OP-2026-00001.xlsx', { exact: true }).waitFor()
  await dialog().getByText('Orden de producción completa · Excel', { exact: true }).waitFor()
  await dialog().getByText('3 archivos', { exact: false }).waitFor()
  await dialog().getByText('en PDF y Excel con los datos aprobados', { exact: false }).waitFor()
  const modalDownload = page.waitForEvent('download'); await dialog().getByRole('link', { name: 'Descargar orden en PDF', exact: true }).click()
  assert.equal((await modalDownload).suggestedFilename(), 'OP-2026-00001.pdf'); assert.equal(posts.length, 0)
  const excelDownload = page.waitForEvent('download'); await dialog().getByRole('link', { name: 'Descargar orden en Excel', exact: true }).click()
  assert.equal((await excelDownload).suggestedFilename(), 'OP-2026-00001.xlsx'); assert.equal(posts.length, 0)
  assert.equal(await dialog().isVisible(), true); results.push('PDF desde ambos botones y Excel desde modal sin aprobar, enviar ni cerrar formulario')
  assert.equal(await confirm().isDisabled(), true)
  await dialog().getByText('Orden de compra: No aplica', { exact: true }).waitFor()
  await fill()
  await dialog().getByRole('button', { name: 'Agregar correo', exact: true }).click()
  assert.equal(await dialog().getByLabel('Correo adicional 2').evaluate(el => el === document.activeElement), true)
  await dialog().getByLabel('Correo adicional 2').fill('PROVEEDOR@example.test')
  await dialog().getByText('Hay correos repetidos.', { exact: false }).waitFor()
  assert.equal(await confirm().isDisabled(), true)
  await dialog().getByLabel('Correo adicional 2').fill('copia@example.test')
  await dialog().getByRole('button', { name: 'Agregar correo', exact: true }).click()
  assert.equal(await dialog().getByLabel('Correo adicional 3').inputValue(), '')
  await confirm().click(); assert.equal(posts.length, 0)
  await dialog().getByLabel('Correo adicional 3').fill('invalido')
  await confirm().click(); assert.equal(posts.length, 0)
  await dialog().getByLabel('Correo adicional 3').fill('tercero@example.test')
  await dialog().getByRole('button', { name: 'Agregar correo', exact: true }).click()
  await dialog().getByLabel('Correo adicional 4').fill('quitar@example.test')
  await dialog().getByRole('button', { name: 'Quitar correo 4', exact: true }).click()
  assert.equal(await dialog().locator('input[type=email]').count(), 3)
  await screenshot('modal-desktop')
  results.push('destinatarios dinámicos con foco, quitar, correos vacíos/inválidos/repetidos bloqueados')
  await page.keyboard.press('Escape'); await dialog().waitFor({ state: 'hidden' })
  assert.equal(posts.length, 0); assert.equal(await page.getByRole('button', { name: 'Aprobar y enviar a Producción', exact: true }).evaluate(el => el === document.activeElement), true)
  results.push('modal con pedido obligatorio, destinatario, lista completa y cancelar sin escrituras')

  loadFailure = true; await open(); await dialog().getByText('Consulta temporalmente no disponible').waitFor()
  loadFailure = false; await dialog().getByRole('button', { name: 'Reintentar consulta' }).click(); await dialog().getByText('01_cotización.pdf').waitFor()
  await dialog().getByRole('button', { name: 'Cancelar', exact: true }).click()
  enabled = false; await open(); await dialog().getByText('El servicio de correo no está disponible. La OP se conserva sin aprobar ni enviar.').waitFor(); assert.equal(await confirm().isDisabled(), true)
  await dialog().getByRole('button', { name: 'Cancelar', exact: true }).click()
  enabled = true; missing = ['Falta cotización.']; await open(); await dialog().getByText('Falta cotización.').waitFor(); assert.equal(await confirm().isDisabled(), true)
  await dialog().getByRole('button', { name: 'Cancelar', exact: true }).click(); missing = []
  results.push('consulta recuperable y bloqueo por correo deshabilitado o paquete incompleto')

  await open(); await fill()
  await dialog().getByRole('button', { name: 'Agregar correo', exact: true }).click()
  await dialog().getByLabel('Correo adicional 2').fill('copia@example.test')
  mode = 'failure'; await confirm().click(); await dialog().getByText('Error controlado al registrar el envío.').waitFor()
  assert.equal(await dialog().getByLabel('Correo del proveedor externo').inputValue(), 'proveedor@example.test')
  assert.equal(await dialog().getByLabel('Correo adicional 2').inputValue(), 'copia@example.test')
  mode = 'delay'; await confirm().click(); await dialog().getByRole('button', { name: 'Registrando envío…' }).waitFor()
  await page.keyboard.press('Escape'); assert.equal(await dialog().isVisible(), true)
  assert.equal(await dialog().getByRole('button', { name: 'Cancelar', exact: true }).isDisabled(), true)
  for (let attempt = 0; !release && attempt < 100; attempt++) await new Promise(resolve => setTimeout(resolve, 10))
  assert.deepEqual(posts[0].supplierEmails, ['proveedor@example.test', 'copia@example.test'])
  assert.equal(posts.length, 2); assert.equal(posts[0].requestKey, posts[1].requestKey); assert.ok(release); release()
  await dialog().waitFor({ state: 'hidden' }); await page.getByText('proveedor@example.test', { exact: false }).first().waitFor()
  assert.equal(await page.getByRole('button', { name: 'Recibir orden', exact: true }).count(), 0)
  results.push('error conserva formulario y clave; envío bloquea doble clic y no permite recibir internamente')

  order = { ...order, externalDelivery: { ...order.externalDelivery, status: 'Uncertain', canRetry: true, lastError: 'Verifica antes de reintentar' } }
  await visit(); await page.getByRole('button', { name: 'Revisar y reintentar' }).click()
  await dialog().getByLabel('Verifiqué el envío anterior con el proveedor.', { exact: false }).waitFor()
  assert.equal(await dialog().getByLabel('Correo adicional 2').inputValue(), 'copia@example.test')
  const retry = dialog().getByRole('button', { name: 'Reintentar correo', exact: true })
  assert.equal(await retry.isDisabled(), true); assert.equal(await dialog().getByLabel('Número de pedido').isDisabled(), true)
  await dialog().getByRole('checkbox').check(); assert.equal(await retry.isEnabled(), true)
  await dialog().getByRole('button', { name: 'Cancelar', exact: true }).click()
  assert.equal(posts.length, 2); results.push('resultado incierto exige verificación expresa para reintentar')

  order = draft(); await visit()
  for (const width of [390, 320]) {
    await page.setViewportSize({ width, height: 844 }); await open(); await dialog().getByText('01_cotización.pdf').waitFor(); await fill()
    for (const email of ['copia@example.test', 'tercero@example.test', 'cuarto@example.test']) {
      await dialog().getByRole('button', { name: 'Agregar correo', exact: true }).click()
      await dialog().locator('input[type=email]').last().fill(email)
    }
    const bounds = await dialog().boundingBox(); assert.ok(bounds && bounds.x >= 0 && bounds.x + bounds.width <= width)
    assert.equal(await dialog().evaluate(el => el.scrollWidth <= el.clientWidth), true)
    await screenshot(`modal-${width}`)
    await dialog().getByRole('button', { name: 'Cancelar', exact: true }).click()
  }
  results.push('modal legible en móvil de 390 y 320 px sin desbordamiento horizontal')
  assert.deepEqual(errors, [])
  console.log(JSON.stringify({ browser: 'Chrome', passed: results.length, scenarios: results, pageErrors: errors }, null, 2))
} finally { await browser.close() }
