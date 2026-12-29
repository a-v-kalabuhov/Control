// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'

vi.mock('@/api/licensing', () => ({ licensingApi: { getWarning: vi.fn() } }))

import LicenseWarningBanner from '../LicenseWarningBanner.vue'
import { licensingApi } from '@/api/licensing'
import { useAuthStore } from '@/stores/auth'

const stubs = { 'router-link': { props: ['to'], template: '<a :href="to"><slot /></a>' } }
const base = { connectorType: 'kemro-opc', expiresOn: '2026-12-31', timeZone: 'Europe/Moscow', maxImms: 3,
  configuredImmCount: 4, unlicensedImmCount: 0, expiringSoon: false, daysRemaining: null }
const missing = { ...base, severity: 'Critical', reason: 'Missing', unlicensedImmCount: null }
const expired = { ...base, severity: 'Critical', reason: 'Expired', unlicensedImmCount: null }
const opcUnlicensed = { ...base, connectorType: 'opc-ua', severity: 'Warning', reason: 'UnlicensedImms',
  unlicensedImmCount: 2, configuredImmCount: 5 }

async function mountWith(data, role = 'Observer') {
  licensingApi.getWarning.mockResolvedValue({ data })
  const auth = useAuthStore()
  auth.isAuthenticated = true
  auth.user = { role, fullName: 'Т' }
  const w = mount(LicenseWarningBanner, { global: { stubs } })
  await flushPromises()
  return w
}

const lines = (w) => w.findAll('[data-test="license-warning-line"]').map((l) => l.text())
const tick = async () => {
  await vi.advanceTimersByTimeAsync(60_000)
  await flushPromises()
}

describe('LicenseWarningBanner', () => {
  let wrapper
  beforeEach(() => { vi.useFakeTimers(); vi.clearAllMocks(); setActivePinia(createPinia()) })
  afterEach(() => { wrapper?.unmount(); vi.useRealTimers() })

  it('[] — баннера нет', async () => {
    wrapper = await mountWith([])
    expect(wrapper.find('[data-test="license-warning"]').exists()).toBe(false)
  })

  it.each([
    ['Missing', 'KEBA: не обнаружена действующая лицензия'],
    ['Invalid', 'KEBA: не обнаружена действующая лицензия'],
    ['Expired', 'KEBA: срок действия лицензии истёк (31.12.2026)']
  ])('%s — короткий текст на жёлтом фоне без технических пояснений', async (reason, text) => {
    wrapper = await mountWith([{ ...missing, reason }])
    const el = wrapper.find('[data-test="license-warning"]')
    expect(lines(wrapper)).toEqual([text])
    expect(el.classes()).toContain('bg-amber-50')
    expect(el.classes().join(' ')).not.toContain('red')
    expect(el.text()).not.toMatch(/Source=file|конфигурации Control/)
  })

  it('ExpiringSoon — дата и дни из DTO, без собственных расчётов', async () => {
    // expiresOn в прошлом относительно браузера: фронт не должен сам решить «истекла».
    vi.setSystemTime(new Date('2030-01-01T00:00:00Z'))
    wrapper = await mountWith([{ ...base, severity: 'Warning', reason: 'ExpiringSoon', expiringSoon: true, daysRemaining: 7 }])
    expect(lines(wrapper)).toEqual(['KEBA: лицензия действует по 31.12.2026, осталось дней: 7'])
  })

  it('UnlicensedImms частичный — число ТПА без лицензии', async () => {
    wrapper = await mountWith([{ ...base, severity: 'Warning', reason: 'UnlicensedImms', unlicensedImmCount: 1 }])
    expect(lines(wrapper)).toEqual(['KEBA: без лицензии 1 из 4 ТПА'])
  })

  it('UnlicensedImms полный — отдельный текст, без утверждения об истечении', async () => {
    wrapper = await mountWith([{ ...base, severity: 'Warning', reason: 'UnlicensedImms', unlicensedImmCount: 4 }])
    expect(lines(wrapper)).toEqual(['KEBA: лицензия не распространяется на подключённые ТПА'])
  })

  it('UnlicensedImms + expiringSoon — дополнительно дата и дни', async () => {
    wrapper = await mountWith([{ ...base, severity: 'Warning', reason: 'UnlicensedImms', unlicensedImmCount: 1,
      expiringSoon: true, daysRemaining: 3 }])
    expect(lines(wrapper)).toEqual(['KEBA: без лицензии 1 из 4 ТПА; лицензия действует по 31.12.2026, осталось дней: 3'])
  })

  it('две проблемы — две строки в порядке ответа, ссылка на настройки одна', async () => {
    wrapper = await mountWith([expired, opcUnlicensed], 'Admin')
    expect(lines(wrapper)).toEqual([
      'KEBA: срок действия лицензии истёк (31.12.2026)',
      'OPC UA: без лицензии 2 из 5 ТПА'
    ])
    expect(wrapper.findAll('a')).toHaveLength(1)
  })

  it.each(['Admin', 'Manager'])('%s — ссылка в настройки, без «Сообщите администратору»', async (role) => {
    wrapper = await mountWith([missing], role)
    expect(wrapper.find('a[href="/settings"]').text()).toBe('Открыть настройки лицензий')
    expect(wrapper.text()).not.toContain('Сообщите администратору')
  })

  it.each(['Adjuster', 'Observer', 'Operator'])('%s — «Сообщите администратору» вместо ссылки', async (role) => {
    wrapper = await mountWith([missing], role)
    expect(wrapper.find('a').exists()).toBe(false)
    expect(wrapper.text()).toContain('Сообщите администратору')
  })

  it('опрос раз в 60 с: ExpiringSoon → Expired', async () => {
    wrapper = await mountWith([{ ...base, severity: 'Warning', reason: 'ExpiringSoon', expiringSoon: true, daysRemaining: 1 }])
    licensingApi.getWarning.mockResolvedValue({ data: [expired] })
    await vi.advanceTimersByTimeAsync(59_000)
    expect(licensingApi.getWarning).toHaveBeenCalledTimes(1)
    await vi.advanceTimersByTimeAsync(1_000)
    await flushPromises()
    expect(licensingApi.getWarning).toHaveBeenCalledTimes(2)
    expect(wrapper.text()).toContain('истёк')
  })

  it('опрос: проблема исчезла — баннер пропал', async () => {
    wrapper = await mountWith([expired])
    licensingApi.getWarning.mockResolvedValue({ data: [] })
    await tick()
    expect(wrapper.find('[data-test="license-warning"]').exists()).toBe(false)
  })

  it('ошибка API после успешного ответа — прежние строки остаются', async () => {
    wrapper = await mountWith([expired, opcUnlicensed])
    const before = lines(wrapper)
    licensingApi.getWarning.mockRejectedValue(new Error('500'))
    await tick()
    expect(licensingApi.getWarning).toHaveBeenCalledTimes(2)
    expect(lines(wrapper)).toEqual(before)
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
    wrapper = await mountWith([])
    wrapper.unmount()
    wrapper = null
    await vi.advanceTimersByTimeAsync(120_000)
    expect(licensingApi.getWarning).toHaveBeenCalledTimes(1)
  })
})
