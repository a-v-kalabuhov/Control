// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { nextTick } from 'vue'

vi.mock('vue-router', async (importOriginal) => ({
  ...(await importOriginal()), useRoute: () => ({ path: '/', meta: {} })
}))
vi.mock('@/router', () => ({ default: { push: vi.fn() } }))
vi.mock('@/api/planning', () => ({
  planningApi: { getConflicts: vi.fn().mockResolvedValue({ data: { items: [] } }) }
}))
vi.mock('@/api/mobileDevices', () => ({
  mobileDevicesApi: { getPendingCount: vi.fn() }
}))
vi.mock('@/stores/appInfo', () => ({
  useAppInfoStore: () => ({ demoMode: false, load: vi.fn() })
}))

import DefaultLayout from '../DefaultLayout.vue'
import { useAuthStore } from '@/stores/auth'
import { usePlanConflictsStore } from '@/stores/planConflicts'
import { useMobileDevicesStore, MOBILE_DEVICES_REFRESH_MS } from '@/stores/mobileDevices'
import { mobileDevicesApi } from '@/api/mobileDevices'

const stubs = {
  'router-view': true,
  'el-menu': { template: '<div><slot /></div>' },
  'el-menu-item': { template: '<div><slot /></div>' },
  'el-sub-menu': { template: '<div><slot name="title" /><slot /></div>' },
  'el-badge': { props: ['value'], template: '<sup>{{ value }}</sup>' },
  'el-icon': true, 'el-avatar': true, 'el-button': true,
  Monitor: true, TrendCharts: true, Calendar: true, Notebook: true, DataLine: true,
  Setting: true, Clock: true, Tools: true, Collection: true,
  PlanConflictsBadge: true, LicenseWarningBanner: true, NotificationBell: true
}

describe('DefaultLayout: мобильные устройства', () => {
  let wrapper
  beforeEach(() => {
    vi.clearAllMocks()
    setActivePinia(createPinia())
    mobileDevicesApi.getPendingCount.mockResolvedValue({ data: { count: 2 } })
  })
  afterEach(() => {
    wrapper?.unmount()
    usePlanConflictsStore().stop()
    useMobileDevicesStore().stop()
    vi.useRealTimers()
  })

  function mountAs(role) {
    const auth = useAuthStore()
    auth.isAuthenticated = true
    auth.user = role ? { role, fullName: 'Тест' } : null
    wrapper = mount(DefaultLayout, { global: { stubs } })
    return auth
  }

  it('Admin видит все пункты администрирования', () => {
    mountAs('Admin')
    for (const title of ['Администрирование', 'Шаблоны', 'Телеметрия', 'Мобильные устройства']) {
      expect(wrapper.text()).toContain(title)
    }
  })

  it('Manager видит только мобильные устройства', () => {
    mountAs('Manager')
    expect(wrapper.text()).toContain('Администрирование')
    expect(wrapper.text()).toContain('Мобильные устройства')
    expect(wrapper.text()).not.toContain('Шаблоны')
    expect(wrapper.text()).not.toContain('Телеметрия')
  })

  it.each(['Observer', 'Operator'])('%s не видит раздел и не опрашивает', role => {
    mountAs(role)
    expect(wrapper.text()).not.toContain('Администрирование')
    expect(mobileDevicesApi.getPendingCount).not.toHaveBeenCalled()
  })

  it('бейдж выводится у раздела и у пункта', async () => {
    mountAs('Manager')
    await flushPromises()
    const badges = wrapper.findAll('[data-test="pending-devices-badge"]')
    expect(badges).toHaveLength(2)
    expect(badges.map(b => b.text())).toEqual(['2', '2'])
  })

  it.each(['Manager', 'Admin'])('опрашивает, когда %s появился после монтирования', async role => {
    const auth = mountAs(null)
    expect(mobileDevicesApi.getPendingCount).not.toHaveBeenCalled()
    auth.user = { role, fullName: 'Тест' }
    await nextTick()
    expect(mobileDevicesApi.getPendingCount).toHaveBeenCalledTimes(1)
  })

  it('после unmount опрос остановлен', async () => {
    vi.useFakeTimers()
    mountAs('Admin')
    wrapper.unmount()
    wrapper = null
    await vi.advanceTimersByTimeAsync(MOBILE_DEVICES_REFRESH_MS)
    expect(mobileDevicesApi.getPendingCount).toHaveBeenCalledTimes(1)
  })
})
