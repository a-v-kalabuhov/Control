// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'

vi.mock('vue-router', () => ({ useRouter: () => ({ push: vi.fn() }) }))
vi.mock('@/router', () => ({ default: { push: vi.fn() } }))
vi.mock('@/api/notifications', () => ({ notificationsApi: { poll: vi.fn(), read: vi.fn() } }))

import { notificationsApi } from '@/api/notifications'
import { useAuthStore } from '@/stores/auth'
import App from '../App.vue'
import NotificationCenter from '@/components/notifications/NotificationCenter.vue'

describe('App: центр уведомлений', () => {
  let wrapper

  beforeEach(() => {
    vi.clearAllMocks()
    setActivePinia(createPinia())
    notificationsApi.poll.mockResolvedValue({ data: { unreadCount: 0, lastId: 0, items: [] } })
  })

  afterEach(() => wrapper?.unmount())

  async function mountAs(role) {
    const auth = useAuthStore()
    auth.isAuthenticated = !!role
    auth.user = role ? { id: 'u1', role } : null
    wrapper = mount(App, { global: { stubs: { 'router-view': true } } })
    await flushPromises()
    return auth
  }

  it.each(['Admin', 'Manager', 'Adjuster', 'ShiftLead'])('%s — есть и опрашивает', async role => {
    await mountAs(role)
    expect(wrapper.findComponent(NotificationCenter).exists()).toBe(true)
    expect(notificationsApi.poll).toHaveBeenCalledTimes(1)
  })

  it.each(['Observer', 'Operator', null])('%s — не рендерится и не опрашивает', async role => {
    await mountAs(role)
    expect(wrapper.findComponent(NotificationCenter).exists()).toBe(false)
    expect(notificationsApi.poll).not.toHaveBeenCalled()
  })

  it('после выхода убирается', async () => {
    const auth = await mountAs('Manager')
    auth.isAuthenticated = false
    await flushPromises()
    expect(wrapper.findComponent(NotificationCenter).exists()).toBe(false)
  })
})
