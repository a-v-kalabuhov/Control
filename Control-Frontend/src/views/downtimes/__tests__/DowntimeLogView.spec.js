// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus, { ElMessage } from 'element-plus'
import dayjs from 'dayjs'

const route = { query: {} }
let updateGuard
vi.mock('vue-router', () => ({
  useRoute: () => route,
  onBeforeRouteUpdate: guard => { updateGuard = guard }
}))
vi.mock('@/api/imm', () => ({ immApi: { getList: vi.fn() } }))
vi.mock('@/api/downtime', () => ({
  downtimeApi: { getEvents: vi.fn(), getReasons: vi.fn(), updateEvent: vi.fn() }
}))
let role
vi.mock('@/composables/usePermissions', () => ({
  usePermissions: () => ({ canAccess: roles => roles.includes(role) })
}))

const { immApi } = await import('@/api/imm')
const { downtimeApi } = await import('@/api/downtime')
const { default: DowntimeLogView } = await import('../DowntimeLogView.vue')

const imms = [
  { id: '1', name: 'ТПА-01', isActive: true },
  { id: '3', name: 'ТПА-03', isActive: false },
  { id: '4', name: 'ТПА-04', isActive: false }
]
const event = (o = {}) => ({
  id: 'e1', immId: '1', immName: 'ТПА-01', startTime: '2026-12-21T01:00:00Z', endTime: '2026-12-21T02:00:00Z',
  durationSeconds: 3600, reasonId: null, reasonName: null, ...o
})
const fromReport = { dateFrom: '2026-12-01', dateTo: '2026-12-05', immId: '1', withoutReason: 'true' }
// Сутки — в поясе браузера: начало первого дня и начало дня после последнего
const bounds = (from, to) => ({
  eventType: 'Downtime',
  from: dayjs(from).startOf('day').toISOString(),
  to: dayjs(to).add(1, 'day').startOf('day').toISOString()
})
const today = () => dayjs().format('YYYY-MM-DD')

const mountView = () => mount(DowntimeLogView, {
  global: {
    plugins: [ElementPlus],
    stubs: {
      'el-date-picker': true,
      'el-select': { template: '<div><slot /></div>' },
      'el-option': { props: ['label'], template: '<i data-test="option">{{ label }}</i>' }
    }
  }
})
const open = async () => {
  const w = mountView()
  await flushPromises()
  return w
}
const lastParams = () => downtimeApi.getEvents.mock.lastCall[0]
const options = w => w.findAll('[data-test="option"]').map(o => o.text())
const button = (w, label) => w.findAll('button').find(b => b.text() === label)
const saveReason = async (w) => {
  await button(w, 'Изменить причину').trigger('click')
  w.vm.editDialog.reasonId = 'r1'
  await button(w, 'Сохранить').trigger('click')
  await flushPromises()
}

describe('DowntimeLogView', () => {
  beforeEach(() => {
    vi.resetAllMocks()
    route.query = {}
    role = 'Manager'
    immApi.getList.mockResolvedValue({ data: imms })
    downtimeApi.getEvents.mockResolvedValue({ data: [event()] })
    downtimeApi.getReasons.mockResolvedValue({ data: [{ id: 'r1', name: 'Нет материала', type: 'Planned' }] })
    downtimeApi.updateEvent.mockResolvedValue({ data: event({ reasonId: 'r1', reasonName: 'Нет материала' }) })
    vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
    vi.spyOn(ElMessage, 'success').mockImplementation(() => {})
    vi.spyOn(ElMessage, 'info').mockImplementation(() => {})
    Element.prototype.scrollIntoView = vi.fn()
  })

  it.each([
    ['ТПА', ['b', 'c', 'a']],
    ['Начало', ['c', 'a', 'b']],
    ['Конец', ['a', 'c', 'b']],
    ['Длительность', ['a', 'c', 'b']],
    ['Причина', ['b', 'c', 'a']]
  ])('клик по заголовку «%s» сортирует таблицу', async (header, ids) => {
    downtimeApi.getEvents.mockResolvedValue({ data: [
      event({ id: 'a', immName: 'ТПА-10', startTime: '2026-12-21T02:00:00Z', endTime: '2026-12-21T02:30:00Z', durationSeconds: 1800, reasonName: 'Ремонт' }),
      event({ id: 'b', immName: 'ТПА-2', startTime: '2026-12-21T03:00:00Z', endTime: null, durationSeconds: 0, reasonName: null }),
      event({ id: 'c', immName: 'ТПА-3', startTime: '2026-12-21T01:00:00Z', endTime: '2026-12-21T05:00:00Z', durationSeconds: 14400, reasonName: 'Наладка' })
    ] })
    const w = await open()

    await w.findAll('th').find(th => th.text() === header).trigger('click')
    await flushPromises()

    expect(w.findComponent({ name: 'ElTable' }).vm.store.states.data.value.map(r => r.id)).toEqual(ids)
  })

  it('без query: сегодня, все ТПА, причина любая', async () => {
    await open()
    expect(immApi.getList).toHaveBeenCalledWith()
    expect(downtimeApi.getEvents).toHaveBeenCalledTimes(1)
    expect(lastParams()).toEqual(bounds(today(), today()))
  })

  it('query из отчёта: период, ТПА и «Без причины»', async () => {
    route.query = { ...fromReport }
    const w = await open()
    expect(w.vm.filters).toEqual({ dateRange: ['2026-12-01', '2026-12-05'], immId: '1', withoutReason: true })
    expect(lastParams()).toEqual({ ...bounds('2026-12-01', '2026-12-05'), immId: '1', withoutReason: true })
  })

  const highlighted = w => w.findAll('.journal-target').map(r => r.text().includes('02:00') ? 'e2' : 'e1')
  const two = [
    event({ startTime: '2026-12-21T01:00:00', endTime: '2026-12-21T01:30:00' }),
    event({ id: 'e2', startTime: '2026-12-21T02:00:00', endTime: null })
  ]

  it('eventId из адреса: запись подсвечена и прокручена в видимую область; «Найти» снимает подсветку', async () => {
    downtimeApi.getEvents.mockResolvedValue({ data: two })
    route.query = { dateFrom: '2026-12-21', dateTo: '2026-12-21', immId: '1', eventId: 'e2' }
    const w = await open()
    expect(highlighted(w)).toEqual(['e2'])
    expect(Element.prototype.scrollIntoView).toHaveBeenCalledTimes(1)
    expect(ElMessage.info).not.toHaveBeenCalled()

    await button(w, 'Найти').trigger('click')
    await flushPromises()
    expect(highlighted(w)).toEqual([])
  })

  it('отрезок из адреса: подсвечены все пересекающиеся записи, в том числе идущая', async () => {
    downtimeApi.getEvents.mockResolvedValue({ data: two })
    const span = (a, b) => ({ spanFrom: new Date(a).toISOString(), spanTo: new Date(b).toISOString() })
    route.query = span('2026-12-21T01:10:00', '2026-12-21T03:00:00')
    expect(highlighted(await open())).toEqual(['e1', 'e2'])
    route.query = span('2026-12-21T02:30:00', '2026-12-21T03:00:00')
    expect(highlighted(await open())).toEqual(['e2'])
  })

  it('записи нет — сообщение', async () => {
    route.query = { eventId: 'нет такой' }
    await open()
    expect(ElMessage.info).toHaveBeenCalledWith('В журнале нет записи об этом простое')
  })

  it('неверные даты в адресе — сегодня', async () => {
    route.query = { dateFrom: 'Invalid Date', dateTo: 'Invalid Date' }
    await open()
    expect(lastParams()).toEqual(bounds(today(), today()))
  })

  it('архивный ТПА из адреса есть в списке с пометкой, другие архивные — нет', async () => {
    route.query = { immId: '3' }
    const w = await open()
    expect(options(w)).toContain('ТПА-03 (архив)')
    expect(options(w)).not.toContain('ТПА-04 (архив)')
    expect(lastParams().immId).toBe('3')
  })

  it('неизвестный immId — фильтр ТПА пуст, запрос без него', async () => {
    route.query = { immId: '9' }
    const w = await open()
    expect(w.vm.filters.immId).toBeNull()
    expect(lastParams()).not.toHaveProperty('immId')
  })

  it('список ТПА не загрузился — записи показаны с immId из адреса', async () => {
    immApi.getList.mockRejectedValue(new Error('x'))
    route.query = { immId: '1' }
    const w = await open()
    expect(lastParams().immId).toBe('1')
    expect(w.text()).toContain('Записей: 1')
    expect(ElMessage.error).toHaveBeenCalled()
  })

  it('с «Без причины» запись после указания причины исчезает', async () => {
    route.query = { withoutReason: 'true' }
    const w = await open()
    await saveReason(w)
    expect(w.vm.events).toEqual([])
  })

  it('без флажка запись обновляется на месте', async () => {
    const w = await open()
    await saveReason(w)
    expect(w.vm.events).toHaveLength(1)
    expect(w.text()).toContain('Нет материала')
  })

  it('флажок сняли, но «Найти» не нажали — запись всё равно исчезает', async () => {
    route.query = { withoutReason: 'true' }
    const w = await open()
    w.vm.filters.withoutReason = false
    await saveReason(w)
    expect(w.vm.events).toEqual([])
  })

  it('опоздавший ответ прежнего поиска не показывается', async () => {
    let resolve
    downtimeApi.getEvents.mockReturnValueOnce(new Promise(r => { resolve = r }))
    const w = await open()
    await button(w, 'Найти').trigger('click')
    await flushPromises()
    resolve({ data: [] })
    await flushPromises()
    expect(w.vm.events).toHaveLength(1)
  })

  it('Observer: таблица есть, кнопки правки нет, причины не запрашиваются', async () => {
    role = 'Observer'
    const w = await open()
    expect(w.text()).toContain('ТПА-01')
    expect(button(w, 'Изменить причину')).toBeUndefined()
    expect(downtimeApi.getReasons).not.toHaveBeenCalled()
  })

  it('переход на /downtimes без query при открытом журнале сбрасывает фильтры', async () => {
    route.query = { ...fromReport, immId: '3' }
    const w = await open()
    downtimeApi.getEvents.mockClear()

    expect(updateGuard({ query: {} })).toBeUndefined() // переход не отменяется и не ждёт загрузки
    await flushPromises()

    expect(w.vm.filters).toEqual({ dateRange: [today(), today()], immId: null, withoutReason: false })
    expect(downtimeApi.getEvents).toHaveBeenCalledTimes(1)
    expect(lastParams()).toEqual(bounds(today(), today()))
    expect(options(w)).not.toContain('ТПА-03 (архив)')
    expect(immApi.getList).toHaveBeenCalledTimes(1)
  })
})
