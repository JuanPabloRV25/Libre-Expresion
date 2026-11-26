<script setup lang="ts">
import { nextTick, onMounted, ref, useAttrs, watch } from 'vue'
import { formatNumber, numericConstraintMessage, numericInputCaret, parseNumberInput } from '../utils/numberFormat'

defineOptions({ inheritAttrs: false })
const props = withDefaults(defineProps<{
  modelValue?: number | null
  maxFractionDigits?: number
  min?: number | string
  max?: number | string
  step?: number | string
  required?: boolean
}>(), { maxFractionDigits: 12 })
const emit = defineEmits<{
  'update:modelValue': [value: number | null]
  input: [event: Event]
  validity: [valid: boolean]
}>()
const attrs = useAttrs()
const input = ref<HTMLInputElement | null>(null)
const text = ref(formatNumber(props.modelValue, { maximumFractionDigits: 20 }))
const message = ref('')
const ariaInvalid = () => message.value ? 'true' as const : attrs['aria-invalid'] as 'true' | 'false' | boolean | 'grammar' | 'spelling' | undefined
let emitted: { value: number | null } | undefined
const parsed = () => parseNumberInput(text.value, { maxFractionDigits: props.maxFractionDigits })
function validate() {
  message.value = typeof props.modelValue === 'number' && !Number.isFinite(props.modelValue) && text.value === ''
    ? 'Escribe un número válido.'
    : numericConstraintMessage(parsed(), { required: props.required, min: props.min, max: props.max, step: props.step })
  input.value?.setCustomValidity(message.value)
  emit('validity', message.value === '')
  return message.value === ''
}
function update(element: HTMLInputElement, event: Event, raw = element.value, caret = element.selectionStart ?? raw.length) {
  const previous = text.value
  const native = event as InputEvent
  const replacement = native.inputType === 'insertFromPaste' || native.inputType === 'insertReplacementText' || (native.data?.length ?? 0) > 1
  const value = parseNumberInput(raw, {
    maxFractionDigits: props.maxFractionDigits,
    allowIncompleteGrouping: previous.includes('.') && !replacement,
  })
  text.value = value.text
  element.value = value.text
  const nextCaret = value.status === 'invalid' ? caret : numericInputCaret(raw, value.text, caret, value.decimalDot)
  element.setSelectionRange(nextCaret, nextCaret)
  if (value.status === 'valid' || value.status === 'empty') {
    emitted = { value: value.value }
    emit('update:modelValue', value.value)
  }
  validate()
  emit('input', event)
}
function onInput(event: Event) { update(event.target as HTMLInputElement, event) }
function onBeforeInput(event: InputEvent) {
  const element = event.target as HTMLInputElement
  // Grouping is inserted automatically. A typed dot must never turn the
  // Colombian thousands separator into a decimal comma mid-entry.
  if (event.inputType === 'insertText' && event.data === '.') { event.preventDefault(); return }
  const start = element.selectionStart ?? 0
  if (element.selectionEnd !== start) return
  // Delete the adjacent digit as well as a generated separator, so backspace
  // and Delete cannot become trapped on a grouping dot that gets reinserted.
  if (event.inputType === 'deleteContentBackward' && start > 1 && element.value[start - 1] === '.') {
    event.preventDefault()
    update(element, event, element.value.slice(0, start - 2) + element.value.slice(start), start - 2)
  } else if (event.inputType === 'deleteContentForward' && element.value[start] === '.') {
    event.preventDefault()
    update(element, event, element.value.slice(0, start) + element.value.slice(start + 2), start)
  }
}
function onBlur(event: FocusEvent) {
  const element = event.target as HTMLInputElement
  const value = parsed()
  if (value.status === 'valid' || value.status === 'partial' && value.value !== null) {
    text.value = formatNumber(value.value, { maximumFractionDigits: 20 })
    element.value = text.value
    emitted = { value: value.value }
    emit('update:modelValue', value.value)
  }
  validate()
}
watch(() => props.modelValue, value => {
  if (emitted && Object.is(value, emitted.value)) { emitted = undefined; return }
  emitted = undefined
  text.value = formatNumber(value, { maximumFractionDigits: 20 })
  void nextTick(validate)
})
watch(() => [props.maxFractionDigits, props.min, props.max, props.step, props.required], () => { void nextTick(validate) })
onMounted(validate)
defineExpose({
  reportValidity: () => { validate(); return input.value?.reportValidity() ?? message.value === '' },
  checkValidity: () => { validate(); return input.value?.checkValidity() ?? message.value === '' },
  focus: () => input.value?.focus(),
  select: () => input.value?.select(),
})
</script>

<template>
  <input ref="input" v-bind="attrs" :value="text" type="text" inputmode="decimal" data-numeric-input
    :min="min" :max="max" :step="step" :required="required" :aria-invalid="ariaInvalid()"
    @beforeinput="onBeforeInput" @input="onInput" @blur="onBlur" />
</template>
