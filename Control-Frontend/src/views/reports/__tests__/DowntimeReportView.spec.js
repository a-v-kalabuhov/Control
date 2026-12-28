// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises, RouterLinkStub } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus, { ElMessage } from 'element-plus'
import { nextTick } from 'vue'
import dayjs from 'dayjs'

const route = { query: {} }
const router = { push: vi.fn(), replace: vi.fn() }
let leaveGuard
vi.mock('vue-router', () => ({
  useRoute: () => route,
  useRouter: () => router,
  onBeforeRouteLeave: guard => { leaveGuard = guard }
}))
vi.mock('@/api/imm', () => ({ immApi: { getList: vi.fn() } }))
vi.mock('@/api/reports', () => ({
  reportsApi: { getDowntimes: vi.fn(), getDowntimeDetails: vi.fn(), getDowntimeOperators: vi.fn(), exportExcel: vi.fn() }
}))

const { immApi } = await import('@/api/imm')
const { reportsApi } = await import('@/api/reports')
const { default: DowntimeReportView } = await import('../DowntimeReportView.vue')

const ASOF = '2026-12-27T10:15:00Z'
const imms = [
  { id: '1', name: 'A', isActive: true },
  { id: '2', name: 'B', isActive: true },
  { id: '3', name: 'X', isActive: false }
]
const summary = (o = {}) => ({
  asOf: ASOF, seconds: 127080, eventCount: 53,
  reasons: [
    { reasonId: 'r1', reasonName: 'Нет материала', seconds: 51120, eventCount: 11 },
    { reasonId: null, reasonName: null, seconds: 43560, eventCount: 38 }
  ],
  ...o
})
const details = (reasonId, immName) => ({
  reasonId, seconds: 3600, eventCount: 1,
  imms: [{ immId: '1', immName, isActive: true, seconds: 3600, eventCount: 1, events: [
    { id: 'e1', startTime: '2026-12-21T01:00:00Z', endTime: null, seconds: 3600, operators: [] }
  ] }]
})
const deferred = () => {
  let resolve
  const promise = new Promise(r => { resolve = r })
  return { promise, resolve }
}
const defaults = () => ({
  dateFrom: dayjs().subtract(6, 'day').format('YYYY-MM-DD'),
  dateTo: dayjs().format('YYYY-MM-DD'),
  archive: 'exclude'
})

const mountView = () => mount(DowntimeReportView, {
  global: {
    plugins: [ElementPlus],
    stubs: { RouterLink: RouterLinkStub, Download: true, 'el-date-picker': true, 'el-select': true, 'el-option': true }
  }
})
const open = async () => {
  const w = mountView()
  await flushPromises()
  return w
}
const reasonButton = (w, label) => w.findAll('button[aria-expanded]')
  .find(b => b.find('[data-test="reason-name"]').exists() && b.text().includes(label))
const clickReason = async (w, label) => {
  await reasonButton(w, label).trigger('click')
  await flushPromises()
}
const click = async (w, testId) => {
  await w.get(`[data-test="${testId}"]`).trigger('click')
  await flushPromises()
}
const disabled = (w, testId) => w.get(`[data-test="${testId}"]`).element.disabled

describe('DowntimeReportView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.resetAllMocks()
    route.query = {}
    immApi.getList.mockResolvedValue({ data: imms })
    reportsApi.getDowntimes.mockResolvedValue({ data: summary() })
    reportsApi.getDowntimeOperators.mockResolvedValue({ data: [{ id: 'o1', fullName: 'Петров', isActive: true }, { id: 'o2', fullName: 'Юдин', isActive: false }] })
    reportsApi.getDowntimeDetails.mockImplementation(async p =>
      ({ data: details(p.reasonId ?? null, p.reasonId ? 'ТПА-материал' : 'ТПА-без') }))
    reportsApi.exportExcel.mockResolvedValue({ data: '' })
    vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
    vi.spyOn(ElMessage, 'success').mockImplementation(() => {})
  })

  it('без query: последние 7 суток, без архива и immIds, те же фильтры пишутся в адрес', async () => {
    await open()
    expect(reportsApi.getDowntimes).toHaveBeenCalledWith({ ...defaults(), immIds: undefined })
    expect(router.replace).toHaveBeenCalledWith({ query: defaults() })
    expect(router.push).not.toHaveBeenCalled()
  })

  it('archive=only и immIds из адреса не сбрасываются', async () => {
    immApi.getList.mockResolvedValue({ data: [...imms, { id: '4', name: 'Y', isActive: false }] })
    route.query = { archive: 'only', immIds: '3' }
    await open()
    expect(reportsApi.getDowntimes).toHaveBeenCalledWith({ ...defaults(), archive: 'only', immIds: ['3'] })
  })

  it('смена режима архива сбрасывает выбор на все ТПА режима', async () => {
    route.query = { immIds: '1' }
    const w = await open()
    w.findComponent({ name: 'ElRadioGroup' }).vm.$emit('update:modelValue', 'include')
    w.findComponent({ name: 'ElRadioGroup' }).vm.$emit('change', 'include')
    await nextTick()
    expect(w.vm.selectedImmIds).toEqual(['1', '2', '3'])
  })

  it('итог, пояснение про журнал и полосы', async () => {
    const w = await open()
    expect(w.text()).toContain('Всего 35,3 ч · 53 простоя')
    expect(w.text()).toContain('Часы взяты из журнала простоев и могут отличаться от «Производительности оборудования»')
    expect(reasonButton(w, 'Нет материала')).toBeTruthy()
  })

  it('пустой ответ — «Нет простоев за период»', async () => {
    reportsApi.getDowntimes.mockResolvedValue({ data: summary({ seconds: 0, eventCount: 0, reasons: [] }) })
    const w = await open()
    expect(w.text()).toContain('Нет простоев за период')
  })

  it('клик по причине запрашивает детали с asOf строкой; повторный клик закрывает, открыта одна', async () => {
    const w = await open()
    await clickReason(w, 'Нет материала')
    expect(reportsApi.getDowntimeDetails).toHaveBeenLastCalledWith({ ...defaults(), asOf: ASOF, reasonId: 'r1' })
    expect(w.text()).toContain('ТПА-материал')

    await clickReason(w, 'Причина не указана')
    const params = reportsApi.getDowntimeDetails.mock.calls[1][0]
    expect(params).toEqual({ ...defaults(), asOf: ASOF, withoutReason: true })
    expect(params).not.toHaveProperty('reasonId')
    expect(w.text()).toContain('ТПА-без')
    expect(w.text()).not.toContain('ТПА-материал')

    await clickReason(w, 'Причина не указана')
    expect(w.text()).not.toContain('ТПА-без')
    expect(reportsApi.getDowntimeDetails).toHaveBeenCalledTimes(2)
  })

  it('опоздавший ответ на первый клик не показывается', async () => {
    const first = deferred()
    reportsApi.getDowntimeDetails.mockReturnValueOnce(first.promise)
    const w = await open()
    await clickReason(w, 'Нет материала')
    await clickReason(w, 'Причина не указана')
    first.resolve({ data: details('r1', 'ТПА-материал') })
    await flushPromises()
    expect(w.text()).toContain('ТПА-без')
    expect(w.text()).not.toContain('ТПА-материал')
  })

  it('причину закрыли до ответа — детали не появляются', async () => {
    const pending = deferred()
    reportsApi.getDowntimeDetails.mockReturnValueOnce(pending.promise)
    const w = await open()
    await clickReason(w, 'Нет материала')
    await clickReason(w, 'Нет материала')
    pending.resolve({ data: details('r1', 'ТПА-материал') })
    await flushPromises()
    expect(w.text()).not.toContain('ТПА-материал')
  })

  it('ошибка деталей — сообщение и «Повторить»', async () => {
    reportsApi.getDowntimeDetails.mockRejectedValueOnce(new Error('x'))
    const w = await open()
    await clickReason(w, 'Нет материала')
    expect(w.text()).toContain('Не удалось загрузить простои')
    await click(w, 'retry-details')
    expect(reportsApi.getDowntimeDetails).toHaveBeenCalledTimes(2)
    expect(w.text()).toContain('ТПА-материал')
    expect(w.text()).not.toContain('Не удалось загрузить простои')
  })

  it('«Сформировать» закрывает детали и заменяет адрес без новой записи в истории', async () => {
    const w = await open()
    await clickReason(w, 'Нет материала')
    router.replace.mockClear()
    await click(w, 'load-report')
    expect(w.text()).not.toContain('ТПА-материал')
    expect(router.replace).toHaveBeenCalledTimes(1)
    expect(router.replace).toHaveBeenCalledWith({ query: defaults() })
    expect(router.push).not.toHaveBeenCalled()
  })

  it('ошибка сводки — прежние числа не показаны', async () => {
    const w = await open()
    reportsApi.getDowntimes.mockRejectedValueOnce(new Error('x'))
    await click(w, 'load-report')
    expect(w.text()).not.toContain('Всего')
    expect(w.text()).not.toContain('Нет материала')
    expect(w.text()).not.toContain('Нет простоев за период')
    expect(ElMessage.error).toHaveBeenCalled()
  })

  it('фильтры изменены без «Сформировать»: пометка, детали и ссылка в журнал — по сформированному отчёту', async () => {
    const w = await open()
    expect(w.find('[data-test="stale-hint"]').exists()).toBe(false)
    w.vm.dateRange = ['2026-01-01', '2026-01-02']
    w.vm.selectedImmIds = ['1']
    await nextTick()
    expect(w.find('[data-test="stale-hint"]').exists()).toBe(true)

    await clickReason(w, 'Причина не указана')
    expect(reportsApi.getDowntimeDetails).toHaveBeenLastCalledWith({ ...defaults(), asOf: ASOF, withoutReason: true })
    const { dateFrom, dateTo } = defaults()
    expect(w.findComponent(RouterLinkStub).props('to').query)
      .toEqual({ dateFrom, dateTo, immId: '1', withoutReason: 'true' })
  })

  it.each([
    ['очищенный период', w => { w.vm.dateRange = null }],
    ['пустой выбор ТПА', w => { w.vm.selectedImmIds = [] }]
  ])('%s — «Сформировать» и «Excel» недоступны', async (_, change) => {
    const w = await open()
    change(w)
    await nextTick()
    expect(disabled(w, 'load-report')).toBe(true)
    expect(disabled(w, 'export-excel')).toBe(true)
  })

  it('размонтирование до списка ТПА: адрес не меняется, отчёт не запрашивается', async () => {
    const pending = deferred()
    immApi.getList.mockReturnValueOnce(pending.promise)
    const w = mountView()
    w.unmount()
    pending.resolve({ data: imms })
    await flushPromises()
    expect(router.replace).not.toHaveBeenCalled()
    expect(reportsApi.getDowntimes).not.toHaveBeenCalled()
  })

  // Пока грузится чанк следующей страницы, компонент ещё смонтирован: replace отменил бы переход
  it('переход начат до списка ТПА: адрес не меняется, отчёт не запрашивается', async () => {
    const pending = deferred()
    immApi.getList.mockReturnValueOnce(pending.promise)
    mountView()
    expect(leaveGuard()).toBeUndefined() // переход не отменяется
    pending.resolve({ data: imms })
    await flushPromises()
    expect(router.replace).not.toHaveBeenCalled()
    expect(reportsApi.getDowntimes).not.toHaveBeenCalled()
  })

  it('фильтр по литейщикам: запросы, адрес и пояснение', async () => {
    const w = await open()
    expect(w.find('[data-test="operator-note"]').exists()).toBe(false)
    w.vm.selectedOperators = ['none', 'o2']
    await nextTick()
    expect(w.find('[data-test="stale-hint"]').exists()).toBe(true)
    await click(w, 'load-report')

    const operators = { operatorIds: ['o2'], withoutOperator: true }
    expect(reportsApi.getDowntimes).toHaveBeenLastCalledWith({ ...defaults(), ...operators })
    expect(router.replace).toHaveBeenLastCalledWith({ query: { ...defaults(), operatorIds: ['o2'], withoutOperator: 'true' } })
    expect(w.find('[data-test="operator-note"]').exists()).toBe(true)
    await clickReason(w, 'Нет материала')
    expect(reportsApi.getDowntimeDetails).toHaveBeenLastCalledWith({ ...defaults(), ...operators, asOf: ASOF, reasonId: 'r1' })
  })

  it('литейщики и раскрытая причина берутся из адреса; закрытие причины убирает её из адреса', async () => {
    route.query = { operatorIds: ['o1', 'чужой'], withoutOperator: 'true', reason: 'r1' }
    const w = await open()
    expect(w.vm.selectedOperators).toEqual(['none', 'o1'])
    expect(w.text()).toContain('ТПА-материал')
    const query = { ...defaults(), operatorIds: ['o1'], withoutOperator: 'true' }
    expect(router.replace.mock.calls).toEqual([[{ query: { ...query, reason: 'r1' } }]])

    await clickReason(w, 'Нет материала')
    expect(router.replace).toHaveBeenLastCalledWith({ query })
  })

  it('причины из адреса в отчёте больше нет — она убирается из адреса', async () => {
    route.query = { reason: 'нет такой' }
    await open()
    expect(router.replace.mock.calls).toEqual([[{ query: defaults() }]])
  })

  it('«Excel» выгружает с фильтрами формы', async () => {
    const w = await open()
    w.vm.selectedImmIds = ['2']
    await nextTick()
    window.URL.createObjectURL = vi.fn(() => 'blob:x')
    window.URL.revokeObjectURL = vi.fn()
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {})
    await click(w, 'export-excel')
    expect(reportsApi.exportExcel).toHaveBeenCalledWith({ reportType: 'downtimes', ...defaults(), immIds: ['2'] })
  })
})
