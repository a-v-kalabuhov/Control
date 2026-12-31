// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'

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
vi.mock('@/api/licensing', () => ({
  licensingApi: { getWarning: vi.fn() }
}))

import DefaultLayout from '../DefaultLayout.vue'
import { useAuthStore } from '@/stores/auth'
import { usePlanConflictsStore } from '@/stores/planConflicts'
import { licensingApi } from '@/api/licensing'

const dto = { connectorType: 'kemro-opc', severity: 'Critical', reason: 'Missing', expiresOn: null, timeZone: null, maxImms: null,
  configuredImmCount: 1, unlicensedImmCount: null, expiringSoon: false, daysRemaining: null }

const stubs = {
  'router-view': true, 'router-link': { props: ['to'], template: '<a :href="to"><slot /></a>' },
  'el-menu': { template: '<div><slot /></div>' }, 'el-menu-item': { template: '<div><slot /></div>' },
  'el-sub-menu': { template: '<div><slot name="title" /><slot /></div>' },
  'el-icon': true, 'el-avatar': true, 'el-button': true, Monitor: true, TrendCharts: true, Calendar: true,
  Notebook: true, DataLine: true, Setting: true, Clock: true, Tools: true, PlanConflictsBadge: true
}

describe('DefaultLayout: предупреждение о лицензии', () => {
  let wrapper
  beforeEach(() => {
    vi.clearAllMocks()
    licensingApi.getWarning.mockResolvedValue({ data: [dto] })
    setActivePinia(createPinia())
  })
  afterEach(() => { wrapper?.unmount(); usePlanConflictsStore().stop() })

  it.each(['Admin', 'Manager', 'Adjuster', 'Observer', 'Operator'])('%s видит баннер', async (role) => {
    const auth = useAuthStore()
    auth.isAuthenticated = true
    auth.user = { role, fullName: 'Т' }
    wrapper = mount(DefaultLayout, { global: { stubs } })
    await flushPromises()
    expect(licensingApi.getWarning).toHaveBeenCalled()
    expect(wrapper.find('[data-test="license-warning"]').exists()).toBe(true)
  })

  it('ShiftLead не видит баннер и не опрашивает API', async () => {
    const auth = useAuthStore()
    auth.isAuthenticated = true
    auth.user = { role: 'ShiftLead', fullName: 'Т' }
    wrapper = mount(DefaultLayout, { global: { stubs } })
    await flushPromises()
    expect(licensingApi.getWarning).not.toHaveBeenCalled()
    expect(wrapper.find('[data-test="license-warning"]').exists()).toBe(false)
  })

  it('ошибка API не ломает layout', async () => {
    licensingApi.getWarning.mockRejectedValueOnce(new Error('network'))
    const auth = useAuthStore()
    auth.isAuthenticated = true
    auth.user = { role: 'Observer', fullName: 'Т' }
    wrapper = mount(DefaultLayout, { global: { stubs } })
    await flushPromises()
    expect(wrapper.text()).toContain('Дашборд')
  })
})
