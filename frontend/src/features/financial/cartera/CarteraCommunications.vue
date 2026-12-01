<script setup lang="ts">
import { onMounted, ref, shallowRef } from 'vue'
import { activity, activityDate, type MailEntry } from './activity'
import { errorText } from './cartera'

const props = defineProps<{ cutId: string }>()
const rows = shallowRef<MailEntry[]>([])
const page = ref(1)
const busy = ref(false)
const error = ref('')

async function load(next = 1) {
  busy.value = true
  error.value = ''
  try {
    rows.value = await activity.emails(props.cutId, next)
    page.value = next
  } catch (failure) { error.value = errorText(failure) }
  finally { busy.value = false }
}

onMounted(() => load())
</script>

<template>
  <section class="cartera-form" aria-label="Historial de comunicaciones" :aria-busy="busy">
    <p v-if="error" class="cartera-error" role="alert">{{ error }}</p>
    <p v-else-if="!busy && !rows.length">Sin comunicaciones</p>
    <details v-for="row in rows" :key="row.id" class="cartera-history">
      <summary>{{ row.subject }} · {{ row.status }}</summary>
      <dl class="cartera-form">
        <div><dt>Para</dt><dd>{{ row.target }} · {{ [row.to, ...(row.additionalTo ?? [])].join(', ') }}</dd></div>
        <div v-if="row.copy"><dt>Con copia</dt><dd>{{ row.copy }}</dd></div>
        <div><dt>Fecha</dt><dd>{{ activityDate(row.completedAt || row.startedAt) }}</dd></div>
        <div><dt>Adjuntos</dt><dd v-for="file in row.attachments" :key="file.name">{{ file.name }}</dd></div>
      </dl>
      <p class="cartera-mail-message">{{ row.body }}</p>
    </details>
    <nav v-if="page > 1 || rows.length === 50" class="cartera-bar" aria-label="Páginas de comunicaciones">
      <button type="button" class="button secondary" :disabled="busy || page <= 1" @click="load(page - 1)">Anterior</button>
      <button type="button" class="button secondary" :disabled="busy || rows.length < 50" @click="load(page + 1)">Siguiente</button>
    </nav>
  </section>
</template>
