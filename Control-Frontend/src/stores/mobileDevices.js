import { defineStore } from 'pinia'
import { mobileDevicesApi } from '@/api/mobileDevices'

export const MOBILE_DEVICES_REFRESH_MS = 60_000

// Число устройств, ожидающих подтверждения (BL-86): один опрос на всё приложение.
export const useMobileDevicesStore = defineStore('mobileDevices', {
  state: () => ({
    pendingCount: 0,
    timer: null
  }),

  actions: {
    async load() {
      try {
        const { data } = await mobileDevicesApi.getPendingCount()
        this.pendingCount = data.count
        return true
      } catch {
        // Ошибка — остаётся последнее известное число; опрос продолжается
        return false
      }
    },

    start() {
      if (this.timer) return
      this.load()
      this.timer = setInterval(() => this.load(), MOBILE_DEVICES_REFRESH_MS)
    },

    stop() {
      clearInterval(this.timer)
      this.timer = null
    }
  }
})
