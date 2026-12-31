<template>
  <el-badge
    v-if="store.pendingCount > 0"
    :value="store.pendingCount"
    type="warning"
    class="ml-2"
    data-test="pending-devices-badge"
    :title="`Ожидают подтверждения: ${store.pendingCount}`"
  />
</template>

<script setup>
import { useMobileDevicesStore } from '@/stores/mobileDevices'

// Бейдж «устройства ждут подтверждения» (BL-86)
const store = useMobileDevicesStore()
</script>
