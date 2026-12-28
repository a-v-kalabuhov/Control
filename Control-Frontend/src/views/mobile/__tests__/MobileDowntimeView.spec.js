// @vitest-environment jsdom
import { describe, it, expect, vi, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia } from 'pinia'
import ElementPlus from 'element-plus'
import MobileDowntimeView from '../MobileDowntimeView.vue'
import { downtimeApi } from '@/api/downtime'

vi.mock('@/api/downtime', () => ({ downtimeApi: { getEvents: vi.fn(), updateEvent: vi.fn() } }))
vi.mock('@/api/imm', () => ({ immApi: { getList: vi.fn(() => Promise.resolve({ data: [] })) } }))
vi.mock('@/api/mobile', () => ({
  mobileApi: { getDowntimeReasons: vi.fn(() => Promise.resolve({ data: [] })) }
}))

// Локальное время, чтобы тест не зависел от пояса машины
const at = (day, hour, minute) => new Date(2026, 11, day, hour, minute).toISOString()

describe('MobileDowntimeView — время простоя', () => {
  afterEach(() => vi.useRealTimers())

  const mountWith = async (startTime, endTime) => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date(2026, 11, 27, 12, 0))
    downtimeApi.getEvents.mockResolvedValueOnce({
      data: [{ id: 'e1', immId: 'i1', immName: 'ТПА-1', startTime, endTime, durationSeconds: 600 }]
    })
    const wrapper = mount(MobileDowntimeView, { global: { plugins: [createPinia(), ElementPlus] } })
    await flushPromises()
    return wrapper.text()
  }

  it('сегодняшний простой — только время', async () => {
    const text = await mountWith(at(27, 8, 5), at(27, 8, 15))

    expect(text).toContain('Начало: 08:05')
    expect(text).toContain('Конец: 08:15')
    expect(text).not.toContain('27.12')
  })

  it('начатый вчера — у начала дата', async () => {
    const text = await mountWith(at(26, 23, 50), at(27, 0, 10))

    expect(text).toContain('Начало: 26.12 23:50')
    expect(text).toContain('Конец: 00:10')
  })

  it('начатый и законченный не сегодня — дата у начала и конца', async () => {
    const text = await mountWith(at(25, 8, 0), at(26, 9, 30))

    expect(text).toContain('Начало: 25.12 08:00')
    expect(text).toContain('Конец: 26.12 09:30')
  })
})
