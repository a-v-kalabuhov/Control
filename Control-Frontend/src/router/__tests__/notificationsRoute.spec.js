// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import router from '../index'
import { useAuthStore } from '@/stores/auth'

vi.mock('@/api/auth', () => ({
  authApi: { login: vi.fn(), logout: vi.fn(), getCurrentUser: vi.fn(), refreshToken: vi.fn() }
}))

const own = {
  Admin: '/notifications',
  Manager: '/notifications',
  Adjuster: '/mobile/notifications',
  ShiftLead: '/shift-lead/notifications'
}
const addresses = ['/notifications', '/mobile/notifications', '/shift-lead/notifications']
const home = { Adjuster: '/mobile/tasks', ShiftLead: '/shift-lead' }

describe('маршруты уведомлений (MUN-09)', () => {
  beforeEach(async () => {
    localStorage.clear()
    setActivePinia(createPinia())
    await router.push('/__route_test_start__')
  })

  afterEach(() => localStorage.clear())

  function authenticate(role) {
    localStorage.setItem('access_token', `${role}-token`)
    localStorage.setItem('user_role', role)
    setActivePinia(createPinia())
    useAuthStore().user = { role, fullName: `${role} Test` }
  }

  it.each(Object.entries(own))('%s попадает на %s', async (role, path) => {
    authenticate(role)

    await router.push(path)

    expect(router.currentRoute.value.path).toBe(path)
    expect(router.currentRoute.value.meta.title).toBe('Уведомления')
  }, 20_000)

  it.each(
    [...Object.keys(own), 'Observer', 'Operator'].flatMap(role =>
      addresses.filter(path => path !== own[role]).map(path => [role, path]))
  )('%s с %s уходит на свою главную', async (role, path) => {
    authenticate(role)

    await router.push(path)

    expect(router.currentRoute.value.path).toBe(home[role] ?? '/')
  }, 20_000)

  it('компонент один на все три оболочки', () => {
    const components = addresses.map(path => router.resolve(path).matched.at(-1).components.default)

    expect(new Set(components.map(String)).size).toBe(1)
  })
})
