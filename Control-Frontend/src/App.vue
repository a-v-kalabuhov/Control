<template>
  <router-view />
  <!-- Один на приложение: оболочки меняются, а опрос и карточки остаются -->
  <NotificationCenter v-if="notificationsKey" :key="notificationsKey" />
</template>

<script setup>
import { computed, onMounted } from 'vue'
import { useAuthStore } from '@/stores/auth'
import { NOTIFICATION_ROLES } from '@/constants/notifications'
import NotificationCenter from '@/components/notifications/NotificationCenter.vue'

const authStore = useAuthStore()

// До восстановления сессии не опрашиваем: пользователь ещё не известен
const notificationsKey = computed(() => {
  const role = authStore.user?.role ?? authStore.userRole
  if (!authStore.authInitialized || !authStore.isAuthenticated || !NOTIFICATION_ROLES.includes(role)) return null
  return `${authStore.user?.id}:${role}`
})

// Router и App разделяют один restore promise: role guards не принимают решения
// по необязательному cached user_role до завершения /auth/me.
onMounted(() => authStore.ensureInitialized())
</script>

<style>
#app {
  @apply min-h-screen;
}
</style>
