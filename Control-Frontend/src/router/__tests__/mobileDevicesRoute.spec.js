// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import router from '../index'
import { useAuthStore } from '@/stores/auth'

vi.mock('@/api/auth', () => ({
  authApi: { login: vi.fn(), logout: vi.fn(), getCurrentUser: vi.fn(), refreshToken: vi.fn() }
}))

describe('маршрут мобильных устройств', () => {
  beforeEach(async () => {
    localStorage.clear()
    vi.clearAllMocks()
    setActivePinia(createPinia())
    await router.push('/__mobile_devices_route_test_start__')
  })

  afterEach(() => localStorage.clear())

  function authenticate(role) {
    localStorage.setItem('access_token', `${role}-token`)
    localStorage.setItem('user_role', role)
    setActivePinia(createPinia())
    useAuthStore().user = { role, fullName: `${role} Test` }
  }

  it('имеет role metadata и заголовок', () => {
    const route = router.resolve('/admin/mobile-devices')
    expect(route.name).toBe('AdminMobileDevices')
    expect(route.meta.roles).toEqual(['Admin', 'Manager'])
    expect(route.meta.title).toBe('Мобильные устройства')
  })

  it.each(['Admin', 'Manager'])('пускает %s по прямому URL', async role => {
    authenticate(role)
    await router.push('/admin/mobile-devices')
    expect(router.currentRoute.value.path).toBe('/admin/mobile-devices')
  }, 20_000)

  it.each([
    ['Observer', '/'], ['Operator', '/'],
    ['Adjuster', '/mobile/tasks'], ['ShiftLead', '/shift-lead']
  ])('перенаправляет %s на домашнюю страницу', async (role, home) => {
    authenticate(role)
    await router.push('/admin/mobile-devices')
    expect(router.currentRoute.value.path).toBe(home)
  }, 20_000)

  it('не открывает Manager остальное администрирование', async () => {
    authenticate('Manager')
    await router.push('/admin/templates')
    expect(router.currentRoute.value.path).toBe('/')
  }, 20_000)
})
