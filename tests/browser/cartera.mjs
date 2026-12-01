import assert from 'node:assert/strict'
import { writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'

const { chromium } = await import(process.env.PORTAL_PLAYWRIGHT_MODULE ?? 'playwright')
const browser = await chromium.launch({ headless: true, channel: process.env.PORTAL_TEST_CHROME_CHANNEL || undefined })
const checks = []
const failures = []
const advisorPanels = []
const navigation = []
const activityChecks = []
const base = process.env.PORTAL_TEST_FRONTEND_URL ?? 'http://127.0.0.1:5195'
const prefix = '/api/financial/cartera'
const permissions = ['view', 'import', 'export', 'advisors', 'communications', 'collections'].map(action => 'financial.cartera.' + action)
const advisor = { id: 'advisor-1', name: 'Asesor Activo', managerCode: '04', isActive: true, version: 'v1' }
const inactive = { id: 'advisor-2', name: 'Asesor Anterior', managerCode: '09', isActive: false, version: 'v2' }
const cut = { id: 'cut-1', cutDate: '2026-05-05', createdAt: '2026-05-05T12:00:00Z', sourceName: 'Manager.xlsx' }
const history = Array.from({ length: 52 }, (_, i) => ({ ...cut, id: 'saved-' + i, cutDate: '2026-05-06',
  sourceName: 'Corte ' + String(i + 1).padStart(2, '0') + '.xlsx' }))
const rows = Array.from({ length: 12 }, (_, i) => ({
  id: i + 1, sheet: 'Page 001', sourceRow: i + 2, number: '00' + (i + 1), nit: i > 10 ? '003' : '001',
  company: '101', documentClass: 'FV00',
  client: i > 10 ? 'Cliente Dos' : 'Cliente Uno', term: 30, start: '2026-04-01', due: '2026-05-01', age: i === 0 ? -10 : 30,
  documentType: 'FE01', installment: '0', managerCode: i === 1 ? '09' : '04',
  advisorId: i === 1 ? null : advisor.id, advisor: i === 1 ? null : advisor.name, advisorPending: i === 1,
  sourceBalance: 100, bands: [i === 0 ? 100 : 0, 0, i === 0 ? 0 : 100, 0, 0, 0, null], total: 100,
  overdue: i === 0 ? 0 : 100, overdueShare: i === 0 ? 0 : 1,
}))
const savedRows = rows.map(row => row.id === 2 ? { ...row, advisorId: advisor.id, advisor: advisor.name, advisorPending: false,
  adjustmentReason: 'Revisado' } : row)

async function scenario(width, role, grants, interactive) {
  const page = await browser.newPage({ viewport: { width, height: 890 } })
  page.on('pageerror', error => failures.push(error.message))
  let confirmed = !interactive
  const downloads = []
  const opened = []
  const mail = []
  const tracking = []
  if (process.env.PORTAL_TEST_STATIC_DIR) {
    const dist = process.env.PORTAL_TEST_STATIC_DIR
    await page.route(base + '/**', route => {
      const path = new URL(route.request().url()).pathname
      if (path.startsWith('/assets/') && !/^\/assets\/[a-z0-9_.-]+$/i.test(path)) return route.abort()
      return route.fulfill({ path: resolve(dist, path.startsWith('/assets/') ? path.slice(1) : 'index.html') })
    })
  }
  await page.route('**/api/**', async route => {
    const request = route.request()
    const url = new URL(request.url())
    const path = url.pathname
    const json = value => route.fulfill({ json: value })
    if (path === '/api/auth/me') return json({ id: 'user', documentNumber: '1', firstName: 'Prueba', lastName: 'UI',
      email: 'prueba@example.test', area: null, isActive: true, mustChangePassword: false, roles: [role],
      availableRoles: [{ id: 'role', name: role }], activeRoleIds: ['role'], permissions: grants })
    if (path === '/api/auth/csrf') return json({ token: 'cartera-token' })
    if (path === prefix + '/cuts') {
      const batch = Number(url.searchParams.get('page') ?? 1)
      const allCuts = confirmed ? [...history, cut] : history
      return json(allCuts.slice((batch - 1) * 50, batch * 50))
    }
    if (path === prefix + '/advisors') return json(url.searchParams.get('showDisabled') === 'true' ? [advisor, inactive] : [advisor])
    if (path === prefix + '/preview') {
      assert.equal(request.headers()['x-xsrf-token'], 'cartera-token')
      return json({ cutDate: cut.cutDate, fingerprint: 'preview-hash', rows })
    }
    if (path === prefix + '/confirm') {
      assert.equal(request.headers()['x-xsrf-token'], 'cartera-token')
      assert.match(request.postData() ?? '', /preview-hash/)
      assert.match(request.postData() ?? '', /"rowId":2/)
      confirmed = true
      return json(cut)
    }
    const openedCut = [...history, cut].find(item => path === prefix + '/cuts/' + item.id)
    if (openedCut) {
      opened.push(openedCut.id)
      return json({ cut: openedCut, rows: savedRows })
    }
    if (path === prefix + '/cuts/' + cut.id + '/excel') {
      downloads.push(url.searchParams)
      return route.fulfill({ body: 'fixture', contentType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet' })
    }
    if (path.endsWith('/metrics')) return json({ cut, amounts: { total: 1200, overdue: 1100, bands: [100, 0, 1100, 0, 0, 0, 0] },
      overdueDocuments: 11, sentCommunications: mail.length, clients: [{ key: '001', title: 'Cliente Uno', total: 1100, overdue: 1000 }],
      advisors: [{ key: advisor.id, title: advisor.name, total: 1200, overdue: 1100 }] })
    if (path.endsWith('/statuses')) return json(tracking.length ? [{ rowId: 2, status: tracking[0].status }] : [])
    if (path.endsWith('/rows/2/tracking')) {
      if (request.method() === 'PUT') {
        const command = request.postDataJSON()
        assert.equal(request.headers()['x-xsrf-token'], 'cartera-token')
        assert.equal(command.previousId, null)
        tracking.unshift({ id: 'tracking-id', status: command.status, note: command.note, recordedAt: cut.createdAt })
        return json(tracking[0])
      }
      return json(tracking)
    }
    if (path.endsWith('/communications/preview')) {
      const byAdvisor = url.searchParams.has('advisorId')
      return json({ requestId: byAdvisor ? 'advisor-mail' : 'customer-mail', target: byAdvisor ? advisor.name : 'Cliente Uno',
        subject: byAdvisor ? 'Cartera por asesor' : 'Estado de cuenta',
        body: byAdvisor ? 'Facturas con más de 30 días de mora.' : 'Te agradecemos gestionar el pago.',
        attachment: byAdvisor ? 'Cartera por asesor.xlsx' : 'Estado de cuenta.xlsx', amounts: { count: 4, total: 400 },
        savedRecipients: byAdvisor ? ['asesor@example.test', 'equipo@example.test'] : ['cliente@example.test', 'pagos@example.test'] })
    }
    if (path.endsWith('/communications/attachment')) {
      downloads.push(url.searchParams)
      return route.fulfill({ body: 'attachment', contentType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet' })
    }
    if (path.endsWith('/communications')) {
      if (request.method() !== 'POST') return json(mail)
      assert.equal(request.headers()['x-xsrf-token'], 'cartera-token')
      const requestData = request.postData() ?? ''
      const advisorMail = requestData.includes('advisor-mail')
      const copies = advisorMail ? ['admin@example.test'] : ['cobranza@example.test', 'contabilidad@example.test']
      const additionalTo = advisorMail ? ['equipo@example.test'] : ['pagos@example.test']
      assert.match(requestData, advisorMail ? /jefe@example\.test/ : /cliente@example\.test/)
      assert.ok(requestData.includes(JSON.stringify(copies)))
      assert.ok(requestData.includes(JSON.stringify(additionalTo)))
      assert.ok(!requestData.includes('quitar@example.test'))
      const record = { id: 'mail-' + mail.length, target: advisorMail ? advisor.name : 'Cliente Uno',
        subject: advisorMail ? 'Cartera por asesor' : 'Estado de cuenta', body: 'Adjuntamos el informe.',
        to: advisorMail ? 'asesor@example.test' : 'cliente@example.test', additionalTo,
        copy: (advisorMail ? ['jefe@example.test', ...copies] : copies).join(', '), status: 'Enviado', startedAt: cut.createdAt,
        attachments: [{ name: advisorMail ? 'Cartera por asesor.xlsx' : 'Estado de cuenta.xlsx' }] }
      mail.unshift(record)
      return json(record)
    }
    return json([])
  })
  await page.goto(base + '/financial/cartera')
  await page.getByRole('heading', { name: 'Cartera', exact: true }).waitFor()
  assert.equal(await page.getByText(/fase uno|fase 1|versión de prueba/iu).count(), 0)
  const listing = page.getByRole('region', { name: 'Cortes guardados', exact: true })
  await listing.getByRole('link', { name: /Corte 01\.xlsx/ }).waitFor()
  const initialRows = await listing.getByRole('link').count()
  assert.equal(initialRows, 10)
  assert.equal(await page.getByRole('table').count(), 0)
  assert.deepEqual(opened, [])
  if (interactive) {
    await page.getByRole('button', { name: 'Asesores', exact: true }).click()
    await page.getByText('Asesor Activo', { exact: true }).waitFor()
    assert.equal(await page.getByText('Asesor Anterior', { exact: true }).count(), 0)
    const toggle = page.getByLabel('Mostrar deshabilitados')
    await toggle.check()
    const activeGroup = page.getByRole('region', { name: 'Activos', exact: true })
    const disabledGroup = page.getByRole('region', { name: 'Deshabilitados', exact: true })
    const advisorsDialog = page.getByRole('dialog', { name: 'Asesores', exact: true })
    await activeGroup.getByText('Asesor Activo', { exact: true }).waitFor()
    await disabledGroup.getByText('Asesor Anterior', { exact: true }).waitFor()
    assert.equal(await activeGroup.getByText('Asesor Anterior', { exact: true }).count(), 0)
    assert.equal(await disabledGroup.getByText('Asesor Activo', { exact: true }).count(), 0)
    await activeGroup.getByRole('button', { name: 'Editar' }).waitFor()
    await disabledGroup.getByRole('button', { name: 'Editar' }).waitFor()
    const groups = await advisorsDialog.getByRole('heading', { level: 3 }).allTextContents()
    assert.deepEqual(groups, ['Activos', 'Deshabilitados'])
    await toggle.uncheck()
    await disabledGroup.waitFor({ state: 'hidden' })
    await page.getByRole('button', { name: 'Nuevo asesor', exact: true }).click()
    const active = page.getByRole('checkbox', { name: 'Activo', exact: true })
    const text = page.getByText('Activo', { exact: true })
    assert.ok(await active.isChecked())
    const checkboxBox = await active.boundingBox()
    const textBox = await text.boundingBox()
    const gap = checkboxBox.x - textBox.x - textBox.width
    const offset = Math.abs(checkboxBox.y + checkboxBox.height / 2 - textBox.y - textBox.height / 2)
    assert.ok(gap >= 3 && gap <= 14, `Separación entre Activo y la casilla: ${gap}`)
    assert.ok(offset <= 2)
    await text.click()
    assert.equal(await active.isChecked(), false)
    await active.press('Space')
    assert.ok(await active.isChecked())
    advisorPanels.push({ width, groups, checkboxAtRight: gap > 0, checkboxAligned: offset <= 2 })
    await page.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await page.getByRole('button', { name: 'Cerrar', exact: true }).click()
    await page.getByRole('button', { name: 'Nuevo corte', exact: true }).click()
    await page.getByLabel('Excel de Manager').setInputFiles({ name: 'Manager.xlsx', mimeType: 'application/octet-stream', buffer: Buffer.from('fixture') })
    await page.getByRole('button', { name: 'Vista previa', exact: true }).click()
    await page.getByRole('heading', { name: 'Vista previa · 05/05/2026' }).waitFor()
    await page.getByLabel('Por revisar').check()
    await page.getByRole('button', { name: '002', exact: true }).click()
    await page.getByLabel('Asignar asesor').selectOption(advisor.id)
    await page.getByLabel('Motivo').fill('Revisado')
    await page.getByRole('button', { name: 'Aplicar corrección', exact: true }).click()
    await page.getByRole('button', { name: 'Confirmar corte', exact: true }).click()
    const newCut = listing.getByRole('link', { name: /05\/05\/2026.*Manager\.xlsx/ })
    await newCut.waitFor()
    assert.equal(await page.getByRole('table').count(), 0)
    assert.deepEqual(opened, [])
    assert.match(page.url(), /\/financial\/cartera$/)
    await newCut.click()
    await page.getByRole('heading', { name: 'Informe de cartera', exact: true }).waitFor()
    await page.getByRole('heading', { name: '05/05/2026', exact: true }).waitFor()
    assert.deepEqual(opened, [cut.id])
    assert.equal(await listing.count(), 0)
    await page.getByRole('button', { name: 'Página siguiente' }).click()
    await page.getByRole('button', { name: '0012', exact: true }).waitFor()
    await page.getByLabel('Buscar').fill('Cliente Uno')
    await page.getByText('Cartera filtrada', { exact: true }).waitFor()
    await page.getByLabel('Edad desde').fill('30')
    assert.equal(await page.getByRole('button', { name: '001', exact: true }).count(), 0)
    await page.getByRole('button', { name: 'Resumen por asesor', exact: true }).click()
    await page.getByRole('columnheader', { name: '% del corte' }).waitFor()
    await page.getByRole('button', { name: 'Detalle', exact: true }).click()
    await page.getByRole('button', { name: '002', exact: true }).click()
    await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: 'Estado de cuenta', exact: true }).click()])
    assert.equal(downloads.at(-1).get('nit'), '001')
    await page.getByRole('button', { name: '002', exact: true }).click()
    await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: 'Detalle por asesor', exact: true }).click()])
    assert.equal(downloads.at(-1).get('advisorId'), advisor.id)
    await page.getByRole('button', { name: '002', exact: true }).click()
    const document = page.getByRole('dialog', { name: 'Documento 002', exact: true })
    await document.getByRole('combobox', { name: 'Estado', exact: true }).selectOption('Contactado')
    await document.getByLabel('Observación', { exact: true }).fill('Llamada registrada')
    await document.getByRole('button', { name: 'Guardar estado', exact: true }).click()
    await document.getByText('Llamada registrada', { exact: true }).waitFor()
    await document.getByRole('button', { name: 'Preparar correo', exact: true }).click()
    const composer = page.getByRole('dialog', { name: 'Preparar correo', exact: true })
    await composer.getByLabel('Buscar correo', { exact: true }).fill('cliente@')
    assert.equal(await composer.getByRole('button', { name: 'pagos@example.test', exact: true }).count(), 0)
    await composer.getByRole('button', { name: 'cliente@example.test', exact: true }).click()
    assert.equal(await composer.getByLabel('Para', { exact: true }).inputValue(), 'cliente@example.test')
    await composer.getByRole('button', { name: 'Agregar destinatario', exact: true }).click()
    await composer.getByLabel('Destinatario 2', { exact: true }).fill('temporal@example.test')
    await composer.getByRole('button', { name: 'Quitar destinatario 2', exact: true }).click()
    await composer.getByLabel('Buscar correo', { exact: true }).fill('pagos@')
    await composer.getByRole('button', { name: 'pagos@example.test', exact: true }).click()
    assert.equal(await composer.getByLabel('Destinatario 2', { exact: true }).inputValue(), 'pagos@example.test')
    assert.match(await composer.getByLabel('Mensaje', { exact: true }).inputValue(), /gestionar el pago/)
    await composer.getByRole('button', { name: 'Agregar copia', exact: true }).click()
    await composer.getByLabel('Copia 1', { exact: true }).fill('cobranza@example.test')
    await composer.getByRole('button', { name: 'Agregar copia', exact: true }).click()
    await composer.getByLabel('Copia 2', { exact: true }).fill('quitar@example.test')
    await composer.getByRole('button', { name: 'Quitar copia 2', exact: true }).click()
    await composer.getByRole('button', { name: 'Agregar copia', exact: true }).click()
    await composer.getByLabel('Copia 2', { exact: true }).fill('contabilidad@example.test')
    assert.equal(mail.length, 0)
    await composer.getByRole('button', { name: 'Enviar correo', exact: true }).click()
    await composer.getByText('Enviado', { exact: true }).waitFor()
    await composer.getByRole('button', { name: 'Cerrar', exact: true }).click()
    await page.getByText('Estado de cuenta · Enviado', { exact: true }).waitFor()
    await page.getByRole('button', { name: 'Resumen por asesor', exact: true }).click()
    await page.getByRole('button', { name: 'Preparar correo para Asesor Activo', exact: true }).click()
    await composer.getByLabel('Para', { exact: true }).fill('asesor@example.test')
    assert.equal(await composer.getByRole('button', { name: 'pagos@example.test', exact: true }).count(), 0)
    await composer.getByRole('button', { name: 'equipo@example.test', exact: true }).click()
    assert.equal(await composer.getByLabel('Destinatario 2', { exact: true }).inputValue(), 'equipo@example.test')
    await composer.getByLabel('Copia a Jefe Comercial', { exact: true }).fill('jefe@example.test')
    assert.equal(await composer.getByLabel('Copia 1', { exact: true }).count(), 0)
    assert.match(await composer.getByLabel('Mensaje', { exact: true }).inputValue(), /más de 30 días/)
    await composer.getByRole('button', { name: 'Agregar copia', exact: true }).click()
    await composer.getByLabel('Copia 1', { exact: true }).fill('admin@example.test')
    const attachedFile = page.waitForResponse(response => new URL(response.url()).pathname.endsWith('/communications/attachment'))
    await Promise.all([page.waitForEvent('download'), composer.getByRole('button', { name: 'Descargar adjunto', exact: true }).click(), attachedFile])
    assert.equal(downloads.at(-1).get('advisorId'), advisor.id)
    await composer.getByRole('button', { name: 'Enviar correo', exact: true }).click()
    await composer.getByText('Enviado', { exact: true }).waitFor()
    await composer.getByRole('button', { name: 'Cerrar', exact: true }).click()
    await page.getByText('Cartera por asesor · Enviado', { exact: true }).click()
    await page.getByText('jefe@example.test, admin@example.test', { exact: true }).waitFor()
    await page.getByText(/asesor@example\.test, equipo@example\.test/).waitFor()
    await page.getByRole('link', { name: 'Indicadores', exact: true }).click()
    await page.getByRole('heading', { name: 'Indicadores de cartera', exact: true }).waitFor()
    await page.getByRole('link', { name: /Documentos vencidos.*11/ }).waitFor()
    await page.getByRole('link', { name: /Comunicaciones enviadas.*2/ }).waitFor()
    await page.getByRole('link', { name: /Documentos vencidos.*11/ }).click()
    await page.getByRole('link', { name: 'Quitar filtro de indicador', exact: true }).waitFor()
    await page.getByRole('button', { name: '002', exact: true }).waitFor()
    assert.equal(await page.getByRole('button', { name: '001', exact: true }).count(), 0)
    activityChecks.push({ width, sent: mail.length, status: tracking[0].status, overdueDrilldown: true })
    await page.getByRole('link', { name: 'Volver a Cartera', exact: true }).click()
    await listing.getByRole('link', { name: /Corte 01\.xlsx/ }).waitFor()
    assert.equal(await page.getByRole('table').count(), 0)
  } else {
    assert.equal(await page.getByRole('button', { name: 'Asesores', exact: true }).count(), 0)
    assert.equal(await page.getByRole('button', { name: 'Nuevo corte', exact: true }).count(), 0)
    for (const index of [11, 21, 31, 41, 51]) {
      await listing.getByRole('button', { name: 'Siguiente', exact: true }).click()
      await listing.getByRole('link', { name: new RegExp(`Corte ${index}\\.xlsx`) }).waitFor()
    }
    assert.equal(await listing.getByRole('link').count(), 3)
    assert.deepEqual(opened, [])
    await page.goto(base + '/financial/cartera/' + cut.id)
    await page.getByRole('heading', { name: '05/05/2026', exact: true }).waitFor()
    assert.deepEqual(opened, [cut.id])
    assert.equal(await page.getByRole('button', { name: 'Descargar informe', exact: true }).count(), 0)
    assert.equal(await page.getByRole('button', { name: 'Comunicaciones', exact: true }).count(), 0)
    await page.getByRole('button', { name: '002', exact: true }).click()
    assert.equal(await page.getByRole('button', { name: 'Preparar correo', exact: true }).count(), 0)
    assert.equal(await page.getByRole('button', { name: 'Guardar estado', exact: true }).count(), 0)
  }
  navigation.push({ width, role, initialRows, openedIds: opened })
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth))
  checks.push({ width, role, scope: interactive ? 'upload/preview/edit/confirm/filter/summary/exports/advisors' : 'read-only' })
  await page.close()
}

try {
  await scenario(1366, 'Administrador', permissions, true)
  await scenario(390, 'Administrador', permissions, true)
  await scenario(390, 'Contable', [permissions[0]], false)
  assert.deepEqual(failures, [])
} finally {
  await browser.close()
  if (process.env.PORTAL_CARTERA_BROWSER_RESULT)
    await writeFile(process.env.PORTAL_CARTERA_BROWSER_RESULT, JSON.stringify({ status: checks.length === 3 && !failures.length ? 'passed' : 'failed', checks, failures, advisorPanels, navigation, activityChecks }))
}
