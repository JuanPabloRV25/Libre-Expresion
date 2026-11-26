<script setup lang="ts">
import { onMounted, ref, shallowRef } from 'vue'
import { activity, activityDate, collectionStatuses, type TrackingEntry } from './activity'
import { errorText } from './cartera'

const props = defineProps<{ cutId: string; rowId: number }>()
const emit = defineEmits<{ saved: [] }>()
const current = shallowRef<TrackingEntry>()
const movements = shallowRef<TrackingEntry[]>([])
const page = ref(1)
const status = ref(collectionStatuses[0])
const note = ref('')
const busy = ref(false)
const error = ref('')

async function load(next = 1) {
  busy.value = true
  error.value = ''
  try {
    movements.value = await activity.tracking(props.cutId, props.rowId, next)
    page.value = next
    if (next === 1) {
      current.value = movements.value[0]
      status.value = current.value?.status ?? collectionStatuses[0]
      note.value = ''
    }
  } catch (failure) { error.value = errorText(failure) }
  finally { busy.value = false }
}

async function save() {
  if (busy.value || !status.value) return
  busy.value = true
  error.value = ''
  try {
    await activity.update(props.cutId, props.rowId, current.value?.id ?? null, status.value, note.value)
    emit('saved')
    await load()
  } catch (failure) { error.value = errorText(failure) }
  finally { busy.value = false }
}

onMounted(() => load())
</script>

<template>
  <section class="cartera-form" aria-label="Seguimiento de cobranza">
    <h3>Seguimiento</h3>
    <p v-if="error" class="cartera-error" role="alert">{{ error }}</p>
    <form class="cartera-form" @submit.prevent="save">
      <label>Estado<select v-model="status" :disabled="busy"><option v-for="item in collectionStatuses" :key="item">{{ item }}</option></select></label>
      <label>Observación<textarea v-model.trim="note" rows="2" maxlength="500" :disabled="busy" /></label>
      <div class="cartera-bar">
        <button type="submit" class="button primary" :disabled="busy">Guardar estado</button>
        <button v-if="error" type="button" class="button secondary" :disabled="busy" @click="load()">Actualizar</button>
      </div>
    </form>
    <ul v-if="movements.length" class="cartera-advisor-list">
      <li v-for="entry in movements" :key="entry.id">
        <span><strong>{{ entry.status }}</strong><small>{{ activityDate(entry.recordedAt) }}</small><small v-if="entry.note">{{ entry.note }}</small></span>
      </li>
    </ul>
    <nav v-if="page > 1 || movements.length === 50" class="cartera-bar" aria-label="Páginas de seguimiento">
      <button type="button" class="button secondary" :disabled="busy || page <= 1" @click="load(page - 1)">Anterior</button>
      <button type="button" class="button secondary" :disabled="busy || movements.length < 50" @click="load(page + 1)">Siguiente</button>
    </nav>
  </section>
</template>
