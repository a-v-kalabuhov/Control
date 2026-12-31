// @vitest-environment jsdom
import { describe, it, expect, beforeEach } from 'vitest'
import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { nextTick } from 'vue'
import { ElBadge } from 'element-plus'
import PendingDevicesBadge from '../PendingDevicesBadge.vue'
import { useMobileDevicesStore } from '@/stores/mobileDevices'

describe('PendingDevicesBadge', () => {
  beforeEach(() => setActivePinia(createPinia()))

  const mountBadge = () => mount(PendingDevicesBadge, { global: { components: { ElBadge } } })
  const badge = (wrapper) => wrapper.find('[data-test="pending-devices-badge"]')

  it('скрыт, когда ожидающих нет', () => {
    expect(badge(mountBadge()).exists()).toBe(false)
  })

  it('показывает число и подсказку', async () => {
    const wrapper = mountBadge()
    useMobileDevicesStore().pendingCount = 2
    await nextTick()
    expect(badge(wrapper).text()).toBe('2')
    expect(badge(wrapper).attributes('title')).toBe('Ожидают подтверждения: 2')
  })
})
