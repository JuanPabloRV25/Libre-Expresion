import { describe, expect, it } from 'vitest'
import { documentNumber, documentPairs, candidateHistory, displayNumber, displayOriginalCell, optionalNumber, pageOf, relevantSources, reportCells } from './presentation'
import type { RmfcHistoryEntry, RmfcRow, RmfcSourceRow } from './types'
describe('RMFC saved result presentation', () => {
  it('keeps each type and number aligned and provides the editable unverified second slot for legacy rows', () => {
    const row = { id: 'main', documentType: 'RM01', documentNumber: '0001' } as RmfcRow
    expect(documentPairs(row)).toEqual([{ rowId: 'main', documentType: 'RM01', documentNumber: '0001' }, { rowId: null, documentType: '', documentNumber: '' }])
    const documents = [{ rowId: 'main', documentType: 'RM01', documentNumber: '0001' }, { rowId: 'invoice', documentType: 'FE01', documentNumber: '9352' }]
    expect(documentPairs({ ...row, documents })).toEqual(documents)
  })
  it('keeps document identifiers ungrouped without coercing long numbers or losing zeroes', () => {
    expect(documentNumber('1.234.567')).toBe('1234567')
    expect(documentNumber('1,234,567')).toBe('1234567')
    expect(documentNumber('000.123')).toBe('000123')
    expect(documentNumber('000123456789012345678901')).toBe('000123456789012345678901')
    expect(documentNumber('RM-005')).toBe('RM-005')
  })
  it('groups quantities and amounts without currency and preserves original decimal digits and identifying text', () => {
    expect(displayNumber(4000000.25)).toBe('4.000.000,25')
    expect(displayNumber(1234.123456789012)).toBe('1.234,123456789012')
    expect(displayOriginalCell('MCNPARCI_O', '4000000.1234567890123')).toBe('4.000.000,1234567890123')
    expect(displayOriginalCell('MCNCANTID', '-12345.5000')).toBe('-12.345,5000')
    expect(displayOriginalCell('MCNNUMEDOC', '00012345')).toBe('00012345')
    expect(displayOriginalCell('MCNNUMEDOC', '1.234.567')).toBe('1234567')
    expect(displayOriginalCell('MCNVINCULA', '900123456')).toBe('900123456')
    expect(displayOriginalCell('MCNCANTID', '')).toBe('')
  })
  it('preserves all nine output columns and distinguishes a blank balance from zero or N/A', () => {
    const row = { date: '2026-10-14', client: 'Cliente ficticio', product: 'Caja de prueba', op: '', documentType: 'RM01', documentNumber: '00031', quantity: 0, partial: 125.5, balance: '' } as RmfcRow
    expect(reportCells(row)).toEqual(['14/10/2026', 'Cliente ficticio', 'Caja de prueba', 'Sin verificar', 'RM01', '00031', '0', '125,5', ''])
    expect(reportCells({ ...row, balance: '0' })[8]).toBe('0')
    expect(reportCells({ ...row, balance: 'N/A' })[8]).toBe('N/A')
    expect(optionalNumber('')).toBeNull()
    expect(optionalNumber('0')).toBe(0)
  })
  it('paginates result, incidents and history to five without losing the last records', () => {
    const values = Array.from({ length: 12 }, (_, n) => n)
    expect(pageOf(values, 1)).toEqual([0, 1, 2, 3, 4])
    expect(pageOf(values, 2)).toEqual([5, 6, 7, 8, 9])
    expect(pageOf(values, 3)).toEqual([10, 11])
  })
  it('only shows the source rows belonging to the opened finding', () => {
    const sources = [{ id: 'a' }, { id: 'b' }, { id: 'c' }] as RmfcSourceRow[]
    expect(relevantSources(sources, ['c', 'a']).map(value => value.id)).toEqual(['a', 'c'])
    expect(relevantSources(sources, [])).toEqual([])
  })
  it('shows explicit candidate IDs without choosing an OP or adding candidates by similarity', () => {
    const history = [{ id: 'a', op: '101', product: 'Caja', client: 'Cliente', reference: '', productCode: 'P1' }, { id: 'b', op: '102', product: 'Caja', client: 'Cliente', reference: '', productCode: 'P1' }] as RmfcHistoryEntry[]
    expect(candidateHistory(history, ['b']).map(value => value.id)).toEqual(['b'])
    expect(candidateHistory(history, [])).toEqual([])
    expect(candidateHistory(history, [], true, '101').map(value => value.id)).toEqual(['a'])
    expect(history.map(value => value.id)).toEqual(['a', 'b'])
  })
})
