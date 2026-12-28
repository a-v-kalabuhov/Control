// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus, { ElMessage } from 'element-plus'
import { nextTick } from 'vue'
import dayjs from 'dayjs'

vi.mock('vue-router', () => ({ useRouter: () => ({ push: vi.fn() }) }))
vi.mock('@/api/reports', () => ({ reportsApi: { getMaterials: vi.fn(), exportExcel: vi.fn() } }))
vi.mock('@/api/tasks', () => ({ tasksApi: { getById: vi.fn() } }))
vi.mock('@/views/tasks/TaskDetailModal.vue', () => ({
  default: {
    name: 'TaskDetailModal',
    props: { modelValue: Boolean, task: Object, readonly: Boolean },
    template: '<div />'
  }
}))

const { reportsApi } = await import('@/api/reports')
const { tasksApi } = await import('@/api/tasks')
const { default: MaterialConsumptionReportView } = await import('../MaterialConsumptionReportView.vue')

const FOOTNOTE = 'Расход при наладке и при работе без задания не учитывается'

const amounts = {
  planGrams: 1000000, factGrams: 760200, preliminaryGrams: 0, deviationGrams: -239800, deviationPercent: -24
}
const report = (overrides = {}) => ({
  groups: [{
    type: 'plastic',
    total: amounts,
    materials: [{ materialId: 'm1', name: 'ПП Бален', article: 'PP-1', isActive: true, ...amounts }]
  }],
  deviations: [],
  unclosedShiftCount: 2,
  warnings: [],
  ...overrides
})
const warning = { taskId: 't1', immName: 'ТПА-3', productFullArticle: 'Крышка', kind: 'noRecipe' }

const defaultParams = () => ({
  dateFrom: dayjs().subtract(6, 'day').format('YYYY-MM-DD'),
  dateTo: dayjs().format('YYYY-MM-DD')
})

function mountView(options = {}) {
  return mount(MaterialConsumptionReportView, {
    global: {
      plugins: [ElementPlus],
      // Иконки регистрируются глобально в main.js
      components: { Download: { template: '<i />' } },
      stubs: { 'el-date-picker': true },
      ...options
    }
  })
}

const button = (w, name) => w.find(`[data-test="${name}"]`)
const tables = (w) => [
  w.findComponent({ name: 'MaterialConsumptionTable' }),
  w.findComponent({ name: 'MaterialDeviationTable' })
]
const openTask = async (w, id) => {
  w.findComponent({ name: 'MaterialDeviationTable' }).vm.$emit('open-task', id)
  await nextTick()
}
const modal = (w) => w.findComponent({ name: 'TaskDetailModal' })

describe('MaterialConsumptionReportView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    reportsApi.getMaterials.mockResolvedValue({ data: report() })
  })

  it('при открытии запрашивает последние 7 дней и показывает обе части и сноску', async () => {
    const w = mountView()
    await flushPromises()

    expect(reportsApi.getMaterials).toHaveBeenCalledWith(defaultParams())
    const [consumption, deviation] = tables(w)
    expect(consumption.exists()).toBe(true)
    expect(deviation.exists()).toBe(true)
    expect(deviation.props('unclosedShiftCount')).toBe(2)
    const text = w.text()
    expect(text.indexOf('Расход за период')).toBeLessThan(text.indexOf('Отклонение от нормы'))
    expect(text).toContain(FOOTNOTE)
    expect(text).not.toContain('Нет данных за период')
  })

  it('без материалов — «Нет данных за период», таблиц нет, предупреждения остаются', async () => {
    reportsApi.getMaterials.mockResolvedValue({ data: report({ groups: [], warnings: [warning] }) })
    const w = mountView()
    await flushPromises()

    expect(w.text()).toContain('Нет данных за период')
    for (const table of tables(w)) expect(table.exists()).toBe(false)
    expect(w.findAll('[data-test="material-warnings"]')).toHaveLength(1)
  })

  it('ошибка загрузки убирает прежний отчёт и не выдаёт его за пустой', async () => {
    const error = vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
    const w = mountView()
    await flushPromises()

    reportsApi.getMaterials.mockRejectedValueOnce(new Error('500'))
    await button(w, 'load-report').trigger('click')
    await flushPromises()

    expect(error).toHaveBeenCalledWith('Ошибка загрузки отчёта')
    for (const table of tables(w)) expect(table.exists()).toBe(false)
    expect(w.text()).not.toContain('Нет данных за период')
  })

  it('после смены периода отчёт помечен устаревшим до повторного формирования', async () => {
    const w = mountView()
    await flushPromises()
    expect(w.find('[data-test="stale-hint"]').exists()).toBe(false)

    w.vm.dateRange = ['2026-12-01', '2026-12-03']
    await nextTick()
    expect(w.find('[data-test="stale-hint"]').exists()).toBe(true)

    await button(w, 'load-report').trigger('click')
    await flushPromises()
    expect(reportsApi.getMaterials).toHaveBeenLastCalledWith({ dateFrom: '2026-12-01', dateTo: '2026-12-03' })
    expect(w.find('[data-test="stale-hint"]').exists()).toBe(false)
  })

  it('с очищенным периодом «Сформировать» и «Excel» недоступны, ошибок рендера нет', async () => {
    const errorHandler = vi.fn()
    const w = mountView({ config: { errorHandler } })
    await flushPromises()

    w.vm.dateRange = null
    await nextTick()

    expect(button(w, 'load-report').attributes('disabled')).toBeDefined()
    expect(button(w, 'export-excel').attributes('disabled')).toBeDefined()
    expect(errorHandler).not.toHaveBeenCalled()
  })

  it('«Excel» выгружает отчёт за выбранный период', async () => {
    reportsApi.exportExcel.mockResolvedValue({ data: new Blob() })
    window.URL.createObjectURL = vi.fn(() => 'blob:x')
    window.URL.revokeObjectURL = vi.fn()
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {})
    const w = mountView()
    await flushPromises()

    await button(w, 'export-excel').trigger('click')
    await flushPromises()

    expect(reportsApi.exportExcel).toHaveBeenCalledWith({ reportType: 'materials', ...defaultParams() })
  })

  it.each(['MaterialDeviationTable', 'MaterialReportWarnings'])(
    'open-task из %s открывает задание только для чтения', async (source) => {
      reportsApi.getMaterials.mockResolvedValue({ data: report({ warnings: [warning] }) })
      tasksApi.getById.mockResolvedValue({ data: { id: 't1' } })
      const w = mountView()
      await flushPromises()

      w.findComponent({ name: source }).vm.$emit('open-task', 't1')
      await flushPromises()

      expect(tasksApi.getById).toHaveBeenCalledWith('t1')
      expect(modal(w).props()).toMatchObject({ modelValue: true, readonly: true, task: { id: 't1' } })
    })

  it('из двух быстрых кликов открывается последнее выбранное задание', async () => {
    let resolveFirst
    tasksApi.getById
      .mockReturnValueOnce(new Promise(resolve => { resolveFirst = resolve }))
      .mockResolvedValueOnce({ data: { id: 't2' } })
    const w = mountView()
    await flushPromises()

    await openTask(w, 't1')
    await openTask(w, 't2')
    await flushPromises()
    resolveFirst({ data: { id: 't1' } })
    await flushPromises()

    expect(modal(w).props('task')).toEqual({ id: 't2' })
    expect(modal(w).props('modelValue')).toBe(true)
  })

  it('ошибка загрузки задания — сообщение, окно не открывается', async () => {
    const error = vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
    tasksApi.getById.mockRejectedValue(new Error('404'))
    const w = mountView()
    await flushPromises()

    await openTask(w, 't1')
    await flushPromises()

    expect(error).toHaveBeenCalledWith('Ошибка загрузки задания')
    expect(modal(w).props('modelValue')).toBe(false)
  })
})
