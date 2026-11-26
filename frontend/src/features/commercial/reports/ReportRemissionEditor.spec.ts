import { describe, expect, it } from 'vitest'
import { createSSRApp } from 'vue'
import { renderToString, type SSRContext } from 'vue/server-renderer'
import ReportRemissionEditor from './ReportRemissionEditor.vue'
import type { SalesReport } from './types'

describe('remission form contract', () => {
  it('requires exactly the ten monthly table fields without defaulting any amount or document', async () => {
    const context: SSRContext = {}
    await renderToString(createSSRApp(ReportRemissionEditor, { report: { id: 'report', version: 7 } as SalesReport }), context)
    const html = context.teleports?.body ?? ''
    const fields = [...html.matchAll(/<(?:input|textarea)\b[^>]*id="rw-remission-([^" ]+)"[^>]*>/g)]
    expect(fields.map(match => match[1])).toEqual(['op', 'factura', 'number', 'date', 'client', 'term', 'amount', 'detail', 'line', 'seller'])
    expect(fields).toHaveLength(10)
    for (const field of fields) expect(field[0]).toMatch(/\brequired(?:[\s=>])/)
    const amount = fields.find(match => match[1] === 'amount')![0]
    expect(amount).toMatch(/\bvalue(?:=""|(?=\s|>))/)
    expect(amount).not.toContain('readonly')
    expect(amount).not.toMatch(/\bmin=/)
    expect(fields.find(match => match[1] === 'factura')![0]).toContain('value=""')
    expect(html).toContain('form="rw-remission-form"')
  })
})
