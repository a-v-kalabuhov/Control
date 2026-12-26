// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'

vi.mock('@/api/licensing', () => ({ licensingApi: { getWarning: vi.fn() } }))

import LicenseWarningBanner from '../LicenseWarningBanner.vue'
import { licensingApi } from '@/api/licensing'
import { useAuthStore } from '@/stores/auth'

const stubs = { 'router-link': { props: ['to'], template: '<a :href="to"><slot /></a>' } }
const base = { expiresOn: '2026-12-31', timeZone: 'Europe/Moscow', maxImms: 3, configuredImmCount: 4,
  unlicensedImmCount: 0, expiringSoon: false, daysRemaining: null }

async function mountWith(dto, role = 'Observer') {
  licensingApi.getWarning.mockResolvedValue({ data: dto })
  const auth = useAuthStore()
  auth.isAuthenticated = true
  auth.user = { role, fullName: 'Т' }
  const w = mount(LicenseWarningBanner, { global: { stubs } })
  await flushPromises()
  return w
}

describe('LicenseWarningBanner', () => {
  let wrapper
  beforeEach(() => { vi.useFakeTimers(); vi.clearAllMocks(); setActivePinia(createPinia()) })
  afterEach(() => { wrapper?.unmount(); vi.useRealTimers() })

  it('null — баннера нет', async () => {
    wrapper = await mountWith(null)
    expect(wrapper.find('[data-test="license-warning"]').exists()).toBe(false)
  })

  it.each([
    ['Missing', 'Не обнаружены действующие лицензии'],
    ['Invalid', 'Не обнаружены действующие лицензии'],
    ['Expired', 'Срок действия лицензии истёк (31.12.2026)']
  ])('%s — короткий текст на жёлтом фоне без технических пояснений', async (reason, text) => {
    wrapper = await mountWith({ ...base, severity: 'Critical', reason, unlicensedImmCount: null })
    const el = wrapper.find('[data-test="license-warning"]')
    expect(el.find('p').text()).toBe(text)
    expect(el.classes()).toContain('bg-amber-50')
    expect(el.classes().join(' ')).not.toContain('red')
    expect(el.text()).not.toMatch(/Source=file|конфигурации Control/)
  })

  it('ExpiringSoon — дата и дни из DTO, без собственных расчётов', async () => {
    // expiresOn в прошлом относительно браузера: фронт не должен сам решить «истекла».
    vi.setSystemTime(new Date('2030-01-01T00:00:00Z'))
    wrapper = await mountWith({ ...base, severity: 'Warning', reason: 'ExpiringSoon', expiringSoon: true, daysRemaining: 7 })
    expect(wrapper.find('p').text()).toBe('Лицензия действует по 31.12.2026, осталось дней: 7')
  })

  it('UnlicensedImms частичный — число ТПА без лицензии', async () => {
    wrapper = await mountWith({ ...base, severity: 'Warning', reason: 'UnlicensedImms', unlicensedImmCount: 1 })
    expect(wrapper.find('p').text()).toBe('Без лицензии: 1 из 4 ТПА')
  })

  it('UnlicensedImms полный — отдельный текст, без утверждения об истечении', async () => {
    wrapper = await mountWith({ ...base, severity: 'Warning', reason: 'UnlicensedImms', unlicensedImmCount: 4 })
    expect(wrapper.find('p').text()).toBe('Лицензия не распространяется на подключённые ТПА')
  })

  it('UnlicensedImms + expiringSoon — дополнительно дата и дни', async () => {
    wrapper = await mountWith({ ...base, severity: 'Warning', reason: 'UnlicensedImms', unlicensedImmCount: 1,
      expiringSoon: true, daysRemaining: 3 })
    expect(wrapper.text()).toContain('Лицензия действует по 31.12.2026, осталось дней: 3')
  })

  it.each(['Admin', 'Manager'])('%s — ссылка в настройки, без «Сообщите администратору»', async (role) => {
    wrapper = await mountWith({ ...base, severity: 'Critical', reason: 'Missing' }, role)
    expect(wrapper.find('a[href="/settings"]').text()).toBe('Открыть настройки лицензий')
    expect(wrapper.text()).not.toContain('Сообщите администратору')
  })

  it.each(['Adjuster', 'Observer', 'Operator'])('%s — «Сообщите администратору» вместо ссылки', async (role) => {
    wrapper = await mountWith({ ...base, severity: 'Critical', reason: 'Missing' }, role)
    expect(wrapper.find('a').exists()).toBe(false)
    expect(wrapper.text()).toContain('Сообщите администратору')
  })

  it('опрос раз в 60 с: ExpiringSoon → Expired', async () => {
    wrapper = await mountWith({ ...base, severity: 'Warning', reason: 'ExpiringSoon', expiringSoon: true, daysRemaining: 1 })
    licensingApi.getWarning.mockResolvedValue({ data: { ...base, severity: 'Critical', reason: 'Expired' } })
    await vi.advanceTimersByTimeAsync(59_000)
    expect(licensingApi.getWarning).toHaveBeenCalledTimes(1)
    await vi.advanceTimersByTimeAsync(1_000)
    await flushPromises()
    expect(licensingApi.getWarning).toHaveBeenCalledTimes(2)
    expect(wrapper.text()).toContain('истёк')
  })

  it('ошибка API не показывает ложного сообщения и не бросает', async () => {
    licensingApi.getWarning.mockRejectedValue(new Error('500'))
    const auth = useAuthStore()
    auth.isAuthenticated = true
    auth.user = { role: 'Observer', fullName: 'Т' }
    wrapper = mount(LicenseWarningBanner, { global: { stubs } })
    await flushPromises()
    expect(wrapper.find('[data-test="license-warning"]').exists()).toBe(false)
  })

  it('после unmount опрос прекращается', async () => {
    wrapper = await mountWith(null)
    wrapper.unmount()
    wrapper = null
    await vi.advanceTimersByTimeAsync(120_000)
    expect(licensingApi.getWarning).toHaveBeenCalledTimes(1)
  })
})
