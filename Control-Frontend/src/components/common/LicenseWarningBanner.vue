<template>
  <div
    v-if="warnings.length"
    data-test="license-warning"
    class="mb-4 rounded border border-amber-300 bg-amber-50 px-4 py-3 text-sm text-amber-800"
  >
    <p v-for="w in warnings" :key="w.connectorType" data-test="license-warning-line" class="font-medium">
      {{ line(w) }}
    </p>
    <router-link v-if="canManage" to="/settings" class="mt-1 inline-block underline">
      Открыть настройки лицензий
    </router-link>
    <p v-else class="mt-1">Сообщите администратору</p>
  </div>
</template>

<script setup>
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { licensingApi } from '@/api/licensing'
import { connectorTypeName } from '@/constants/connectorTypes'
import { usePermissions } from '@/composables/usePermissions'

const POLL_MS = 60_000
const warnings = ref([])
const { canAccess } = usePermissions()
const canManage = computed(() => canAccess(['Admin', 'Manager']))

// Календарная дата — в зоне лицензии, как пришла (frontend не пересчитывает exp, 9.1).
const date = (iso) => (iso ? iso.split('-').reverse().join('.') : '')

function message(w) {
  switch (w.reason) {
    case 'Missing':
    case 'Invalid':
      return 'не обнаружена действующая лицензия'
    case 'Expired':
      return `срок действия лицензии истёк (${date(w.expiresOn)})`
    case 'UnlicensedImms': {
      const imms = w.unlicensedImmCount === w.configuredImmCount
        ? 'лицензия не распространяется на подключённые ТПА'
        : `без лицензии ${w.unlicensedImmCount} из ${w.configuredImmCount} ТПА`
      return w.expiringSoon ? `${imms}; ${expiryText(w)}` : imms
    }
    case 'ExpiringSoon':
      return expiryText(w)
    default:
      return ''
  }
}

const line = (w) => `${connectorTypeName(w.connectorType)}: ${message(w)}`

function expiryText(w) {
  return `лицензия действует по ${date(w.expiresOn)}, осталось дней: ${w.daysRemaining}`
}

async function load() {
  try {
    const { data } = await licensingApi.getWarning()
    warnings.value = data || []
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
