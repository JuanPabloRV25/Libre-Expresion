import { describe, expect, it, vi } from 'vitest'
import { formatCanonicalNumber, formatNumber, numericConstraintMessage, numericInputCaret, parseNumberInput, reportNumericValidity } from './numberFormat'

describe('Colombian number presentation', () => {
  it('groups thousands without adding currency and retains declared display precision', () => {
    expect(formatNumber(4000000)).toBe('4.000.000')
    expect(formatNumber(-12345.67)).toBe('-12.345,67')
    expect(formatNumber(0)).toBe('0')
    expect(formatNumber(null)).toBe('')
    expect(formatNumber(undefined)).toBe('')
    expect(formatNumber(4000000.5, { minimumFractionDigits: 2, maximumFractionDigits: 2 })).toBe('4.000.000,50')
    expect(formatNumber(0.123456789012)).toBe('0,123456789012')
  })

  it('formats historical canonical strings exactly without coercing their precision', () => {
    expect(formatCanonicalNumber('900719925474099312345.123456789012')).toBe('900.719.925.474.099.312.345,123456789012')
    expect(formatCanonicalNumber('-4000000.50')).toBe('-4.000.000,50')
    expect(formatCanonicalNumber('OP-00400')).toBe('OP-00400')
    expect(formatCanonicalNumber('Sin determinar')).toBe('Sin determinar')
  })
})

describe('numeric input parsing', () => {
  it.each([
    ['4000000', 4000000, '4.000.000'], ['4.000.000,50', 4000000.5, '4.000.000,50'],
    ['4000000.50', 4000000.5, '4.000.000,50'], ['125.5', 125.5, '125,5'],
    ['125.500', 125500, '125.500'], ['-4.000,25', -4000.25, '-4.000,25'],
    ['0', 0, '0'], ['0,000000000001', 0.000000000001, '0,000000000001'],
  ])('parses %s to a numeric model and locale text', (raw, value, text) => {
    expect(parseNumberInput(raw)).toMatchObject({ status: 'valid', value, text })
  })

  it('distinguishes empty, incomplete, invalid and zero without silently replacing invalid text', () => {
    expect(parseNumberInput('')).toMatchObject({ status: 'empty', value: null })
    expect(parseNumberInput('0')).toMatchObject({ status: 'valid', value: 0 })
    expect(parseNumberInput('-')).toMatchObject({ status: 'partial', value: null, text: '-' })
    expect(parseNumberInput('4.000,')).toMatchObject({ status: 'partial', value: 4000, text: '4.000,' })
    for (const raw of ['abc', '4..000', '1,2,3', '4 000', 'Infinity', '12e3', '9007199254740993'])
      expect(parseNumberInput(raw)).toMatchObject({ status: 'invalid', value: null, text: raw })
  })

  it('rejects excess decimals and precision loss without rounding or truncating the editable text', () => {
    expect(parseNumberInput('4,001', { maxFractionDigits: 2 })).toMatchObject({ status: 'invalid', text: '4,001' })
    expect(parseNumberInput('0,123456789012')).toMatchObject({ status: 'valid', value: 0.123456789012 })
    expect(parseNumberInput('0,1234567890123')).toMatchObject({ status: 'invalid', text: '0,1234567890123' })
    expect(parseNumberInput('4000000,123456789012')).toMatchObject({ status: 'invalid', text: '4000000,123456789012' })
  })

  it('regroups native edits after deleting or inserting a digit inside the existing groups', () => {
    expect(parseNumberInput('4.00', { allowIncompleteGrouping: true })).toMatchObject({ status: 'valid', value: 400, text: '400' })
    expect(parseNumberInput('1.9.567', { allowIncompleteGrouping: true })).toMatchObject({ status: 'valid', value: 19567, text: '19.567' })
    expect(numericInputCaret('1.9.567', '19.567', 3)).toBe(2)
    expect(numericInputCaret('4000', '4.000', 4)).toBe(5)
    expect(numericInputCaret('125.5', '125,5', 5, true)).toBe(5)
  })
})

describe('numeric constraints and button guards', () => {
  it('checks required, inclusive bounds and decimal steps exactly', () => {
    expect(numericConstraintMessage(parseNumberInput(''), { required: true })).not.toBe('')
    expect(numericConstraintMessage(parseNumberInput(''), {})).toBe('')
    expect(numericConstraintMessage(parseNumberInput('-'), {})).not.toBe('')
    expect(numericConstraintMessage(parseNumberInput('0'), { min: 0, max: 10 })).toBe('')
    expect(numericConstraintMessage(parseNumberInput('-1'), { min: 0 })).not.toBe('')
    expect(numericConstraintMessage(parseNumberInput('11'), { max: 10 })).not.toBe('')
    expect(numericConstraintMessage(parseNumberInput('0,3'), { step: 0.1 })).toBe('')
    expect(numericConstraintMessage(parseNumberInput('4.000.000,50'), { step: '0.01' })).toBe('')
    expect(numericConstraintMessage(parseNumberInput('0,35'), { step: '0.1', min: '0.05' })).toBe('')
    expect(numericConstraintMessage(parseNumberInput('1,5'), { step: 1 })).not.toBe('')
    expect(numericConstraintMessage(parseNumberInput('0,123456789012'), { step: 'any' })).toBe('')
  })

  it('reports the first invalid numeric input and does not inspect unrelated fields', () => {
    const first = { reportValidity: vi.fn(() => true) }
    const second = { reportValidity: vi.fn(() => false) }
    const third = { reportValidity: vi.fn(() => true) }
    const querySelectorAll = vi.fn(() => [first, second, third])
    expect(reportNumericValidity({ querySelectorAll } as unknown as ParentNode)).toBe(false)
    expect(querySelectorAll).toHaveBeenCalledWith('input[data-numeric-input]')
    expect(first.reportValidity).toHaveBeenCalledOnce()
    expect(second.reportValidity).toHaveBeenCalledOnce()
    expect(third.reportValidity).not.toHaveBeenCalled()
    expect(reportNumericValidity()).toBe(true)
  })
})
