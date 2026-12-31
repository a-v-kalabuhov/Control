// @vitest-environment jsdom
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { nextTick } from 'vue'

vi.mock('vue-router', async (importOriginal) => ({
  ...(await importOriginal()),
  useRoute: () => ({ path: '/', meta: {} })
}))
vi.mock('@/router', () => ({ default: { push: vi.fn() } }))
vi.mock('@/api/mobileDevices', () => ({
  mobileDevicesApi: { getPendingCount: vi.fn().mockResolvedValue({ data: { count: 0 } }) }
}))
vi.mock('@/api/planning', () => ({
  planningApi: { getConflicts: vi.fn().mockResolvedValue({ data: { items: [] } }) }
}))
vi.mock('@/stores/appInfo', () => ({ useAppInfoStore: () => ({ demoMode: false, load: vi.fn() }) }))

import { useAuthStore } from '@/stores/auth'
import { useNotificationsStore } from '@/stores/notifications'
import DefaultLayout from '@/layouts/DefaultLayout.vue'
import NotificationBell from '../NotificationBell.vue'

describe('NotificationBell', () => {
  const push = vi.fn()

  beforeEach(() => {
    vi.clearAllMocks()
    setActivePinia(createPinia())
  })

  function mountAs(role, component = NotificationBell, stubs = {}) {
    const auth = useAuthStore()
    auth.isAuthenticated = true
    auth.user = { id: 'u1', role, fullName: 'Тест' }
    return mount(component, { global: { mocks: { $router: { push } }, stubs } })
  }

  it('0 скрыт, больше 99 — «99+»', async () => {
    const wrapper = mountAs('Admin')
    const count = () => wrapper.find('[data-test="notification-count"]')
    expect(count().exists()).toBe(false)

    useNotificationsStore().unreadCount = 99
    await nextTick()
    expect(count().text()).toBe('99')

    useNotificationsStore().unreadCount = 100
    await nextTick()
    expect(count().text()).toBe('99+')
  })

  it.each([
    ['Admin', '/notifications'],
    ['Manager', '/notifications'],
    ['Adjuster', '/mobile/notifications'],
    ['ShiftLead', '/shift-lead/notifications']
  ])('%s — клик ведёт на %s', async (role, path) => {
    await mountAs(role).find('button').trigger('click')
    expect(push).toHaveBeenCalledWith(path)
  })

  const layoutStubs = {
    'router-view': true, 'el-menu': true, 'el-sub-menu': true, 'el-menu-item': true, 'el-icon': true, 'el-avatar': true, 'el-button': true,
    LicenseWarningBanner: true, PlanConflictsBadge: true,
    Monitor: true, TrendCharts: true, Calendar: true, Notebook: true, DataLine: true, Setting: true, Clock: true,
    Tools: true
  }

  it.each([['Admin', true], ['Manager', true], ['Observer', false], ['Operator', false]])(
    'DefaultLayout, %s — колокольчик: %s', (role, visible) => {
      const wrapper = mountAs(role, DefaultLayout, layoutStubs)
      expect(wrapper.find('[data-test="notification-bell"]').exists()).toBe(visible)
      wrapper.unmount()
    })
})
