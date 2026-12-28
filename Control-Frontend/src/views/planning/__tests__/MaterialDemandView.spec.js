// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus, { ElMessage } from 'element-plus'
import { nextTick } from 'vue'

vi.mock('@/api/planning', () => ({ planningApi: { getMaterialDemand: vi.fn(), exportMaterialDemand: vi.fn() } }))
vi.mock('@/api/tasks', () => ({ tasksApi: { getById: vi.fn() } }))
vi.mock('@/utils/downloadBlob', () => ({ downloadBlob: vi.fn() }))
vi.mock('@/views/tasks/TaskDetailModal.vue', () => ({
  default: { name: 'TaskDetailModal', props: { modelValue: Boolean, task: Object, readonly: Boolean }, template: '<div />' }
}))

const { planningApi } = await import('@/api/planning')
const { tasksApi } = await import('@/api/tasks')
const { downloadBlob } = await import('@/utils/downloadBlob')
const { default: MaterialDemandView } = await import('../MaterialDemandView.vue')

const material = {
  materialId: 'm1', name: 'ПП Бален', article: 'PP-1', isActive: true, grams: [1000, 2500], totalGrams: 3500
}
const groups = [{ type: 'plastic', total: { grams: [1000, 2500], totalGrams: 3500 }, materials: [material] }]
const demand = (overrides = {}) => ({
  dateFrom: '2026-12-28',
  dateTo: '2027-01-03',
  now: '2026-12-28T13:37:20',
  columns: [
    { shiftDate: '2026-12-28', shiftNumber: 1, startAt: '2026-12-28T08:00:00', endAt: '2026-12-28T20:00:00', isCurrent: true },
    { shiftDate: '2026-12-28', shiftNumber: 2, startAt: '2026-12-28T20:00:00', endAt: '2026-12-29T08:00:00', isCurrent: false }
  ],
  groups,
  imms: [{ immId: 'i1', immName: 'ТПА-1', groups }],
  warnings: [],
  ...overrides
})

async function mountView() {
  const wrapper = mount(MaterialDemandView, {
    global: {
      plugins: [ElementPlus],
      components: { Download: { template: '<i />' } },
      stubs: { 'el-date-picker': true }
    }
  })
  await flushPromises()
  return wrapper
}
const find = (w, name) => w.find(`[data-test="${name}"]`)

describe('MaterialDemandView', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    planningApi.getMaterialDemand.mockResolvedValue({ data: demand() })
  })

  it('при открытии период определяет сервер, столбцы — даты, у идущей смены время начала счёта', async () => {
    const w = await mountView()

    expect(planningApi.getMaterialDemand).toHaveBeenCalledWith({})
    expect(w.vm.dateRange).toEqual(['2026-12-28', '2027-01-03'])
    expect(find(w, 'stale-hint').exists()).toBe(false)
    expect(w.text()).toContain('28.12.2026 (с\u00a013:37)')
    expect(w.text()).toContain('3,5')
    expect(w.text()).toContain('без складских остатков')
  })

  it('переключает столбцы на смены и строки на ТПА без нового запроса', async () => {
    const w = await mountView()

    w.vm.columnMode = 'shift'
    w.vm.rowMode = 'imm'
    await flushPromises()

    expect(w.text()).toContain('Смена 1, 08:00–20:00 (с\u00a013:37)')
    expect(w.text()).toContain('2,5')
    expect(w.text()).toContain('ТПА-1')
    expect(w.text()).toContain('Все ТПА')
    expect(planningApi.getMaterialDemand).toHaveBeenCalledTimes(1)
  })

  it('после смены периода таблица устарела, выгрузка недоступна до формирования', async () => {
    const w = await mountView()

    w.vm.dateRange = ['2026-12-29', '2026-12-30']
    await nextTick()
    expect(find(w, 'stale-hint').exists()).toBe(true)
    expect(find(w, 'export-pdf').attributes('disabled')).toBeDefined()

    planningApi.getMaterialDemand.mockResolvedValue({ data: demand({ dateFrom: '2026-12-29', dateTo: '2026-12-30' }) })
    await find(w, 'load').trigger('click')
    await flushPromises()
    expect(planningApi.getMaterialDemand).toHaveBeenLastCalledWith({ dateFrom: '2026-12-29', dateTo: '2026-12-30' })
    expect(find(w, 'stale-hint').exists()).toBe(false)
  })

  it.each([
    [{ columns: [], groups: [], imms: [] }, 'Все смены периода прошли'],
    [{ groups: [], imms: [] }, 'потребности в сырье нет']
  ])('пустой период объясняется', async (overrides, text) => {
    planningApi.getMaterialDemand.mockResolvedValue({ data: demand(overrides) })

    expect((await mountView()).text()).toContain(text)
  })

  it.each([['excel', 'xlsx'], ['pdf', 'pdf']])('выгружает %s за показанный период', async (type, extension) => {
    const blob = new Blob()
    planningApi.exportMaterialDemand.mockResolvedValue({ data: blob })
    const w = await mountView()

    await find(w, `export-${type}`).trigger('click')
    await flushPromises()

    expect(planningApi.exportMaterialDemand).toHaveBeenCalledWith(type, { dateFrom: '2026-12-28', dateTo: '2027-01-03' })
    expect(downloadBlob).toHaveBeenCalledWith(blob, `material-demand-2026-12-28-2027-01-03.${extension}`)
  })

  it('показывает причину отказа сервера', async () => {
    const error = vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
    planningApi.getMaterialDemand.mockRejectedValue({ response: { status: 400, data: 'Период не может быть длиннее 62 суток' } })

    await mountView()

    expect(error).toHaveBeenCalledWith('Период не может быть длиннее 62 суток')
  })

  it('предупреждение открывает задание только для чтения', async () => {
    planningApi.getMaterialDemand.mockResolvedValue({ data: demand({
      warnings: [{ kind: 'overdueNotIssued', taskId: 't1', immName: 'ТПА-1', productFullArticle: 'Крышка' }]
    }) })
    tasksApi.getById.mockResolvedValue({ data: { id: 't1' } })
    const w = await mountView()
    expect(w.text()).toContain('задание не выдано')

    await find(w, 'warnings-toggle').trigger('click')
    await find(w, 'warning-item').trigger('click')
    await flushPromises()

    expect(w.findComponent({ name: 'TaskDetailModal' }).props())
      .toMatchObject({ modelValue: true, readonly: true, task: { id: 't1' } })
  })
})
