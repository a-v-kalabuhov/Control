// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus, { ElMessage } from 'element-plus'
import dayjs from 'dayjs'
import utc from 'dayjs/plugin/utc'
import timezone from 'dayjs/plugin/timezone'

dayjs.extend(utc)
dayjs.extend(timezone)

const route = { query: {} }
const router = { push: vi.fn(), replace: vi.fn() }
vi.mock('vue-router', async (importOriginal) => ({
  ...(await importOriginal()),
  useRoute: () => route,
  useRouter: () => router
}))
vi.mock('@/api/imm', () => ({ immApi: { getList: vi.fn(() => Promise.resolve({ data: [] })) } }))
vi.mock('@/api/shifts', () => ({ shiftsApi: { getShifts: vi.fn(() => Promise.resolve({ data: [] })) } }))
vi.mock('@/api/reports', () => ({ reportsApi: { getDaily: vi.fn() } }))

const { shiftsApi } = await import('@/api/shifts')
const { reportsApi } = await import('@/api/reports')
const { default: DailyReportView } = await import('../DailyReportView.vue')

const H = 3600
const item = (o = {}) => ({
  immId: '1', immName: 'ТПА-4', moldName: 'ПФ', planQuantity: 10, actualQuantity: 8, cycleCount: 4,
  seconds: { Production: 3 * H, Setup: 0.5 * H, Downtime: H, Unplanned: 0, NoTask: 2 * H, Offline: 2 * H, NoData: 15.5 * H },
  efficiency: 46.15, rawMaterialKg: 1, downtimeDetails: [], timeline: [], ...o
})

async function mountWithReport(rows) {
  reportsApi.getDaily.mockResolvedValue({ data: { date: '2026-10-01', periodStart: '2026-10-01T05:00:00Z', periodEnd: '2026-10-02T05:00:00Z', immData: rows } })
  const w = mount(DailyReportView, {
    global: { plugins: [ElementPlus], components: { Download: { template: '<i />' } }, stubs: { GanttChart: true, 'el-date-picker': true } }
  })
  await flushPromises()
  await w.vm.loadReport()
  await flushPromises()
  return w
}

describe('DailyReportView — эффективные состояния', () => {
  beforeEach(() => { setActivePinia(createPinia()); vi.clearAllMocks() })

  it('таблица: шесть колонок часов эффективных состояний', async () => {
    const w = await mountWithReport([item()])

    const labels = w.findAllComponents({ name: 'ElTableColumn' }).map(c => c.props('label'))
    expect(labels).toEqual(expect.arrayContaining([
      'Работа (ч)', 'Наладка (ч)', 'Простой (ч)', 'Работа без задания (ч)', 'Без задания (ч)', 'Нет связи (ч)'
    ]))
    expect(w.text()).toContain('3.0')   // Работа
    expect(w.text()).toContain('2.0')   // Без задания / Нет связи
    expect(w.text()).toContain('3.00.51.00.02.02.0')   // порядок колонок, один знак после запятой
  })

  it('эффективность форматируется как в отчёте оборудования', async () => {
    const w = await mountWithReport([item()])

    expect(w.find('[data-test="efficiency"]').text()).toBe('46%')
  })

  it('простои по причинам: без причины — «Причина не указана»', async () => {
    const w = await mountWithReport([item({
      downtimeDetails: [{ reasonName: 'Нет сырья', durationSeconds: 6000 }, { reasonName: null, durationSeconds: 1200 }]
    })])

    expect(w.text()).toContain('Нет сырья: 100 мин')
    expect(w.text()).toContain('Причина не указана: 20 мин')
  })

  it('эффективность null → «—»', async () => {
    const w = await mountWithReport([item({ efficiency: null })])

    expect(w.find('[data-test="efficiency"]').text()).toBe('—')
  })
})

describe('DailyReportView — вкладки диаграммы и таблицы статусов', () => {
  beforeEach(() => { setActivePinia(createPinia()); vi.clearAllMocks() })

  it('две вкладки, по умолчанию активна «Диаграмма»', async () => {
    const w = await mountWithReport([item()])

    const tabs = w.findComponent({ name: 'ElTabs' })
    expect(tabs.props('modelValue')).toBe('chart')
    const panes = w.findAllComponents({ name: 'ElTabPane' }).map(p => p.props('label'))
    expect(panes).toEqual(['Диаграмма', 'Таблица статусов'])
    expect(w.find('[data-test="reset-zoom"]').exists()).toBe(true)
  })

  it('вкладка «Таблица статусов» показывает группы по ТПА за период отчёта', async () => {
    const w = await mountWithReport([item()])

    await w.findComponent({ name: 'ElTabs' }).vm.$emit('update:modelValue', 'table')
    await flushPromises()

    const table = w.findComponent({ name: 'StatusTimelineTable' })
    expect(table.exists()).toBe(true)
    expect(table.props('periodStart')).toBe('2026-10-01T05:00:00Z')
    expect(table.props('periodEnd')).toBe('2026-10-02T05:00:00Z')
    expect(w.find('[data-test="reset-zoom"]').exists()).toBe(false)
  })
})

describe('DailyReportView — клик по диаграмме открывает эпизод', () => {
  beforeEach(() => {
    setActivePinia(createPinia()); vi.clearAllMocks()
    Element.prototype.scrollIntoView = vi.fn()
  })
  const timeline = [
    { type: 'Setup', start: '2026-10-01T05:00:00Z', end: '2026-10-01T06:00:00Z' },
    { type: 'Production', start: '2026-10-01T06:00:00Z', end: '2026-10-01T09:00:00Z' }
  ]

  it('сегмент в периоде → вкладка «Таблица статусов» и подсвеченная строка эпизода', async () => {
    const w = await mountWithReport([item({ timeline })])

    w.findComponent({ name: 'GanttChart' }).vm.$emit('segment-click', {
      immId: '1', start: Date.parse('2026-10-01T06:00:00Z'), end: Date.parse('2026-10-01T09:00:00Z')
    })
    await flushPromises()

    expect(w.findComponent({ name: 'ElTabs' }).props('modelValue')).toBe('table')
    expect(w.find('tr.current-row').text()).toContain('Работа')
    expect(Element.prototype.scrollIntoView).toHaveBeenCalled()
  })

  it('сегмент вне периода → остаёмся на диаграмме', async () => {
    const w = await mountWithReport([item({ timeline })])
    const info = vi.spyOn(ElMessage, 'info').mockImplementation(() => {})

    w.findComponent({ name: 'GanttChart' }).vm.$emit('segment-click', {
      immId: '1', start: Date.parse('2026-10-01T04:30:00Z'), end: Date.parse('2026-10-01T05:00:00Z')
    })
    await flushPromises()

    expect(w.findComponent({ name: 'ElTabs' }).props('modelValue')).toBe('chart')
    expect(info).toHaveBeenCalledWith('Эпизод вне периода отчёта')
    info.mockRestore()
  })
})

describe('DailyReportView — отчёт в адресе', () => {
  beforeEach(() => { setActivePinia(createPinia()); vi.clearAllMocks() })
  afterEach(() => { route.query = {} })

  it('сформированный отчёт и вкладка записываются в адрес', async () => {
    const w = await mountWithReport([item()])
    const { date } = reportsApi.getDaily.mock.calls[0][0]
    expect(router.replace).toHaveBeenLastCalledWith({ query: { date } })

    w.vm.activeTab = 'table'
    w.vm.onTabChange('table')
    expect(router.replace).toHaveBeenLastCalledWith({ query: { date, tab: 'table' } })
  })

  it('отчёт из адреса формируется сразу, на той же вкладке', async () => {
    route.query = { date: '2026-10-01', immId: 'нет такого', tab: 'table' }
    reportsApi.getDaily.mockResolvedValue({ data: { periodStart: '2026-10-01T05:00:00Z', periodEnd: '2026-10-02T05:00:00Z', immData: [item()] } })
    const w = mount(DailyReportView, {
      global: { plugins: [ElementPlus], components: { Download: { template: '<i />' } }, stubs: { GanttChart: true, 'el-date-picker': true } }
    })
    await flushPromises()

    expect(reportsApi.getDaily).toHaveBeenCalledWith({ date: '2026-10-01', shiftId: undefined, immId: undefined })
    expect(w.findComponent({ name: 'ElTabs' }).props('modelValue')).toBe('table')
  })
})

describe('DailyReportView — время завода', () => {
  beforeEach(() => { setActivePinia(createPinia()); vi.clearAllMocks() })
  afterEach(() => vi.useRealTimers())

  const shiftIn = (timeZoneId) => [{ id: 's1', number: 1, startTime: '08:00', endTime: '20:00', durationMinutes: 720, timeZoneId }]
  const withShifts = (tz) => shiftsApi.getShifts.mockResolvedValueOnce({ data: shiftIn(tz) })

  it('диаграмма получает период отчёта и пояс завода', async () => {
    withShifts('Pacific/Kiritimati')
    const w = await mountWithReport([item()])

    expect(w.findComponent({ name: 'GanttChart' }).props()).toMatchObject({
      periodStart: '2026-10-01T05:00:00Z', periodEnd: '2026-10-02T05:00:00Z', timeZone: 'Pacific/Kiritimati', shiftSelected: false
    })
  })

  it('пояс ПК другой — пометка «Время завода»; тот же — без пометки', async () => {
    withShifts('Pacific/Kiritimati')
    const other = await mountWithReport([item()])
    expect(other.find('[data-test="factory-time"]').text()).toBe('Время завода (UTC+14)')

    withShifts(dayjs.tz.guess())
    const same = await mountWithReport([item()])
    expect(same.find('[data-test="factory-time"]').exists()).toBe(false)
  })

  it('дата по умолчанию — сегодня на заводе, а не на ПК', async () => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-10-01T10:30:00Z')) // на Киритимати (UTC+14) уже 02.10
    withShifts('Pacific/Kiritimati')
    await mountWithReport([item()])

    expect(reportsApi.getDaily.mock.calls[0][0]).toMatchObject({ date: '2026-10-02' })
  })
})
