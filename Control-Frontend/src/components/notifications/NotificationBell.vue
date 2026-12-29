<template>
  <button
    type="button"
    data-test="notification-bell"
    class="relative w-11 h-11 flex items-center justify-center rounded-full"
    aria-label="Уведомления"
    title="Уведомления"
    @click="$router.push(path)"
  >
    <Bell class="w-6 h-6" />
    <span
      v-if="store.unreadCount > 0"
      data-test="notification-count"
      class="absolute top-0 right-0 min-w-[20px] h-5 px-1 rounded-full bg-red-500 text-white text-xs font-semibold leading-5 text-center"
    >{{ store.unreadCount > 99 ? '99+' : store.unreadCount }}</span>
  </button>
</template>

<script setup>
import { computed } from 'vue'
import { Bell } from '@element-plus/icons-vue'
import { notificationsPath } from '@/constants/notifications'
import { useAuthStore } from '@/stores/auth'
import { useNotificationsStore } from '@/stores/notifications'

const authStore = useAuthStore()
const store = useNotificationsStore()

const path = computed(() => notificationsPath(authStore.user?.role ?? authStore.userRole))
</script>
