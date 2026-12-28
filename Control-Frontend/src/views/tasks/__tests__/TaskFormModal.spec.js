// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus, { ElMessage, ElMessageBox } from 'element-plus'
import { createPinia, setActivePinia } from 'pinia'
import TaskFormModal from '../TaskFormModal.vue'

vi.mock('@/api/imm', () => ({
  immApi: { getList: vi.fn(() => Promise.resolve({ data: [] })) }
}))
vi.mock('@/api/molds', () => ({
  moldsApi: {
    getList: vi.fn(() => Promise.resolve({ data: [
      { id: 'mold-1', name: 'Форма 1', cavities: 4, isActive: true, productTypeId: 'pt-X', productTypeArticle: 'ART-X' },
      { id: 'mold-2', name: 'Форма 2', cavities: 2, isActive: true, productTypeId: 'pt-Y' }
    ] }))
  }
}))
vi.mock('@/api/personnel', () => ({
  personnelApi: { getList: vi.fn(() => Promise.resolve({ data: [] })) }
}))
vi.mock('@/api/tasks', () => ({
  tasksApi: {
    create: vi.fn(() => Promise.resolve({ data: {} })),
    update: vi.fn(() => Promise.resolve({ data: {} })),
    setPersonnel: vi.fn(() => Promise.resolve({ data: {} }))
  }
}))
vi.mock('@/api/orders', () => ({
  ordersApi: {
    getList: vi.fn(() => Promise.resolve({ data: [
      { id: 'order-1', number: 'ORD-1' }
    ] })),
    getById: vi.fn(() => Promise.resolve({ data: { tasks: [] } })),
    setTaskOrder: vi.fn(() => Promise.resolve({ data: {} }))
  }
}))
vi.mock('@/api/productTypes', () => ({
  productTypesApi: {
    getList: vi.fn(() => Promise.resolve({ data: [
      { id: 'pt-X', article: 'ART-X', name: 'Тип X', isActive: true, packagingUnit: 24, products: [
        { id: 'p-X0', article: '0', fullArticle: 'ART-X.0', name: 'По умолчанию', isActive: true, partWeightGrams: 10, runnerWeightGrams: 3.25, plannedInjectionCycleSeconds: 20 }
      ] },
      { id: 'pt-Y', article: 'ART-Y', name: 'Тип Y', isActive: true, packagingUnit: 12, products: [
        { id: 'p-Y0', article: '0', fullArticle: 'ART-Y.0', name: 'По умолчанию', isActive: true, partWeightGrams: 11, plannedInjectionCycleSeconds: 21 },
        { id: 'p-YB', article: 'BLK', fullArticle: 'ART-Y.BLK', name: 'Чёрный', isActive: true, partWeightGrams: 12.5, plannedInjectionCycleSeconds: 25 },
        { id: 'p-YW', article: 'WHT', fullArticle: 'ART-Y.WHT', name: 'Белый', isActive: false, partWeightGrams: 13, plannedInjectionCycleSeconds: 26 }
      ] }
    ] }))
  }
}))
vi.mock('@/api/planning', () => ({
  planningApi: { getConflicts: vi.fn(() => Promise.resolve({ data: { taskCount: 0, planCount: 0, deviationCount: 0, items: [] } })) }
}))
vi.mock('@/api/settings', () => ({
  settingsApi: {
    getPlanningDefaults: vi.fn(() => Promise.resolve({ data: {
      setupMinutes: 30, releaseBufferFixedMinutes: 10, releaseBufferPercent: 10, updatedAt: null
    } }))
  }
}))

import { immApi } from '@/api/imm'
import { moldsApi } from '@/api/molds'
import { tasksApi } from '@/api/tasks'
import { ordersApi } from '@/api/orders'
import { productTypesApi } from '@/api/productTypes'
import { settingsApi } from '@/api/settings'

function mountModal(props = {}) {
  setActivePinia(createPinia())
  return mount(TaskFormModal, {
    props: { modelValue: true, task: null, ...props },
    global: {
      plugins: [ElementPlus]
    }
  })
}

describe('TaskFormModal — разметка', () => {
  it('располагает поля в две колонки в заданном порядке, а примечание — на всю ширину', async () => {
    const wrapper = mountModal()
    await flushPromises()

    const grid = wrapper.get('.grid.grid-cols-2')
    const items = grid.findAllComponents({ name: 'ElFormItem' })
      .filter(item => item.props('label'))

    expect(items.map(item => item.props('label'))).toEqual([
      'Заказ', 'Изделие',
      'Пресс-форма', 'План (шт.)',
      'Плановая дата', 'Начало наладки',
      'ТПА', 'Наладчик',
      'Рабочий режим', 'Гнёзда',
      'Вес детали, г', 'Вес литника, г', 'Тарная единица, шт.',
      'Полный цикл, с', 'Цикл литья, с',
      'Норматив наладки, мин', 'Буфер выпуска',
      'Примечание'
    ])
    expect(items.at(-1).classes()).toContain('col-span-2')
    expect(grid.classes()).toContain('items-start')
    const preview = wrapper.get('[data-test="plan-preview"]')
    expect(preview.classes()).toContain('col-span-2')
    expect(preview.element.closest('.el-form-item')).toBeNull()
  })

  it('не показывает лишние подсказки и выводит короткое пояснение начала наладки', async () => {
    const wrapper = mountModal()
    await flushPromises()
    const text = wrapper.text()

    expect(text).not.toContain('Рабочее значение задания')
    expect(text).not.toContain('Необязательно; копируется из типа изделия')
    expect(text).not.toContain('Необязательно — нужен для анализа стабильности')
    expect(text).not.toContain('Необязательно. Пусто — задание начинается с начала смены')
    expect(text).toContain('Пусто - наладка с начала смены')
  })

  it('показывает вес литника выбранного изделия', async () => {
    const wrapper = mountModal()
    await flushPromises()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    await flushPromises()

    expect(wrapper.text()).toContain('Вес литника: 3.25 г')
  })
})

describe('TaskFormModal — заказ', () => {
  beforeEach(() => vi.clearAllMocks())

  it('при выборе ПФ с одним изделием подставляет его без загрузки заказов', async () => {
    const wrapper = mountModal()
    await flushPromises()

    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    await flushPromises()

    expect(wrapper.vm.form.productId).toBe('p-X0')
    expect(ordersApi.getList).not.toHaveBeenCalled()
  })

  it('при выборе ПФ с несколькими изделиями изделие не подставляется, заказ доступен', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-2'
    await flushPromises()

    expect(wrapper.vm.form.productId).toBeNull()
    // Доступны активные изделия всех типов; архивного p-YW среди опций нет.
    expect(wrapper.vm.productOptions.map(p => p.id)).toEqual(['p-X0', 'p-Y0', 'p-YB'])
    expect(ordersApi.getList).not.toHaveBeenCalled()
    const orderSelect = wrapper.findAllComponents({ name: 'ElSelect' }).find(s => s.props('placeholder') === 'Выберите заказ')
    expect(orderSelect.props('disabled')).toBe(false)
  })

  it('при создании: пустой общий список заказов имеет нейтральный текст', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    await flushPromises()

    expect(wrapper.vm.orderNoDataText).toBe('Нет активных заказов')
  })

  it('при редактировании: пустой список заказов называет изделие задания', async () => {
    const task = { id: 'task-1', immId: 'imm-1', moldId: 'mold-1', productId: 'p-X0', planQuantity: 10, status: 'Planned' }
    const wrapper = mountModal({ task })
    await flushPromises()

    expect(wrapper.vm.orderNoDataText).toBe('Нет активных заказов на изделие ART-X.0')
  })

  it('изделие не выбрано — нейтральный текст', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-2'
    await flushPromises()

    expect(wrapper.vm.orderNoDataText).toBe('Нет активных заказов')
  })

  it('при выбранном изделии список ПФ ограничен его типом', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.productId = 'p-X0'
    await flushPromises()

    expect(wrapper.vm.availableMolds.map(mold => mold.id)).toEqual(['mold-1'])
    expect(wrapper.vm.form.moldId).toBe('mold-1')
  })

  it('при создании задания передаёт productId в tasksApi.create', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    wrapper.vm.form.immId = 'imm-1'
    wrapper.vm.form.planQuantity = 10
    wrapper.vm.form.plannedFullCycleSeconds = 60
    wrapper.vm.form.plannedDate = '2099-01-01'
    await flushPromises()

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(tasksApi.create).toHaveBeenCalledWith(expect.objectContaining({ productId: 'p-X0' }))
  })

  it('после создания с конфликтами — предупреждение с числом конфликтов', async () => {
    const { planningApi } = await import('@/api/planning')
    tasksApi.create.mockResolvedValueOnce({ data: { id: 'new-1' } })
    planningApi.getConflicts.mockResolvedValueOnce({ data: { taskCount: 2, planCount: 1, deviationCount: 0, items: [
      { kind: 'Plan', resource: 'Imm', overlapSeconds: 600, task: { id: 'new-1' }, other: { id: 'x' } }] } })
    const warning = vi.spyOn(ElMessage, 'warning')

    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    wrapper.vm.form.immId = 'imm-1'
    wrapper.vm.form.planQuantity = 10
    wrapper.vm.form.plannedFullCycleSeconds = 60
    wrapper.vm.form.plannedDate = '2099-01-01'
    await flushPromises()

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(warning).toHaveBeenCalledWith(expect.stringContaining('Конфликтов: 1'))
    warning.mockRestore()
  })

  it('конфликты не обновились — обычное сообщение об успехе, без предупреждения', async () => {
    const { planningApi } = await import('@/api/planning')
    tasksApi.create.mockResolvedValueOnce({ data: { id: 'new-1' } })
    planningApi.getConflicts.mockRejectedValueOnce(new Error('net'))
    const warning = vi.spyOn(ElMessage, 'warning')
    const success = vi.spyOn(ElMessage, 'success')

    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    wrapper.vm.form.immId = 'imm-1'
    wrapper.vm.form.planQuantity = 10
    wrapper.vm.form.plannedFullCycleSeconds = 60
    wrapper.vm.form.plannedDate = '2099-01-01'
    await flushPromises()

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(warning).not.toHaveBeenCalled()
    expect(success).toHaveBeenCalledWith(expect.stringContaining('Задание создано'))
    warning.mockRestore()
    success.mockRestore()
  })

  it('без изделия форма не отправляется', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-2'
    wrapper.vm.form.immId = 'imm-1'
    wrapper.vm.form.planQuantity = 10
    wrapper.vm.form.plannedFullCycleSeconds = 60
    wrapper.vm.form.plannedDate = '2099-01-01'
    await flushPromises()

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(tasksApi.create).not.toHaveBeenCalled()
  })

  it('при создании задания передаёт orderId в tasksApi.create', async () => {
    moldsApi.getList.mockResolvedValueOnce({ data: [
      { id: 'mold-1', name: 'Форма 1', cavities: 4, isActive: true, productTypeId: 'pt-X', productTypeArticle: 'ART-X' }
    ] })

    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    wrapper.vm.form.immId = 'imm-1'
    wrapper.vm.form.planQuantity = 10
    wrapper.vm.form.plannedFullCycleSeconds = 60
    wrapper.vm.form.plannedDate = '2099-01-01'
    await flushPromises()
    wrapper.vm.form.orderId = 'order-1'

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(tasksApi.create).toHaveBeenCalledWith(
      expect.objectContaining({ orderId: 'order-1' })
    )
  })

  it('при редактировании — если orderId изменился, вызывает ordersApi.setTaskOrder', async () => {
    const task = {
      id: 'task-1', immId: 'imm-1', moldId: 'mold-1', productId: 'p-X0', personnelId: '',
      planQuantity: 10, plannedDate: '2026-10-20', plannedSetupStartTime: null, note: '', orderId: null,
      plannedFullCycleSeconds: 60
    }
    const wrapper = mountModal({ task })
    await wrapper.vm.loadMolds()
    await flushPromises()

    wrapper.vm.form.orderId = 'order-1'
    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(ordersApi.setTaskOrder).toHaveBeenCalledWith('task-1', 'order-1')
  })

  it('в режиме редактирования сама открывает форму и без ручного loadMolds подгружает заказы по изделию задания', async () => {
    const task = {
      id: 'task-2', immId: 'imm-1', moldId: 'mold-1', productId: 'p-X0', personnelId: '',
      planQuantity: 10, plannedDate: '2026-10-20', plannedSetupStartTime: null, note: '', orderId: null
    }

    // Никакого wrapper.vm.loadMolds() здесь — только открытие формы через prop `task`,
    // как это делает TasksView в реальном режиме редактирования.
    const wrapper = mountModal({ task })
    await flushPromises()

    expect(ordersApi.getList).toHaveBeenCalledWith({ status: 'Active', productId: 'p-X0' })
    expect(wrapper.vm.molds.length).toBeGreaterThan(0)
    expect(wrapper.vm.selectedProductTypeId).toBe('pt-X')
  })
})

describe('TaskFormModal — изделие (PZP-19)', () => {
  beforeEach(() => vi.clearAllMocks())

  const editTask = (over = {}) => ({
    id: 'task-p', status: 'Planned', immId: 'imm-1', moldId: 'mold-2', productId: 'p-Y0', orderId: null,
    personnelId: '', planQuantity: 10, plannedDate: '2026-10-20', plannedSetupStartTime: null, note: '',
    plannedFullCycleSeconds: 60, ...over
  })
  const productSelect = (w) => w.findAllComponents({ name: 'ElSelect' }).find(s => s.props('placeholder') === 'Выберите изделие')

  it('Planned без заказа: селект изделия активен', async () => {
    const wrapper = mountModal({ task: editTask() })
    await flushPromises()
    expect(wrapper.vm.isProductLocked).toBe(false)
    expect(productSelect(wrapper).props('disabled')).toBe(false)
  })

  it('Planned с заказом: селект изделия заблокирован', async () => {
    const wrapper = mountModal({ task: editTask({ orderId: 'order-1' }) })
    await flushPromises()
    expect(productSelect(wrapper).props('disabled')).toBe(true)
  })

  it('Issued: селект изделия заблокирован', async () => {
    const wrapper = mountModal({ task: editTask({ status: 'Issued', personnelId: 'adj-1' }) })
    await flushPromises()
    expect(productSelect(wrapper).props('disabled')).toBe(true)
  })

  it('архивное изделие задания остаётся в опциях под своим артикулом', async () => {
    const wrapper = mountModal({ task: editTask({ productId: 'p-YW', productFullArticle: 'ART-Y.WHT', productName: 'Белый' }) })
    await flushPromises()
    expect(wrapper.vm.productOptions.map(p => p.id)).toEqual(['p-Y0', 'p-YB', 'p-YW'])
    expect(wrapper.vm.productOptions.at(-1).fullArticle).toBe('ART-Y.WHT')
  })

  it('при редактировании update получает productId', async () => {
    const wrapper = mountModal({ task: editTask() })
    await flushPromises()
    wrapper.vm.form.productId = 'p-YB'
    await wrapper.vm.handleSubmit()
    await flushPromises()
    expect(tasksApi.update).toHaveBeenCalledWith('task-p', expect.objectContaining({ productId: 'p-YB' }))
  })

  it('при редактировании изделие задания сохраняется в форме', async () => {
    const wrapper = mountModal({ task: editTask() })
    await flushPromises()
    expect(wrapper.vm.form.productId).toBe('p-Y0')
  })
})

describe('TaskFormModal — заблокированный заказ (lockedOrder)', () => {
  const lockedOrder = {
    id: 'order-9',
    number: 'ORD-9',
    productId: 'p-X0',
    productTypeId: 'pt-X',
    productFullArticle: 'ART-X.0'
  }

  beforeEach(() => vi.clearAllMocks())

  it('подставляет изделие заказа, блокирует селект изделия, ПФ — только типа изделия', async () => {
    const order = { id: 'order-1', number: 'ORD-1', productId: 'p-YB', productTypeId: 'pt-Y', productFullArticle: 'ART-Y.BLK' }
    const wrapper = mountModal({ lockedOrder: order })
    await flushPromises()

    expect(wrapper.vm.form.productId).toBe('p-YB')
    const sel = wrapper.findAllComponents({ name: 'ElSelect' }).find(s => s.props('placeholder') === 'Выберите изделие')
    expect(sel.props('disabled')).toBe(true)
    expect(wrapper.vm.availableMolds.map(m => m.id)).toEqual(['mold-2'])
    // выбор ПФ не меняет изделие заказа
    wrapper.vm.form.moldId = 'mold-2'
    await flushPromises()
    expect(wrapper.vm.form.productId).toBe('p-YB')
    expect(ordersApi.getList).not.toHaveBeenCalled()
  })

  it('автоматически выбирает первую ПФ и сохраняет изделие заказа в опциях', async () => {
    const wrapper = mountModal({ lockedOrder })
    await flushPromises()

    expect(wrapper.vm.form.moldId).toBe('mold-1')
    const option = wrapper.vm.productOptions.find(p => p.id === lockedOrder.productId)
    expect(option).toBeTruthy()
    expect(option.fullArticle).toBe(lockedOrder.productFullArticle)
  })

  it('подставляет заказ в форму и не запрашивает список заказов', async () => {
    const wrapper = mountModal({ lockedOrder })
    await flushPromises()

    expect(wrapper.vm.form.orderId).toBe('order-9')
    expect(ordersApi.getList).not.toHaveBeenCalled()
  })

  it('блокирует поле «Заказ» и показывает в нём номер заказа', async () => {
    const wrapper = mountModal({ lockedOrder })
    await flushPromises()

    // Element Plus (текущая версия) не пишет value/placeholder заказа в атрибуты
    // нативного <input> — отображаемый текст рендерится в соседнем
    // .el-select__placeholder <span>, а сам <input> остаётся пустым. Поэтому вместо
    // поиска input по placeholder="Выберите заказ" (как было в плане) проверяем
    // блокировку и отображаемый текст через обёртку .el-select__wrapper.is-disabled —
    // disabled-селект, показывающий номер заказа (селект изделия тоже заблокирован).
    const orderSelect = wrapper.findAll('.el-select__wrapper.is-disabled').find(w => w.text().includes('ORD-9'))
    expect(orderSelect).toBeTruthy()
    expect(orderSelect.find('input').element.disabled).toBe(true)
  })

  it('оставляет в списке ПФ только пресс-формы с типом изделия заказа', async () => {
    const wrapper = mountModal({ lockedOrder })
    await flushPromises()

    // мок moldsApi отдаёт mold-1 (pt-X) и mold-2 (pt-Y)
    expect(wrapper.vm.availableMolds.map(m => m.id)).toEqual(['mold-1'])
  })

  it('при пустом списке ПФ объясняет, что нет форм с типом изделия заказа', async () => {
    const wrapper = mountModal({ lockedOrder })
    await flushPromises()

    expect(wrapper.vm.moldNoDataText).toBe('Нет активных пресс-форм для изделия ART-X.0')
  })

  it('при пустом списке ПФ без артикула заказа не выводит пустое место', async () => {
    const wrapper = mountModal({ lockedOrder: { ...lockedOrder, productFullArticle: null } })
    await flushPromises()

    expect(wrapper.vm.moldNoDataText).toBe('Нет активных пресс-форм для изделия заказа')
  })

  it('при выборе ПФ не сбрасывает orderId и не грузит заказы', async () => {
    const wrapper = mountModal({ lockedOrder })
    await flushPromises()

    wrapper.vm.form.moldId = 'mold-1'
    await flushPromises()

    expect(wrapper.vm.form.orderId).toBe('order-9')
    expect(ordersApi.getList).not.toHaveBeenCalled()

    // selectedProductTypeId здесь truthy (moldId выбран), поэтому эта проверка
    // изолированно подтверждает именно ветку !!lockedOrder в :disabled, а не
    // побочный эффект !selectedProductTypeId (см. следующий тест).
    const orderSelect = wrapper.find('.el-select__wrapper.is-disabled')
    expect(orderSelect.exists()).toBe(true)
  })

  it('без пропа список ПФ остаётся полным', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    await flushPromises()

    expect(wrapper.vm.availableMolds.map(m => m.id)).toEqual(['mold-1', 'mold-2'])
    // без заказа — стандартный текст Element Plus
    expect(wrapper.vm.moldNoDataText).toBeUndefined()
  })

  it('без пропа lockedOrder: поле «Заказ» активно после выбора ПФ', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    await flushPromises()

    expect(wrapper.vm.selectedProductTypeId).toBe('pt-X')
    expect(wrapper.find('.el-select__wrapper.is-disabled').exists()).toBe(false)
  })

  it('создаёт задание с orderId заказа', async () => {
    const wrapper = mountModal({ lockedOrder })
    await flushPromises()

    wrapper.vm.form.immId = 'imm-1'
    wrapper.vm.form.moldId = 'mold-1'
    wrapper.vm.form.planQuantity = 10
    wrapper.vm.form.plannedFullCycleSeconds = 60
    wrapper.vm.form.plannedDate = '2099-01-01'
    await flushPromises()

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(tasksApi.create).toHaveBeenCalledWith(
      expect.objectContaining({ orderId: 'order-9', moldId: 'mold-1' })
    )
  })
})

describe('TaskFormModal — рабочий режим и эталоны цикла', () => {
  beforeEach(() => vi.clearAllMocks())

  it('по умолчанию режим «автомат»', async () => {
    const wrapper = mountModal()
    await flushPromises()

    expect(wrapper.vm.form.workMode).toBe('Auto')
  })

  it('передаёт режим и эталоны в tasksApi.create', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    await flushPromises()
    wrapper.vm.form.immId = 'imm-1'
    wrapper.vm.form.planQuantity = 10
    wrapper.vm.form.workMode = 'SemiAuto'
    wrapper.vm.form.plannedFullCycleSeconds = 60
    wrapper.vm.form.plannedDate = '2099-01-01'
    wrapper.vm.form.plannedInjectionCycleSeconds = 25
    await flushPromises()

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(tasksApi.create).toHaveBeenCalledWith(
      expect.objectContaining({
        workMode: 'SemiAuto',
        plannedFullCycleSeconds: 60,
        plannedInjectionCycleSeconds: 25
      })
    )
  })

  it('не отправляет форму без эталона полного цикла', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.immId = 'imm-1'
    wrapper.vm.form.moldId = 'mold-1'
    wrapper.vm.form.planQuantity = 10
    wrapper.vm.form.plannedFullCycleSeconds = null
    await flushPromises()

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(tasksApi.create).not.toHaveBeenCalled()
  })

  it('не отправляет форму, если цикл литья больше полного цикла', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    await flushPromises()
    wrapper.vm.form.immId = 'imm-1'
    wrapper.vm.form.planQuantity = 10
    wrapper.vm.form.plannedFullCycleSeconds = 60
    wrapper.vm.form.plannedInjectionCycleSeconds = 61
    await flushPromises()

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(tasksApi.create).not.toHaveBeenCalled()
  })

  // Находка 3: бэкенд не требует эталон при редактировании legacy-заданий
  // (UpdateTask_LegacyTaskWithoutFullCycle_SavesWithoutRequiringCycle). Форма не
  // должна блокировать сохранение сильнее бэкенда — иначе менеджер не может
  // поправить старое задание, не выдумав цифру эталона.
  it('при редактировании legacy-задания (plannedFullCycleSeconds: null) сохраняет без заполнения эталона', async () => {
    const task = {
      id: 'task-legacy', immId: 'imm-1', moldId: 'mold-1', productId: 'p-X0', personnelId: '',
      planQuantity: 10, plannedDate: '2026-10-20', plannedSetupStartTime: null, note: '', orderId: null,
      plannedFullCycleSeconds: null
    }
    const wrapper = mountModal({ task })
    await flushPromises()

    expect(wrapper.vm.form.plannedFullCycleSeconds).toBeNull()

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(tasksApi.update).toHaveBeenCalledWith(
      'task-legacy',
      expect.objectContaining({ plannedFullCycleSeconds: null })
    )
  })

  it('при редактировании заполняет поля из задания', async () => {
    const task = {
      id: 'task-3', immId: 'imm-1', moldId: 'mold-1', personnelId: '',
      planQuantity: 10, plannedDate: '2026-10-20', plannedSetupStartTime: null, note: '', orderId: null,
      workMode: 'SemiAuto', plannedFullCycleSeconds: 90,
      plannedInjectionCycleSeconds: 30
    }
    const wrapper = mountModal({ task })
    await flushPromises()

    expect(wrapper.vm.form.workMode).toBe('SemiAuto')
    expect(wrapper.vm.form.plannedFullCycleSeconds).toBe(90)
    expect(wrapper.vm.form.plannedInjectionCycleSeconds).toBe(30)
  })
})

describe('TaskFormModal — вес детали (PZP-24)', () => {
  beforeEach(() => vi.clearAllMocks())

  it('при выборе изделия подставляет его вес и цикл литья', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-2'
    await flushPromises()

    wrapper.vm.form.productId = 'p-YB'
    await flushPromises()

    expect(wrapper.vm.form.partWeightGrams).toBe(12.5)
    expect(wrapper.vm.form.plannedInjectionCycleSeconds).toBe(25)
  })

  it('при открытии задания сохраняет его снапшоты, а не текущие значения изделия', async () => {
    const task = {
      id: 'task-weight', status: 'Planned', immId: 'imm-1', moldId: 'mold-1', productId: 'p-X0',
      planQuantity: 10, plannedDate: '2099-01-01', plannedFullCycleSeconds: 60,
      partWeightGrams: 18, plannedInjectionCycleSeconds: 30
    }
    const wrapper = mountModal({ task })
    await flushPromises()

    expect(wrapper.vm.form.partWeightGrams).toBe(18)
    expect(wrapper.vm.form.plannedInjectionCycleSeconds).toBe(30)
  })

  it('при смене изделия обновляет вес и цикл из нового изделия', async () => {
    const task = {
      id: 'task-weight', status: 'Planned', immId: 'imm-1', moldId: 'mold-2', productId: 'p-Y0', orderId: null,
      planQuantity: 10, plannedDate: '2099-01-01', plannedFullCycleSeconds: 60,
      partWeightGrams: 18, plannedInjectionCycleSeconds: 30
    }
    const wrapper = mountModal({ task })
    await flushPromises()

    wrapper.vm.form.productId = 'p-YB'
    await flushPromises()

    expect(wrapper.vm.form.partWeightGrams).toBe(12.5)
    expect(wrapper.vm.form.plannedInjectionCycleSeconds).toBe(25)
  })

  it('при возврате к исходному изделию восстанавливает снапшоты задания', async () => {
    const task = {
      id: 'task-weight', status: 'Planned', immId: 'imm-1', moldId: 'mold-2', productId: 'p-Y0', orderId: null,
      planQuantity: 10, plannedDate: '2099-01-01', plannedFullCycleSeconds: 60,
      partWeightGrams: 18, plannedInjectionCycleSeconds: 30
    }
    const wrapper = mountModal({ task })
    await flushPromises()
    wrapper.vm.form.productId = 'p-YB'
    await flushPromises()

    wrapper.vm.form.productId = 'p-Y0'
    await flushPromises()

    expect(wrapper.vm.form.partWeightGrams).toBe(18)
    expect(wrapper.vm.form.plannedInjectionCycleSeconds).toBe(30)
  })

  it('после автовыбора ПФ вес можно обнулить вручную', async () => {
    const wrapper = mountModal()
    await flushPromises()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    await flushPromises()
    wrapper.findComponent('[data-test="part-weight"]').vm.$emit('update:modelValue', 0)
    await flushPromises()

    expect(wrapper.vm.form.partWeightGrams).toBe(0)
    expect(wrapper.vm.form.plannedInjectionCycleSeconds).toBe(20)
  })

  it('очистка цикла литья отправляет явный clear-флаг', async () => {
    const task = {
      id: 'task-weight', status: 'Planned', immId: 'imm-1', moldId: 'mold-1', productId: 'p-X0', orderId: null,
      planQuantity: 10, plannedDate: '2099-01-01', plannedFullCycleSeconds: 60,
      partWeightGrams: 18, plannedInjectionCycleSeconds: 30
    }
    const wrapper = mountModal({ task })
    await flushPromises()
    wrapper.vm.form.plannedInjectionCycleSeconds = null

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(tasksApi.update).toHaveBeenCalledWith('task-weight', expect.objectContaining({
      plannedInjectionCycleSeconds: null, clearPlannedInjectionCycleSeconds: true
    }))
  })

  it('в закрытом задании доступен только вес', async () => {
    const task = {
      id: 'task-closed', status: 'Closed', immId: 'imm-1', moldId: 'mold-1', productId: 'p-X0',
      planQuantity: 10, plannedDate: '2026-10-20', plannedFullCycleSeconds: 60,
      partWeightGrams: 18, plannedInjectionCycleSeconds: 30
    }
    const wrapper = mountModal({ task })
    await flushPromises()

    expect(wrapper.vm.isWeightOnlyEdit).toBe(true)
    expect(wrapper.find('[data-test="part-weight"]').classes()).not.toContain('is-disabled')
    expect(wrapper.find('[data-test="plan-quantity"]').classes()).toContain('is-disabled')
    expect(wrapper.find('[data-test="buffer-fixed-minutes"]').classes()).toContain('is-disabled')
  })
})

describe('TaskFormModal — литник и пересчёт выпуска (BL-55)', () => {
  const task = {
    id: 'task-runner', status: 'InProgress', immId: 'imm-1', moldId: 'mold-1', productId: 'p-X0', orderId: null,
    planQuantity: 10, plannedDate: '2099-01-01', plannedFullCycleSeconds: 60,
    cavities: 1, partWeightGrams: 18, runnerWeightGrams: 7
  }
  const question = (hasClosedShiftCycles = false) => ({
    response: {
      status: 409,
      data: { outputRecalculation: { currentQuantity: 600, recalculatedQuantity: 550, hasClosedShiftCycles } }
    }
  })

  beforeEach(() => vi.clearAllMocks())
  afterEach(() => vi.restoreAllMocks())

  it('подставляет литник изделия при создании и копию задания при правке', async () => {
    const created = mountModal()
    await created.vm.loadMolds()
    created.vm.form.moldId = 'mold-1'
    await flushPromises()
    expect(created.vm.form.runnerWeightGrams).toBe(3.25)

    const edited = mountModal({ task })
    await flushPromises()
    expect(edited.vm.form.runnerWeightGrams).toBe(7)
  })

  it('напоминает проверить литник, пока гнёзда изменены, а вес прежний', async () => {
    const wrapper = mountModal({ task })
    await flushPromises()
    expect(wrapper.vm.runnerWeightHint).toBe('')

    wrapper.vm.form.cavities = 2
    await flushPromises()
    expect(wrapper.vm.runnerWeightHint).toContain('проверьте вес литника')

    wrapper.vm.form.runnerWeightGrams = 5
    await flushPromises()
    expect(wrapper.vm.runnerWeightHint).toBe('')
  })

  it.each([
    ['confirm', true],
    ['cancel', false]
  ])('ответ «%s» отправляет recalculateOutput = %s', async (action, expected) => {
    tasksApi.update.mockRejectedValueOnce(question(true))
    const confirm = vi.spyOn(ElMessageBox, 'confirm')
    if (action === 'confirm') confirm.mockResolvedValue('confirm')
    else confirm.mockRejectedValue('cancel')
    const wrapper = mountModal({ task })
    await flushPromises()

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(confirm.mock.calls[0][0]).toContain('600')
    expect(confirm.mock.calls[0][0]).toContain('550')
    expect(confirm.mock.calls[0][0]).toContain('закрытых смен не изменится')
    expect(tasksApi.update).toHaveBeenCalledTimes(2)
    expect(tasksApi.update.mock.calls[0][1]).not.toHaveProperty('recalculateOutput')
    expect(tasksApi.update.mock.calls[1][1].recalculateOutput).toBe(expected)
    expect(wrapper.emitted('success')).toBeTruthy()
  })

  it('выпуск не меняется — вопрос называет, что изменится, без «0 → 0»', async () => {
    tasksApi.update.mockRejectedValueOnce({ response: { status: 409, data: {
      outputRecalculation: { currentQuantity: 0, recalculatedQuantity: 0, hasClosedShiftCycles: false } } } })
    const confirm = vi.spyOn(ElMessageBox, 'confirm').mockRejectedValue('close')
    const wrapper = mountModal({ task })
    await flushPromises()

    await wrapper.vm.handleSubmit()
    await flushPromises()

    const text = confirm.mock.calls[0][0]
    expect(text).toContain('Выпуск не изменится (0 шт.)')
    expect(text).toContain('записанным циклам будет назначена новая гнёздность')
    expect(text).not.toContain('наладк')
    expect(text).not.toContain('после пересчёта')
  })

  it('закрытие вопроса ничего не сохраняет и оставляет форму открытой', async () => {
    tasksApi.update.mockRejectedValueOnce(question())
    vi.spyOn(ElMessageBox, 'confirm').mockRejectedValue('close')
    const wrapper = mountModal({ task })
    await flushPromises()

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(tasksApi.update).toHaveBeenCalledTimes(1)
    expect(wrapper.emitted('success')).toBeFalsy()
  })
})

describe('TaskFormModal — тарная единица (PZP-29)', () => {
  beforeEach(() => vi.clearAllMocks())

  it('при выборе ПФ подставляет тарную единицу типа изделия', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    await flushPromises()

    expect(wrapper.vm.form.packagingUnit).toBe(24)
  })

  it('при создании отправляет явную очистку вместо копирования умолчания', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    Object.assign(wrapper.vm.form, {
      immId: 'imm-1', moldId: 'mold-1', planQuantity: 10,
      plannedFullCycleSeconds: 60, plannedDate: '2099-01-01'
    })
    await flushPromises()
    expect(wrapper.vm.form.packagingUnit).toBe(24)
    wrapper.vm.form.packagingUnit = null

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(tasksApi.create).toHaveBeenCalledWith(expect.objectContaining({
      packagingUnit: null, clearPackagingUnit: true
    }))
  })

  it('не перезаписывает ручной ввод после поздней загрузки типа изделия', async () => {
    let resolveTypes
    productTypesApi.getList.mockImplementationOnce(() => new Promise(resolve => { resolveTypes = resolve }))
    const wrapper = mountModal()
    await flushPromises()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    await flushPromises()
    wrapper.findComponent('[data-test="packaging-unit"]').vm.$emit('update:modelValue', 48)

    resolveTypes({ data: [{
      id: 'pt-X', article: 'ART-X', name: 'Тип X', isActive: true, packagingUnit: 24,
      products: [{ id: 'p-X0', article: '0', fullArticle: 'ART-X.0', name: 'По умолчанию', isActive: true }]
    }] })
    await flushPromises()

    expect(wrapper.vm.form.packagingUnit).toBe(48)
  })

  it('поле тарной единицы настроено на целые числа', async () => {
    const wrapper = mountModal()
    await flushPromises()

    expect(wrapper.findComponent('[data-test="packaging-unit"]').props('precision')).toBe(0)
  })

  it('при редактировании сохраняет снапшот задания, а не умолчание типа', async () => {
    const task = {
      id: 'task-packaging', status: 'Planned', immId: 'imm-1', moldId: 'mold-1', productId: 'p-X0',
      planQuantity: 10, plannedDate: '2099-01-01', plannedFullCycleSeconds: 60, packagingUnit: 36
    }
    const wrapper = mountModal({ task })
    await flushPromises()

    expect(wrapper.vm.form.packagingUnit).toBe(36)
  })

  it('в закрытом задании тарная единица доступна для правки', async () => {
    const task = {
      id: 'task-packaging-closed', status: 'Closed', immId: 'imm-1', moldId: 'mold-1', productId: 'p-X0',
      planQuantity: 10, plannedDate: '2026-10-20', plannedFullCycleSeconds: 60, packagingUnit: 36
    }
    const wrapper = mountModal({ task })
    await flushPromises()

    expect(wrapper.find('[data-test="packaging-unit"]').classes()).not.toContain('is-disabled')
    expect(wrapper.find('[data-test="plan-quantity"]').classes()).toContain('is-disabled')
  })

  it('очистка тарной единицы отправляет явный clear-флаг', async () => {
    const task = {
      id: 'task-packaging-clear', status: 'Planned', immId: 'imm-1', moldId: 'mold-1', productId: 'p-X0',
      planQuantity: 10, plannedDate: '2099-01-01', plannedFullCycleSeconds: 60, packagingUnit: 36
    }
    const wrapper = mountModal({ task })
    await flushPromises()
    wrapper.vm.form.packagingUnit = null

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(tasksApi.update).toHaveBeenCalledWith('task-packaging-clear', expect.objectContaining({
      packagingUnit: null, clearPackagingUnit: true
    }))
  })
})

describe('TaskFormModal — гнёздовость задания (PZP-36)', () => {
  beforeEach(() => vi.clearAllMocks())

  it('без умолчания изделия подставляет максимум ПФ и ограничивает ввод', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    await flushPromises()

    expect(wrapper.vm.form.cavities).toBe(4)
    const input = wrapper.findComponent('[data-test="task-cavities"]')
    expect(input.exists()).toBe(true)
    expect(input.props('min')).toBe(1)
    expect(input.props('max')).toBe(4)
    expect(input.props('precision')).toBe(0)
  })

  it('подставляет умолчание изделия и обновляет его при смене изделия', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-2'
    await flushPromises()
    wrapper.vm.productTypes[1].products[0].cavities = 1
    wrapper.vm.productTypes[1].products[1].cavities = 2
    await flushPromises()

    wrapper.vm.form.productId = 'p-Y0'
    await flushPromises()
    expect(wrapper.vm.form.cavities).toBe(1)

    wrapper.vm.form.productId = 'p-YB'
    await flushPromises()
    expect(wrapper.vm.form.cavities).toBe(2)
  })

  it('при редактировании сохраняет снапшот и восстанавливает его при возврате изделия', async () => {
    const task = {
      id: 'task-cavities', status: 'Planned', immId: 'imm-1', moldId: 'mold-2', productId: 'p-Y0', orderId: null,
      planQuantity: 10, cavities: 1, plannedDate: '2099-01-01', plannedFullCycleSeconds: 60
    }
    const wrapper = mountModal({ task })
    await flushPromises()
    wrapper.vm.productTypes[1].products[0].cavities = 2
    wrapper.vm.productTypes[1].products[1].cavities = 2
    await flushPromises()
    expect(wrapper.vm.form.cavities).toBe(1)

    wrapper.vm.form.productId = 'p-YB'
    await flushPromises()
    expect(wrapper.vm.form.cavities).toBe(2)

    wrapper.vm.form.productId = 'p-Y0'
    await flushPromises()
    expect(wrapper.vm.form.cavities).toBe(1)
  })

  it('не уменьшает старый снапшот при позднем уменьшении справочного умолчания', async () => {
    let resolveTypes
    productTypesApi.getList.mockImplementationOnce(() => new Promise(resolve => { resolveTypes = resolve }))
    const task = {
      id: 'task-cavities-old', status: 'Planned', immId: 'imm-1', moldId: 'mold-1', productId: 'p-X0', orderId: null,
      planQuantity: 10, cavities: 4, plannedDate: '2099-01-01', plannedFullCycleSeconds: 60
    }
    const wrapper = mountModal({ task })
    await flushPromises()
    expect(wrapper.vm.form.cavities).toBe(4)

    resolveTypes({ data: [
      { id: 'pt-X', article: 'ART-X', name: 'Тип X', isActive: true, products: [
        { id: 'p-X0', article: '0', fullArticle: 'ART-X.0', name: 'По умолчанию', isActive: true, cavities: 2 }
      ] }
    ] })
    await flushPromises()

    expect(wrapper.vm.defaultCavities).toBe(2)
    expect(wrapper.findComponent('[data-test="task-cavities"]').props('max')).toBe(4)
    wrapper.vm.populateForm(task) // повторное открытие при уже загруженном меньшем умолчании
    await flushPromises()
    expect(wrapper.vm.form.cavities).toBe(4)
    wrapper.vm.form.note = 'Правка без изменения гнёзд'
    await wrapper.vm.handleSubmit()
    await flushPromises()
    expect(tasksApi.update).toHaveBeenCalledWith('task-cavities-old', expect.objectContaining({ cavities: 4 }))
  })

  it('не отправляет значение выше умолчания', async () => {
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    Object.assign(wrapper.vm.form, {
      immId: 'imm-1', planQuantity: 10, plannedFullCycleSeconds: 60, plannedDate: '2099-01-01'
    })
    await flushPromises()
    let validationError = null
    wrapper.vm.rules.cavities[0].validator(null, 5, error => { validationError = error })

    expect(validationError?.message).toContain('Не больше 4')
    expect(tasksApi.create).not.toHaveBeenCalled()
  })

  it('не позволяет сохранить неизменное значение выше текущего максимума ПФ', async () => {
    const task = {
      id: 'task-cavities-above-mold', status: 'Planned', immId: 'imm-1', moldId: 'mold-1', productId: 'p-X0',
      planQuantity: 10, cavities: 4, plannedDate: '2099-01-01', plannedFullCycleSeconds: 60
    }
    const wrapper = mountModal({ task })
    await flushPromises()
    wrapper.vm.molds.find(mold => mold.id === 'mold-1').cavities = 2
    await flushPromises()
    let validationError = null

    wrapper.vm.rules.cavities[0].validator(null, 4, error => { validationError = error })

    expect(validationError?.message).toContain('Не больше 2')
  })

  it('предпросмотр плана использует уменьшенную гнёздность задания', async () => {
    const wrapper = mountModal()
    await flushPromises()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    await flushPromises()
    Object.assign(wrapper.vm.form, {
      planQuantity: 100, plannedFullCycleSeconds: 60, cavities: 2
    })
    await flushPromises()

    const preview = wrapper.find('[data-test="plan-preview"]').text()
    expect(preview).toContain('Выпуск ≈ 50 мин')
    expect(preview).toContain('буфер ≈ 15 мин')
    expect(preview).toContain('всего с наладкой ≈ 1 ч 35 мин')
  })

  it('в закрытом задании поле доступно и отправляет уменьшенное значение', async () => {
    const task = {
      id: 'task-cavities-closed', status: 'Closed', immId: 'imm-1', moldId: 'mold-1', productId: 'p-X0',
      planQuantity: 10, cavities: 2, plannedDate: '2099-01-01', plannedFullCycleSeconds: 60
    }
    const wrapper = mountModal({ task })
    await flushPromises()

    expect(wrapper.find('[data-test="task-cavities"]').classes()).not.toContain('is-disabled')
    wrapper.vm.form.cavities = 1
    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(tasksApi.update).toHaveBeenCalledWith('task-cavities-closed', expect.objectContaining({ cavities: 1 }))
  })
})

describe('TaskFormModal — плановое начало и наладчик (PZP-13)', () => {
  beforeEach(() => vi.clearAllMocks())

  const draft = {
    id: 't1', status: 'Planned', immId: 'imm-1', moldId: 'mold-1', productId: 'p-X0', personnelId: null,
    planQuantity: 10, plannedDate: '2026-10-20', plannedSetupStartTime: '14:00:00',
    note: '', orderId: null, workMode: 'Auto', plannedFullCycleSeconds: 30, plannedInjectionCycleSeconds: null
  }

  it('без плановой даты форма не отправляется', async () => {
    const wrapper = mountModal()
    await flushPromises()
    Object.assign(wrapper.vm.form, { immId: 'imm-1', moldId: 'mold-1', planQuantity: 5, plannedFullCycleSeconds: 30, plannedDate: null })
    await wrapper.vm.handleSubmit()
    await flushPromises()
    expect(tasksApi.create).not.toHaveBeenCalled()
  })

  it('создание без времени и без наладчика проходит', async () => {
    const wrapper = mountModal()
    await flushPromises()
    await wrapper.vm.loadMolds()
    Object.assign(wrapper.vm.form, { immId: 'imm-1', moldId: 'mold-1', planQuantity: 5, plannedFullCycleSeconds: 30, plannedDate: '2099-01-01' })
    await flushPromises()
    await wrapper.vm.handleSubmit()
    await flushPromises()
    expect(tasksApi.create).toHaveBeenCalledWith(expect.objectContaining({
      plannedDate: '2099-01-01', plannedSetupStartTime: null, personnelId: null
    }))
  })

  it('очистка времени при правке шлёт clearPlannedSetupStartTime', async () => {
    const wrapper = mountModal({ task: draft })
    await flushPromises()
    wrapper.vm.form.plannedSetupStartTime = null
    await wrapper.vm.handleSubmit()
    await flushPromises()
    expect(tasksApi.update).toHaveBeenCalledWith('t1', expect.objectContaining({ clearPlannedSetupStartTime: true }))
  })

  it('установка времени при правке шлёт время и clearPlannedSetupStartTime: false', async () => {
    const wrapper = mountModal({ task: { ...draft, plannedSetupStartTime: null } })
    await flushPromises()
    wrapper.vm.form.plannedSetupStartTime = '14:00:00'
    await wrapper.vm.handleSubmit()
    await flushPromises()
    expect(tasksApi.update).toHaveBeenCalledWith('t1', expect.objectContaining({
      plannedSetupStartTime: '14:00:00', clearPlannedSetupStartTime: false
    }))
  })

  it('смена наладчика при правке идёт через setPersonnel', async () => {
    const wrapper = mountModal({ task: draft })
    await flushPromises()
    wrapper.vm.form.personnelId = 'adj-9'
    await wrapper.vm.handleSubmit()
    await flushPromises()
    expect(tasksApi.setPersonnel).toHaveBeenCalledWith('t1', 'adj-9')
    expect(tasksApi.update.mock.calls[0][1]).not.toHaveProperty('personnelId')
  })

  it('setPersonnel вызывается раньше update; при отказе update не вызывается', async () => {
    tasksApi.setPersonnel.mockRejectedValueOnce({ response: { data: 'Укажите активного наладчика' } })
    const wrapper = mountModal({ task: draft })
    await flushPromises()
    wrapper.vm.form.personnelId = 'adj-9'
    await wrapper.vm.handleSubmit()
    await flushPromises()
    expect(tasksApi.setPersonnel).toHaveBeenCalled()
    expect(tasksApi.update).not.toHaveBeenCalled()

    const w2 = mountModal({ task: draft })
    await flushPromises()
    w2.vm.form.personnelId = 'adj-8'
    await w2.vm.handleSubmit()
    await flushPromises()
    expect(tasksApi.setPersonnel.mock.invocationCallOrder.at(-1))
      .toBeLessThan(tasksApi.update.mock.invocationCallOrder.at(-1))
  })

  it('в «Выдано» выбор наладчика нельзя очистить', async () => {
    const issued = mountModal({ task: { ...draft, status: 'Issued', personnelId: 'adj-1' } })
    await flushPromises()
    const sel = (w) => w.findAllComponents({ name: 'ElSelect' }).find(s => s.props('placeholder') === 'Не назначен')
    expect(sel(issued).props('clearable')).toBe(false)
    const planned = mountModal({ task: draft })
    await flushPromises()
    expect(sel(planned).props('clearable')).toBe(true)
  })

  it('в «Выдано» заблокированы все поля, кроме даты, времени и наладчика', async () => {
    const wrapper = mountModal({ task: { ...draft, status: 'Issued', personnelId: 'adj-1' } })
    await flushPromises()
    expect(wrapper.vm.isLimitedEdit).toBe(true)
    const planInput = wrapper.findAllComponents({ name: 'ElInputNumber' })[0]
    expect(planInput.props('disabled')).toBe(true)
  })
})

describe('TaskFormModal — сообщение после сохранения', () => {
  beforeEach(() => vi.clearAllMocks())

  it('после создания сообщает, что задание планируется, а не выдано', async () => {
    const success = vi.spyOn(ElMessage, 'success')
    const wrapper = mountModal()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'
    wrapper.vm.form.immId = 'imm-1'
    wrapper.vm.form.planQuantity = 10
    wrapper.vm.form.plannedFullCycleSeconds = 60
    wrapper.vm.form.plannedDate = '2099-01-01'
    await flushPromises()

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(tasksApi.create).toHaveBeenCalled()
    expect(success).toHaveBeenCalledWith('Задание создано в статусе «Планируется». Чтобы наладчик его увидел, нажмите «Выдать»')
  })
})

describe('TaskFormModal — норматив наладки и буфер выпуска (PZP-14)', () => {
  beforeEach(() => vi.clearAllMocks())

  it('при создании предзаполняет поля умолчаниями', async () => {
    const wrapper = mountModal()
    await flushPromises()

    expect(settingsApi.getPlanningDefaults).toHaveBeenCalled()
    expect(wrapper.vm.form.plannedSetupMinutes).toBe(30)
    expect(wrapper.vm.form.releaseBufferFixedMinutes).toBe(10)
    expect(wrapper.vm.form.releaseBufferPercent).toBe(10)
  })

  it('если умолчания не загрузились, поля нормативов остаются null (сервер применит свои)', async () => {
    settingsApi.getPlanningDefaults.mockRejectedValueOnce(new Error('network'))
    const wrapper = mountModal()
    await flushPromises()

    expect(wrapper.vm.form.plannedSetupMinutes).toBeNull()
    expect(wrapper.vm.form.releaseBufferFixedMinutes).toBeNull()
    expect(wrapper.vm.form.releaseBufferPercent).toBeNull()
  })

  it('при редактировании умолчания не запрашивает и берёт значения задания', async () => {
    const wrapper = mountModal({ task: {
      id: 't1', status: 'Planned', immId: 'imm-1', moldId: 'mold-1', planQuantity: 100,
      plannedDate: '2026-10-20', plannedFullCycleSeconds: 60,
      plannedSetupMinutes: 45, releaseBufferFixedMinutes: 5, releaseBufferPercent: 20
    } })
    await flushPromises()

    expect(settingsApi.getPlanningDefaults).not.toHaveBeenCalled()
    expect(wrapper.vm.form.plannedSetupMinutes).toBe(45)
    expect(wrapper.vm.form.releaseBufferFixedMinutes).toBe(5)
    expect(wrapper.vm.form.releaseBufferPercent).toBe(20)
  })

  it('показывает предпросмотр выпуска, буфера и итога', async () => {
    const wrapper = mountModal()
    await flushPromises()
    await wrapper.vm.loadMolds()
    wrapper.vm.form.moldId = 'mold-1'          // 4 гнезда
    wrapper.vm.form.planQuantity = 100
    wrapper.vm.form.plannedFullCycleSeconds = 60
    await flushPromises()

    const preview = wrapper.find('[data-test="plan-preview"]').text()
    expect(preview).toContain('Выпуск ≈ 25 мин')
    expect(preview).toContain('буфер ≈ 13 мин')
    expect(preview).toContain('всего с наладкой ≈ 1 ч 8 мин')
  })

  it('в «В работе» доступен только буфер', async () => {
    const wrapper = mountModal({ task: {
      id: 't1', status: 'InProgress', immId: 'imm-1', moldId: 'mold-1', planQuantity: 100,
      plannedDate: '2026-10-20', plannedFullCycleSeconds: 60,
      plannedSetupMinutes: 45, releaseBufferFixedMinutes: 5, releaseBufferPercent: 20
    } })
    await flushPromises()

    expect(wrapper.find('[data-test="plan-quantity"]').classes()).toContain('is-disabled')
    expect(wrapper.find('[data-test="setup-minutes"]').classes()).toContain('is-disabled')
    expect(wrapper.find('[data-test="buffer-fixed-minutes"]').classes()).not.toContain('is-disabled')
    expect(wrapper.find('[data-test="buffer-percent"]').classes()).not.toContain('is-disabled')
  })

  it('в «Выдано» доступны и норматив, и буфер', async () => {
    const wrapper = mountModal({ task: {
      id: 't1', status: 'Issued', immId: 'imm-1', moldId: 'mold-1', planQuantity: 100,
      plannedDate: '2026-10-20', plannedFullCycleSeconds: 60, personnelId: 'p1',
      plannedSetupMinutes: 45, releaseBufferFixedMinutes: 5, releaseBufferPercent: 20
    } })
    await flushPromises()

    expect(wrapper.find('[data-test="plan-quantity"]').classes()).toContain('is-disabled')
    expect(wrapper.find('[data-test="setup-minutes"]').classes()).not.toContain('is-disabled')
    expect(wrapper.find('[data-test="buffer-fixed-minutes"]').classes()).not.toContain('is-disabled')
  })

  it('при сохранении шлёт норматив и буфер', async () => {
    const wrapper = mountModal({ task: {
      id: 't1', status: 'InProgress', immId: 'imm-1', moldId: 'mold-1', productId: 'p-X0', planQuantity: 100,
      plannedDate: '2026-10-20', plannedFullCycleSeconds: 60,
      plannedSetupMinutes: 45, releaseBufferFixedMinutes: 5, releaseBufferPercent: 20
    } })
    await flushPromises()
    wrapper.vm.form.releaseBufferFixedMinutes = 40

    await wrapper.vm.handleSubmit()
    await flushPromises()

    expect(tasksApi.update).toHaveBeenCalledWith('t1', expect.objectContaining({
      plannedSetupMinutes: 45, releaseBufferFixedMinutes: 40, releaseBufferPercent: 20
    }))
  })
})

describe('TaskFormModal — совместимость ПФ↔ТПА (PZP-16)', () => {
  const compatMolds = [
    { id: 'mold-any', name: 'Любая', cavities: 1, isActive: true, productTypeId: 'pt-X', compatibleImms: [] },
    { id: 'mold-1', name: 'Только ТПА-1', cavities: 1, isActive: true, productTypeId: 'pt-X',
      compatibleImms: [{ id: 'imm-1', name: 'ТПА-1', isActive: true }] },
    { id: 'mold-2', name: 'Только ТПА-2', cavities: 1, isActive: true, productTypeId: 'pt-Y',
      compatibleImms: [{ id: 'imm-2', name: 'ТПА-2', isActive: true }] }
  ]
  const compatImms = [
    { id: 'imm-1', name: 'ТПА-1', isActive: true },
    { id: 'imm-2', name: 'ТПА-2', isActive: true }
  ]

  // Дефолтные реализации из vi.mock-фабрики — вернём их в afterEach, чтобы блок не влиял на соседей.
  const defaultMoldsImpl = moldsApi.getList.getMockImplementation()
  const defaultImmsImpl = immApi.getList.getMockImplementation()

  beforeEach(() => {
    vi.clearAllMocks()
    moldsApi.getList.mockResolvedValue({ data: compatMolds })
    immApi.getList.mockResolvedValue({ data: compatImms })
  })

  afterEach(() => {
    moldsApi.getList.mockReset().mockImplementation(defaultMoldsImpl)
    immApi.getList.mockReset().mockImplementation(defaultImmsImpl)
  })

  async function mountLoaded(props = {}) {
    const wrapper = mountModal(props)
    await wrapper.vm.loadMolds()
    await wrapper.vm.loadImms()
    await flushPromises()
    return wrapper
  }

  it('без выбранного ТПА список ПФ полный', async () => {
    const wrapper = await mountLoaded()
    expect(wrapper.vm.availableMolds.map(m => m.id)).toEqual(['mold-any', 'mold-1', 'mold-2'])
  })

  it('после выбора ТПА остаются совместимые ПФ и ПФ с пустым списком', async () => {
    const wrapper = await mountLoaded()
    wrapper.vm.form.immId = 'imm-1'
    await flushPromises()
    expect(wrapper.vm.availableMolds.map(m => m.id)).toEqual(['mold-any', 'mold-1'])
  })

  it('после выбора ПФ со списком ТПА ограничены этим списком', async () => {
    const wrapper = await mountLoaded()
    wrapper.vm.form.moldId = 'mold-2'
    await flushPromises()
    expect(wrapper.vm.availableImms.map(i => i.id)).toEqual(['imm-2'])
  })

  it('ПФ с пустым списком не ограничивает ТПА', async () => {
    const wrapper = await mountLoaded()
    wrapper.vm.form.moldId = 'mold-any'
    await flushPromises()
    expect(wrapper.vm.availableImms.map(i => i.id)).toEqual(['imm-1', 'imm-2'])
  })

  it('фильтр по ТПА сочетается с фильтром по типу изделия заказа', async () => {
    const wrapper = await mountLoaded({ lockedOrder: { id: 'order-9', number: 'ORD-9', productId: 'p-X0', productTypeId: 'pt-X', productFullArticle: 'ART-X.0' } })
    wrapper.vm.form.immId = 'imm-2'
    await flushPromises()
    expect(wrapper.vm.availableMolds.map(m => m.id)).toEqual(['mold-any'])
  })

  it('пустой список ПФ при выбранном ТПА объясняет причину', async () => {
    moldsApi.getList.mockResolvedValue({ data: [compatMolds[2]] })
    const wrapper = await mountLoaded()
    wrapper.vm.form.immId = 'imm-1'
    await flushPromises()
    expect(wrapper.vm.availableMolds).toEqual([])
    expect(wrapper.vm.moldNoDataText).toBe('Нет пресс-форм, совместимых с этим ТПА')
  })

  it('с заказом и выбранным ТПА текст называет оба условия', async () => {
    const wrapper = await mountLoaded({ lockedOrder: { id: 'order-9', number: 'ORD-9', productId: 'p-X0', productTypeId: 'pt-X', productFullArticle: 'ART-X.0' } })
    wrapper.vm.form.immId = 'imm-1'
    await flushPromises()
    expect(wrapper.vm.moldNoDataText).toBe('Нет пресс-форм этого типа изделия, совместимых с этим ТПА')
  })

  it('в режиме редактирования фильтр не применяется — ПФ задания остаётся в опциях', async () => {
    const task = { id: 'task-1', immId: 'imm-2', moldId: 'mold-1', planQuantity: 10, status: 'Planned' }
    const wrapper = await mountLoaded({ task })
    expect(wrapper.vm.availableMolds.map(m => m.id)).toContain('mold-1')
    expect(wrapper.vm.availableImms.map(i => i.id)).toContain('imm-2')
  })

  it('после очистки ПФ список ТПА снова полный (нет тупика)', async () => {
    const wrapper = await mountLoaded()
    wrapper.vm.form.immId = 'imm-1'
    wrapper.vm.form.moldId = 'mold-1'
    await flushPromises()
    expect(wrapper.vm.availableImms.map(i => i.id)).toEqual(['imm-1'])
    wrapper.vm.form.moldId = undefined
    await flushPromises()
    expect(wrapper.vm.form.moldId).toBeUndefined()
    expect(wrapper.vm.availableImms.map(i => i.id)).toEqual(['imm-1', 'imm-2'])
  })

  it('селекты ТПА и ПФ очищаемы при создании и не очищаемы при редактировании', async () => {
    const find = (w, ph) => w.findAllComponents({ name: 'ElSelect' }).find(c => c.props('placeholder') === ph)
    const create = await mountLoaded()
    expect(find(create, 'Выберите ТПА').props('clearable')).toBe(true)
    expect(find(create, 'Выберите пресс-форму').props('clearable')).toBe(true)
    const task = { id: 'task-1', immId: 'imm-2', moldId: 'mold-1', planQuantity: 10, status: 'Planned' }
    const edit = await mountLoaded({ task })
    expect(find(edit, 'Выберите ТПА').props('clearable')).toBe(false)
    expect(find(edit, 'Выберите пресс-форму').props('clearable')).toBe(false)
  })
})

describe('TaskFormModal — названия ТПА и наладчика при редактировании', () => {
  beforeEach(() => vi.clearAllMocks())

  const task = {
    id: 't1', status: 'Issued', immId: 'imm-1', immName: 'ТПА-4', moldId: 'mold-1',
    personnelId: 'adj-1', personnelName: 'Иванов Женя',
    planQuantity: 10, plannedDate: '2026-10-20', plannedSetupStartTime: null,
    note: '', orderId: null, workMode: 'Auto', plannedFullCycleSeconds: 30, plannedInjectionCycleSeconds: null
  }
  // Подписи выбранных значений в селектах формы (а не их id)
  const selectedLabels = (w) => w.findAll('.el-select__placeholder:not(.is-transparent)').map(e => e.text())

  it('без фокуса на полях показывает название ТПА и ФИО наладчика, а не id', async () => {
    const { personnelApi } = await import('@/api/personnel')
    immApi.getList.mockResolvedValueOnce({ data: [
      { id: 'imm-1', name: 'ТПА-4', manufacturer: 'Haitian', model: 'MA1600', isActive: true }
    ] })
    personnelApi.getList.mockResolvedValueOnce({ data: [{ id: 'adj-1', fullName: 'Иванов Женя' }] })

    const w = mountModal({ task })
    await flushPromises()

    const labels = selectedLabels(w)
    expect(labels).toContain('ТПА-4 (Haitian MA1600)')
    expect(labels).toContain('Иванов Женя')
    expect(labels.join(' ')).not.toMatch(/imm-1|adj-1/)
  })

  it('ТПА и наладчик в архиве (нет в списках активных) — название из задания', async () => {
    const w = mountModal({ task })
    await flushPromises()

    const labels = selectedLabels(w)
    expect(labels).toContain('ТПА-4')
    expect(labels).toContain('Иванов Женя')
    expect(labels.join(' ')).not.toMatch(/imm-1|adj-1/)
  })
})
