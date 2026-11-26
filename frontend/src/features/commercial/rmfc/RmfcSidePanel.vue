<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref, useId } from 'vue'
import { X } from '@lucide/vue'

const props = withDefaults(defineProps<{
  title: string
  description?: string
  busy?: boolean
  wide?: boolean
}>(), { description: undefined, busy: false, wide: false })

const emit = defineEmits<{ close: [] }>()
const panel = ref<HTMLDialogElement | null>(null)
const titleId = useId()
const descriptionId = useId()
let trigger: HTMLElement | null = null
let restoreScroll: (() => void) | undefined
const backdropPressed = ref(false)

function requestClose() {
  if (!props.busy) emit('close')
}

function isBackdrop(event: MouseEvent | PointerEvent) {
  if (event.target !== panel.value || !panel.value) return false
  const bounds = panel.value.getBoundingClientRect()
  return event.clientX < bounds.left || event.clientX > bounds.right
    || event.clientY < bounds.top || event.clientY > bounds.bottom
}

function onBackdropClick(event: MouseEvent) {
  if (backdropPressed.value && isBackdrop(event)) requestClose()
  backdropPressed.value = false
}

function trapFocus(event: KeyboardEvent) {
  if (event.key !== 'Tab' || event.altKey || event.ctrlKey || event.metaKey || !panel.value) return
  const controls = Array.from(panel.value.querySelectorAll<HTMLElement>(
    'a[href], area[href], button, input, select, textarea, summary, iframe, object, embed, audio[controls], video[controls], [contenteditable], [tabindex]',
  )).filter((element) => {
    if (element.tabIndex < 0 || element.matches(':disabled') || element.closest('[hidden], [inert]')) return false
    const style = window.getComputedStyle(element)
    return element.getClientRects().length > 0 && style.visibility !== 'hidden' && style.visibility !== 'collapse'
  })
  const first = controls[0]
  const last = controls[controls.length - 1]
  const active = document.activeElement

  if (!first || !last) {
    event.preventDefault()
    panel.value.focus({ preventScroll: true })
  } else if (!controls.some((element) => element === active)) {
    event.preventDefault()
    const destination = event.shiftKey ? last : first
    destination.focus()
  } else if (event.shiftKey && active === first) {
    event.preventDefault()
    last.focus()
  } else if (!event.shiftKey && active === last) {
    event.preventDefault()
    first.focus()
  }
}

onMounted(() => {
  trigger = document.activeElement instanceof HTMLElement ? document.activeElement : null
  const body = document.body
  const root = document.documentElement
  const bodyOverflow = body.style.overflow
  const rootOverflow = root.style.overflow
  const bodyPadding = body.style.paddingRight
  const scrollbarWidth = Math.max(0, window.innerWidth - root.clientWidth)

  if (scrollbarWidth) {
    body.style.paddingRight = `${Number.parseFloat(window.getComputedStyle(body).paddingRight) + scrollbarWidth}px`
  }
  body.style.overflow = 'hidden'
  root.style.overflow = 'hidden'
  restoreScroll = () => {
    body.style.overflow = bodyOverflow
    root.style.overflow = rootOverflow
    body.style.paddingRight = bodyPadding
  }
  panel.value?.showModal()
})

onBeforeUnmount(() => {
  panel.value?.close()
  restoreScroll?.()
  if (trigger?.isConnected) trigger.focus({ preventScroll: true })
})
</script>

<template>
  <Teleport to="body">
    <dialog
      ref="panel"
      class="rmfc-shell rmfc-side-panel"
      :class="{ 'rmfc-side-panel-wide': wide }"
      :aria-labelledby="titleId"
      :aria-describedby="description ? descriptionId : undefined"
      :aria-busy="busy"
      aria-modal="true"
      tabindex="-1"
      @cancel.prevent="requestClose"
      @keydown="trapFocus"
      @pointerdown="backdropPressed = isBackdrop($event)"
      @click="onBackdropClick"
    >
      <header class="rmfc-side-panel-heading">
        <div>
          <h2 :id="titleId">{{ title }}</h2>
          <p v-if="description" :id="descriptionId">{{ description }}</p>
        </div>
        <button
          type="button"
          class="rmfc-side-panel-close"
          aria-label="Cerrar panel lateral"
          :disabled="busy"
          @click="requestClose"
        ><X :size="21" aria-hidden="true" /></button>
      </header>
      <div class="rmfc-side-panel-body"><slot /></div>
      <footer v-if="$slots.footer" class="rmfc-side-panel-footer"><slot name="footer" /></footer>
    </dialog>
  </Teleport>
</template>

<style scoped>
.rmfc-side-panel.rmfc-shell {
  position: fixed;
  inset: 0 0 0 auto;
  width: min(600px, 100vw);
  max-width: 100vw;
  height: 100dvh;
  max-height: 100dvh;
  margin: 0 0 0 auto;
  padding: 0;
  border: 0;
  border-left: 1px solid var(--line);
  border-radius: 0;
  background: var(--surface, white);
  color: var(--charcoal);
  box-shadow: -12px 0 55px rgb(46 39 34 / 12%);
  gap: 0;
  overflow: hidden;
}
.rmfc-side-panel.rmfc-side-panel-wide { width: min(1050px, 100vw); }
.rmfc-side-panel:not([open]) { display: none; }
.rmfc-side-panel[open] { display: flex; flex-direction: column; animation: rmfc-panel-enter .2s ease-out; }
.rmfc-side-panel::backdrop { background: rgb(46 39 34 / 42%); backdrop-filter: blur(2px); }
.rmfc-side-panel-heading {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  flex: 0 0 auto;
  gap: 18px;
  padding: 24px;
  border-bottom: 1px solid var(--line);
  background: #faf9f8;
}
.rmfc-side-panel-heading > div { min-width: 0; }
.rmfc-side-panel-heading h2 { margin: 0; font-size: 1.3rem; font-weight: 650; line-height: 1.4; overflow-wrap: anywhere; }
.rmfc-side-panel-heading p { margin: 7px 0 0; color: var(--muted); font-size: .85rem; line-height: 1.6; overflow-wrap: anywhere; }
.rmfc-side-panel-close {
  display: inline-grid;
  place-items: center;
  flex: 0 0 auto;
  width: 40px;
  height: 40px;
  padding: 0;
  border: 1px solid var(--line);
  border-radius: 9px;
  background: var(--surface, white);
  color: var(--muted);
  cursor: pointer;
}
.rmfc-side-panel-close:hover:not(:disabled) { color: var(--orange-dark); background: var(--orange-soft); }
.rmfc-side-panel-body { min-width: 0; min-height: 0; flex: 1; padding: 24px; overflow: auto; overscroll-behavior: contain; }
.rmfc-side-panel-footer {
  display: flex;
  align-items: center;
  justify-content: flex-end;
  flex-wrap: wrap;
  flex: 0 0 auto;
  gap: 10px;
  padding: 16px 24px max(16px, env(safe-area-inset-bottom));
  border-top: 1px solid var(--line);
  background: var(--surface, white);
}
@keyframes rmfc-panel-enter { from { transform: translateX(100%); } to { transform: translateX(0); } }
@media (max-width: 600px) {
  .rmfc-side-panel.rmfc-shell { border-left: 0; }
  .rmfc-side-panel-heading { gap: 12px; padding: 18px; }
  .rmfc-side-panel-heading h2 { font-size: 1.15rem; }
  .rmfc-side-panel-body { padding: 18px; }
  .rmfc-side-panel-footer { padding: 14px 18px max(14px, env(safe-area-inset-bottom)); }
}
@media (prefers-reduced-motion: reduce) { .rmfc-side-panel[open] { animation: none; } }
</style>
