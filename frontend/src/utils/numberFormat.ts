const locale = 'es-CO'

export interface NumberFormatOptions {
  maximumFractionDigits?: number
  minimumFractionDigits?: number
}

export function formatNumber(value: number | null | undefined, options: NumberFormatOptions = {}): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return ''
  const maximum = Math.min(20, Math.max(0, options.maximumFractionDigits ?? 12))
  return new Intl.NumberFormat(locale, {
    minimumFractionDigits: Math.min(maximum, Math.max(0, options.minimumFractionDigits ?? 0)),
    maximumFractionDigits: maximum,
  }).format(value)
}

/** Exact formatting for numeric strings from historical cells; never coerce identifiers or round their digits. */
export function formatCanonicalNumber(value: string): string {
  if (!/^-?\d+(?:\.\d+)?$/.test(value)) return value
  const [integer = '', fraction] = value.split('.')
  return integer.replace(/\B(?=(\d{3})+(?!\d))/g, '.') + (fraction === undefined ? '' : ',' + fraction)
}

export interface ParsedNumberInput {
  status: 'empty' | 'valid' | 'partial' | 'invalid'
  text: string
  value: number | null
  message: string
  decimalDot: boolean
}

export interface ParseNumberInputOptions {
  maxFractionDigits?: number
  /** Native edits can temporarily move an automatically inserted grouping dot. */
  allowIncompleteGrouping?: boolean
}

const plainNumber = (value: number) => value.toLocaleString('en-US', { useGrouping: false, maximumFractionDigits: 20 })
const normalizedDecimal = (value: string) => {
  const negative = value.startsWith('-')
  const [integer = '', fraction = ''] = (negative ? value.slice(1) : value).split('.')
  const whole = integer.replace(/^0+(?=\d)/, '') || '0'
  const decimals = fraction.replace(/0+$/, '')
  return `${negative && (whole !== '0' || decimals) ? '-' : ''}${whole}${decimals ? '.' + decimals : ''}`
}

export function parseNumberInput(raw: string, options: ParseNumberInputOptions = {}): ParsedNumberInput {
  const text = raw.trim()
  const invalid = (message = 'Escribe un número válido; usa punto para miles y coma para decimales.'): ParsedNumberInput =>
    ({ status: 'invalid', text: raw, value: null, message, decimalDot: false })
  if (text === '') return { status: 'empty', text: '', value: null, message: '', decimalDot: false }
  if (text === '-') return { status: 'partial', text, value: null, message: 'Completa el número.', decimalDot: false }
  if (!/^-?[\d.,]+$/.test(text) || (text.match(/,/g)?.length ?? 0) > 1) return invalid()
  const unsigned = text.startsWith('-') ? text.slice(1) : text
  const dots = unsigned.split('.')
  // A single non-grouping dot also accepts an unambiguous decimal pasted from
  // another application. A three-digit suffix remains the Colombian grouping.
  const decimalDot = !unsigned.includes(',') && dots.length === 2 &&
    (dots[0]!.length > 3 || !options.allowIncompleteGrouping && dots[1]!.length !== 3)
  const local = decimalDot ? text.replace('.', ',') : text
  const [integer = '', fraction] = local.split(',')
  const digits = integer.replace(/^-/, '')
  if (digits.includes('.') && !options.allowIncompleteGrouping && !/^\d{1,3}(?:\.\d{3})+$/.test(digits)) return invalid()
  if (!/^\d+(?:\.\d+)*$/.test(digits) || fraction !== undefined && !/^\d*$/.test(fraction)) return invalid()
  const maxFractionDigits = Math.min(20, Math.max(0, options.maxFractionDigits ?? 12))
  if ((fraction?.length ?? 0) > maxFractionDigits) return invalid(`Usa como máximo ${maxFractionDigits} decimales.`)
  const cleanInteger = integer.replaceAll('.', '')
  const formattedInteger = cleanInteger.replace(/\B(?=(\d{3})+(?!\d))/g, '.')
  const formatted = formattedInteger + (fraction === undefined ? '' : ',' + fraction)
  const canonical = cleanInteger + (fraction ? '.' + fraction : '')
  const value = Number(canonical)
  if (!Number.isFinite(value) || normalizedDecimal(canonical) !== normalizedDecimal(plainNumber(value)))
    return invalid('El número supera la precisión que se puede guardar. Reduce su tamaño o sus decimales.')
  if (fraction === '') return { status: 'partial', text: formatted, value, message: 'Completa los decimales o termina de editar el campo.', decimalDot }
  return { status: 'valid', text: formatted, value, message: '', decimalDot }
}

export function numericInputCaret(raw: string, formatted: string, position: number, decimalDot = false): number {
  if (raw === formatted) return position
  const meaningful = [...raw.slice(0, position)].filter(character => character !== '.' || decimalDot).length
  let count = 0, index = 0
  while (index < formatted.length && count < meaningful) {
    if (formatted[index] !== '.') count++
    index++
  }
  return index
}

export interface NumericConstraints {
  required?: boolean
  min?: number | string
  max?: number | string
  step?: number | string
}

function scaledInteger(value: string, digits: number): bigint {
  const [whole = '', fraction = ''] = value.split('.')
  const negative = whole.startsWith('-')
  const integer = BigInt(whole.replace('-', '') + fraction.padEnd(digits, '0'))
  return negative ? -integer : integer
}

export function numericConstraintMessage(parsed: ParsedNumberInput, constraints: NumericConstraints = {}): string {
  if (parsed.status === 'empty') return constraints.required ? 'Completa este campo.' : ''
  if (parsed.status !== 'valid' || parsed.value === null) return parsed.message
  const minimum = constraints.min === undefined || constraints.min === '' ? undefined : Number(constraints.min)
  const maximum = constraints.max === undefined || constraints.max === '' ? undefined : Number(constraints.max)
  if (minimum !== undefined && Number.isFinite(minimum) && parsed.value < minimum) return `El valor mínimo es ${formatNumber(minimum)}.`
  if (maximum !== undefined && Number.isFinite(maximum) && parsed.value > maximum) return `El valor máximo es ${formatNumber(maximum)}.`
  const step = constraints.step === undefined || constraints.step === 'any' ? undefined : Number(constraints.step)
  if (step !== undefined && Number.isFinite(step) && step > 0) {
    const values = [plainNumber(parsed.value), plainNumber(minimum !== undefined && Number.isFinite(minimum) ? minimum : 0), plainNumber(step)]
    const digits = Math.max(...values.map(value => value.split('.')[1]?.length ?? 0))
    const [value, base, increment] = values.map(value => scaledInteger(value, digits)) as [bigint, bigint, bigint]
    if (increment !== 0n && (value - base) % increment !== 0n) return `Usa incrementos de ${formatNumber(step)}.`
  }
  return ''
}

/** Used by buttons outside native form submission, before reading bound models. */
export function reportNumericValidity(container?: ParentNode | null): boolean {
  const scope = container ?? (typeof document === 'undefined' ? null : document)
  if (!scope) return true
  for (const input of scope.querySelectorAll<HTMLInputElement>('input[data-numeric-input]'))
    if (!input.reportValidity()) return false
  return true
}
