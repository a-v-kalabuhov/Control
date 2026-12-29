// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia } from 'pinia'
import ElementPlus, { ElMessage } from 'element-plus'
import MobileDowntimeView from '../MobileDowntimeView.vue'
import { downtimeApi } from '@/api/downtime'

const router = vi.hoisted(() => ({ route: null, replace: vi.fn() }))
vi.mock('vue-router', async () => {
  const { reactive } = await import('vue')
  router.route = reactive({ query: {} })
  return { useRoute: () => router.route, useRouter: () => ({ replace: router.replace }) }
})
// Переход по адресу: replace меняет query, как настоящий роутер
const resetRoute = (query = {}) => {
  router.route.query = query
  router.replace.mockImplementation(({ query }) => { router.route.query = query })
}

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

describe('MobileDowntimeView — переход из уведомления к простою', () => {
  // Простой недельной давности: в сегодняшнем списке его нет
  const start = at(20, 8, 0)
  const old = { id: 'e-old', immId: 'i1', immName: 'ТПА-7', startTime: start, endTime: at(20, 9, 0), reasonId: null }
  const today = { id: 'e-today', immId: 'i2', immName: 'ТПА-2', startTime: at(27, 8, 0), endTime: null, reasonId: null }
  const link = { eventId: 'e-old', immId: 'i1', start }
  let info
  let wrapper

  beforeEach(() => {
    vi.clearAllMocks()
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date(2026, 11, 27, 12, 0))
    resetRoute()
    info = vi.spyOn(ElMessage, 'info').mockImplementation(() => {})
  })

  afterEach(() => {
    wrapper.unmount()
    info.mockRestore()
    vi.useRealTimers()
  })

  // Запрос записи по ссылке отличается от списка за сегодня наличием immId
  const serve = (todayList, found) => downtimeApi.getEvents.mockImplementation(
    (params) => Promise.resolve({ data: params.immId ? found() : todayList }))

  const open = async (query) => {
    resetRoute(query)
    wrapper = mount(MobileDowntimeView, { global: { plugins: [createPinia(), ElementPlus] } })
    await flushPromises()
  }
  const reasonDialog = () => wrapper.findAllComponents({ name: 'ElDialog' })[1]
  const occurrences = (text) => wrapper.text().split(text).length - 1

  it('старый простой запрашивается по ТПА и началу, попадает в список, открыт диалог причины', async () => {
    serve([today], () => [old])
    await open(link)

    expect(downtimeApi.getEvents).toHaveBeenCalledWith({
      eventType: 'Downtime', immId: 'i1', from: start, to: at(20, 8, 0).replace(':00.000Z', ':01.000Z')
    })
    expect(occurrences('ТПА-7')).toBe(1)
    expect(wrapper.text().indexOf('ТПА-7')).toBeLessThan(wrapper.text().indexOf('ТПА-2'))
    expect(reasonDialog().props('modelValue')).toBe(true)
    expect(router.route.query).toEqual({})

    await wrapper.findAll('button').find(b => b.text() === 'Сохранить').trigger('click')
    expect(downtimeApi.updateEvent).not.toHaveBeenCalled()
  })

  it('после сохранения причины старая запись остаётся с новой причиной', async () => {
    let record = { ...old, reasonId: 'r1', reasonName: 'Нет сырья' }
    serve([], () => [record])
    downtimeApi.updateEvent.mockImplementation(() => {
      record = { ...record, reasonName: 'Переналадка' }
      return Promise.resolve({ data: {} })
    })
    await open(link)

    await wrapper.findAll('button').find(b => b.text() === 'Сохранить').trigger('click')
    await flushPromises()

    expect(downtimeApi.updateEvent).toHaveBeenCalledWith('e-old', { reasonId: 'r1' })
    expect(wrapper.text()).toContain('ТПА-7')
    expect(wrapper.text()).toContain('Переналадка')
  })

  it('запись уже в сегодняшнем списке — без дубля', async () => {
    serve([old], () => [old])
    await open(link)

    expect(occurrences('ТПА-7')).toBe(1)
    expect(reasonDialog().props('modelValue')).toBe(true)
  })

  it('запись не найдена — сообщение, диалог закрыт', async () => {
    serve([today], () => [])
    await open(link)

    expect(info).toHaveBeenCalledWith('В журнале нет записи об этом простое')
    expect(reasonDialog().props('modelValue')).toBe(false)
    expect(router.route.query).toEqual({})
  })
})
