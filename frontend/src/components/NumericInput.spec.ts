import { describe, expect, it } from 'vitest'
import { createSSRApp } from 'vue'
import { renderToString } from 'vue/server-renderer'
import NumericInput from './NumericInput.vue'

describe('NumericInput presentation and native contract', () => {
  it('forwards native labels, requirements, editing attributes and constraints to the actual input', async () => {
    const html = await renderToString(createSSRApp(NumericInput, {
      modelValue: 4000000, id: 'amount', required: true, readonly: true, min: 0, max: 9000000, step: '0.01',
      maxlength: 30, 'aria-label': 'Importe', 'aria-describedby': 'amount-help',
    }))
    expect(html).toContain('type="text"')
    expect(html).toContain('inputmode="decimal"')
    expect(html).toContain('value="4.000.000"')
    for (const attribute of ['id="amount"', 'required', 'readonly', 'min="0"', 'max="9000000"', 'step="0.01"', 'maxlength="30"', 'aria-label="Importe"', 'aria-describedby="amount-help"', 'data-numeric-input'])
      expect(html).toContain(attribute)
  })

  it('keeps zero distinct from blank and renders negative decimal amounts without currency', async () => {
    const zero = await renderToString(createSSRApp(NumericInput, { modelValue: 0 }))
    const blank = await renderToString(createSSRApp(NumericInput, { modelValue: null }))
    const negative = await renderToString(createSSRApp(NumericInput, { modelValue: -1234567.5 }))
    expect(zero).toContain('value="0"')
    expect(blank).toMatch(/\bvalue(?:=""|(?=\s|>))/)
    expect(negative).toContain('value="-1.234.567,5"')
    expect(negative).not.toContain('$')
  })

  it('retains disabled state and caller-provided validation accessibility', async () => {
    const html = await renderToString(createSSRApp(NumericInput, {
      modelValue: 4000000.5, disabled: true, 'aria-invalid': true, 'aria-label': 'Cantidad',
    }))
    expect(html).toContain('disabled')
    expect(html).toContain('aria-invalid="true"')
    expect(html).toContain('value="4.000.000,5"')
  })
})