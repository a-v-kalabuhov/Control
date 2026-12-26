<template>
  <div
    v-if="warning"
    data-test="license-warning"
    class="mb-4 rounded border border-amber-300 bg-amber-50 px-4 py-3 text-sm text-amber-800"
  >
    <p class="font-medium">{{ message }}</p>
    <p v-if="expiryNote" class="mt-1">{{ expiryNote }}</p>
    <router-link v-if="canManage" to="/settings" class="mt-1 inline-block underline">
      Открыть настройки лицензий
    </router-link>
    <p v-else class="mt-1">Сообщите администратору</p>
  </div>
</template>

<script setup>
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { licensingApi } from '@/api/licensing'
import { usePermissions } from '@/composables/usePermissions'

const POLL_MS = 60_000
const warning = ref(null)
const { canAccess } = usePermissions()
const canManage = computed(() => canAccess(['Admin', 'Manager']))

// Календарная дата — в зоне лицензии, как пришла (frontend не пересчитывает exp, 9.1).
const date = (iso) => (iso ? iso.split('-').reverse().join('.') : '')

const message = computed(() => {
  const w = warning.value
  if (!w) return ''
  switch (w.reason) {
    case 'Missing':
    case 'Invalid':
      return 'Не обнаружены действующие лицензии'
    case 'Expired':
      return `Срок действия лицензии истёк (${date(w.expiresOn)})`
    case 'UnlicensedImms':
      return w.unlicensedImmCount === w.configuredImmCount
        ? 'Лицензия не распространяется на подключённые ТПА'
        : `Без лицензии: ${w.unlicensedImmCount} из ${w.configuredImmCount} ТПА`
    case 'ExpiringSoon':
      return expiryText(w)
    default:
      return ''
  }
})

const expiryNote = computed(() => {
  const w = warning.value
  return w?.reason === 'UnlicensedImms' && w.expiringSoon ? expiryText(w) : ''
})

function expiryText(w) {
  return `Лицензия действует по ${date(w.expiresOn)}, осталось дней: ${w.daysRemaining}`
}

async function load() {
  try {
    const { data } = await licensingApi.getWarning()
    warning.value = data || null
  } catch {
    // Ошибка API не создаёт ложного сообщения и не ломает layout (9.2): оставляем последнее известное.
  }
}

let timer = null
onMounted(() => {
  load()
  timer = setInterval(load, POLL_MS)
})
onUnmounted(() => clearInterval(timer))
</script>
