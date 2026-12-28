// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus, { ElMessage } from 'element-plus'
import OrdersView from '../OrdersView.vue'
import { useAuthStore } from '@/stores/auth'
import SuggestInput from '@/components/common/SuggestInput.vue'
import CustomerFilterSelect from '@/components/common/CustomerFilterSelect.vue'

const push = vi.hoisted(() => vi.fn())
vi.mock('vue-router', async (importOriginal) => ({ ...await importOriginal(), useRouter: () => ({ push }) }))
vi.mock('@/api/orders', () => ({
  ordersApi: {
    getList: vi.fn(() => Promise.resolve({ data: [
      { id: '1', number: 'ORD-1', productFullArticle: 'A123.BLK', quantity: 100,
        goodQuantity: 40, progressPercent: 40, status: 'Active',
        dueDate: '2026-08-01T00:00:00Z' }
    ] })),
    create: vi.fn(() => Promise.resolve({ data: {} })),
    update: vi.fn(() => Promise.resolve({ data: {} })),
    complete: vi.fn(() => Promise.resolve({ data: {} })),
    cancel: vi.fn(() => Promise.resolve({ data: {} })),
    reopen: vi.fn(() => Promise.resolve({ data: {} })),
  }
}))
vi.mock('@/api/planning', () => ({
  planningApi: { getOrderWarnings: vi.fn(() => Promise.resolve({ data: [] })) }
}))
vi.mock('@/api/productTypes', () => ({
  productTypesApi: { getList: vi.fn(() => Promise.resolve({ data: [
    { id: 'pt-1', article: 'A123', name: 'Крышка', company: 'ООО Заказчик типа', products: [
      { id: 'p-1', article: 'BLK', fullArticle: 'A123.BLK', name: 'Чёрная', isActive: true }
    ] },
    { id: 'pt-2', article: 'B7', name: 'Ведро', company: null, products: [
      { id: 'p-2', article: 'RED', fullArticle: 'B7.RED', name: 'Красное', isActive: true },
      { id: 'p-3', article: 'BLU', fullArticle: 'B7.BLU', name: 'Синее', isActive: true },
      { id: 'p-4', article: 'OLD', fullArticle: 'B7.OLD', name: 'Старое', isActive: false }
    ] }
  ] })),
    suggestCompanies: vi.fn(() => Promise.resolve({ data: [] }))
  }
}))

import { ordersApi } from '@/api/orders'
import { planningApi } from '@/api/planning'
import { productTypesApi } from '@/api/productTypes'

import OrderDetailModal from '@/components/orders/OrderDetailModal.vue'

function deferred() {
  let resolve
  let reject
  const promise = new Promise((res, rej) => {
    resolve = res
    reject = rej
  })
  return { promise, resolve, reject }
}

function raceOrder(id) {
  return {
    id, number: `ORD-${id}`, productFullArticle: 'A123.BLK', quantity: 1,
    goodQuantity: 0, progressPercent: 0, status: 'Active', dueDate: null
  }
}

function mountView(orders, role = 'Manager') {
  setActivePinia(createPinia())
  useAuthStore().userRole = role
  ordersApi.getList.mockResolvedValueOnce({ data: orders })
  return mount(OrdersView, {
    global: {
      plugins: [ElementPlus],
      stubs: { 'el-select': true, 'el-option': true }
    }
  })
}

describe('OrdersView', () => {
  beforeEach(() => vi.clearAllMocks())
  afterEach(() => {
    vi.restoreAllMocks()
    document.cookie = 'orders_sort_v1=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/'
  })

  describe('сортировка и колонки', () => {
    const rows = [
      { id: 'order-b', number: 'ORD-B', orderDate: '2026-01-01T00:00:00Z', dueDate: '2026-03-01T00:00:00Z',
        productFullArticle: 'B.0', productTypeName: 'Тип B', productName: 'Изделие B', customer: 'Аврора',
        quantity: 100, goodQuantity: 0, progressPercent: 0, status: 'Active' },
      { id: 'order-a', number: 'ORD-A', orderDate: '2026-02-01T00:00:00Z', dueDate: '2026-04-01T00:00:00Z',
        productFullArticle: 'A.0', productTypeName: 'Тип A', productName: 'Изделие A', customer: 'Яуза',
        quantity: 100, goodQuantity: 0, progressPercent: 0, status: 'Active' }
    ]

    function header(wrapper, label) {
      const th = wrapper.findAll('th').find(item => item.text().includes(label))
      const span = th.find('span')
      return span.exists() ? span : th
    }

    function firstRowText(wrapper) {
      return wrapper.findAll('tbody tr')[0].text()
    }

    it('баннер проблемных заказов: щелчок открывает карточку, список обновляется вместе с заказами', async () => {
    const warning = { id: 'w1', number: 'З-9', orderDate: null, dueDate: '2026-12-31', customer: null, productArticle: 'A1',
      quantity: 100, shortageQuantity: 40, lateSeconds: null, tasks: [{}] }
    planningApi.getOrderWarnings.mockResolvedValueOnce({ data: [warning] })
    const w = mountView([raceOrder('1')]) // самого заказа в отфильтрованном списке нет
    await flushPromises()
    expect(w.find('[data-test="order-warnings-banner"]').text()).toContain('1 заказ требует внимания')

    await w.find('[data-test="order-warnings-toggle"]').trigger('click')
    const row = w.find('[data-test="order-warning-row"]')
    expect(row.attributes('title')).toBe('Открыть карточку заказа')
    await row.trigger('click')
    expect(w.findComponent(OrderDetailModal).props()).toMatchObject({ modelValue: true, orderId: 'w1' })

    w.findComponent(OrderDetailModal).vm.$emit('updated')
    await flushPromises()
    expect(planningApi.getOrderWarnings).toHaveBeenCalledTimes(2)
    expect(w.find('[data-test="order-warnings-banner"]').exists()).toBe(false)
  })

  it('ошибка предупреждений не мешает списку заказов', async () => {
    const error = vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
    planningApi.getOrderWarnings.mockRejectedValueOnce(new Error('x'))
    const w = mountView([raceOrder('1')])
    await flushPromises()
    expect(w.text()).toContain('ORD-1')
    expect(error).toHaveBeenCalledTimes(1)
  })

  it('колонка «Прогноз»: дата, выделена при опоздании; без прогноза — пусто', async () => {
    const w = mountView([
      { ...raceOrder('1'), forecastDate: '2026-12-31', forecastIsLate: true },
      { ...raceOrder('2'), forecastDate: '2027-01-05', forecastIsLate: false },
      { ...raceOrder('3'), forecastDate: null, forecastIsLate: false }
    ])
    await flushPromises()
    const cells = w.findAll('[data-test="forecast"]')
    expect(cells.map(c => c.text())).toEqual(['31.12.2026', '05.01.2027'])
    expect(cells.map(c => c.classes('text-orange-700'))).toEqual([true, false])
  })

  it('из карточки заказа открывает план-график на этом заказе', async () => {
    const w = mountView([raceOrder('7')])
    await flushPromises()
    const card = w.findComponent(OrderDetailModal)
    expect(card.props('ganttLink')).toBe(true)
    card.vm.$emit('show-on-gantt', '7')
    expect(push).toHaveBeenCalledWith({ name: 'PlanningGantt', query: { order: '7' } })
  })

  it('показывает изделие с наименованием и отдельную колонку заказчика', async () => {
      const wrapper = mountView([rows[0]])
      await flushPromises()
      const row = wrapper.findAll('tbody tr')[0]

      expect(row.text()).toContain('B.0')
      expect(row.text()).toContain('Тип B · Изделие B')
      expect(row.text()).toContain('Аврора')
      const labels = wrapper.findAllComponents({ name: 'ElTableColumn' })
        .map(column => column.props('label'))
      expect(labels).toContain('Заказчик')
    })

    it('сортирует по номеру, датам, изделию и заказчику в три состояния', async () => {
      const wrapper = mountView(rows)
      await flushPromises()

      for (const testCase of [
        { label: 'Номер', desc: 'ORD-B', asc: 'ORD-A' },
        { label: 'Дата', desc: 'ORD-A', asc: 'ORD-B' },
        { label: 'Завершить до', desc: 'ORD-A', asc: 'ORD-B' },
        { label: 'Изделие', desc: 'ORD-B', asc: 'ORD-A' },
        { label: 'Заказчик', desc: 'ORD-A', asc: 'ORD-B' }
      ]) {
        const column = header(wrapper, testCase.label)
        await column.trigger('click')
        expect(firstRowText(wrapper)).toContain(testCase.desc)
        await column.trigger('click')
        expect(firstRowText(wrapper)).toContain(testCase.asc)
        await column.trigger('click')
        expect(firstRowText(wrapper)).toContain('ORD-B')
      }
      expect(document.cookie).toContain('orders_sort_v1=')
    })
  })

  it('Observer видит заказы, но не кнопки изменения', async () => {
    const wrapper = mountView([
      { id: '1', number: 'ORD-1', productTypeArticle: 'A', quantity: 100,
        goodQuantity: 40, progressPercent: 40, status: 'Active', dueDate: '2026-08-01T00:00:00Z' }
    ], 'Observer')
    await flushPromises()

    expect(wrapper.text()).toContain('ORD-1')
    // проверяем именно кнопки: «Завершить до» — подпись фильтра, не действие
    const buttons = wrapper.findAll('button').map(b => b.text())
    expect(buttons).toContain('Открыть')
    for (const label of ['Создать заказ', 'Редактировать', 'Завершить', 'Отменить', 'Возобновить']) {
      expect(buttons).not.toContain(label)
    }
  })

  it('Manager видит кнопки изменения', async () => {
    const wrapper = mountView([
      { id: '1', number: 'ORD-1', productTypeArticle: 'A', quantity: 100,
        goodQuantity: 40, progressPercent: 40, status: 'Active', dueDate: '2026-08-01T00:00:00Z' }
    ])
    await flushPromises()

    expect(wrapper.text()).toContain('Создать заказ')
    expect(wrapper.text()).toContain('Редактировать')
  })

  it('загружает и показывает список заказов с прогрессом', async () => {
    const wrapper = mount(OrdersView, {
      global: {
        plugins: [ElementPlus],
        stubs: { 'el-progress': true, 'el-select': true, 'el-option': true }
      }
    })
    await flushPromises()
    expect(wrapper.text()).toContain('ORD-1')
    expect(wrapper.text()).toContain('40')
  })

  it('ограничивает прогресс-бар 100%, но показывает реальные числа в подписи', async () => {
    const wrapper = mountView([
      { id: '2', number: 'ORD-2', productFullArticle: 'B7.RED', productId: 'p-2', productName: 'Красное',
        productTypeId: 'pt-2', quantity: 100,
        goodQuantity: 130, progressPercent: 130, status: 'Active',
        dueDate: '2026-08-01T00:00:00Z' }
    ])
    await flushPromises()

    const progress = wrapper.findComponent({ name: 'ElProgress' })
    expect(progress.props('percentage')).toBe(100)
    expect(wrapper.text()).toContain('130 / 100')
  })

  it('блокирует «Завершить», если годных меньше плана, и разрешает, если план выполнен', async () => {
    const wrapper = mountView([
      { id: '3', number: 'ORD-3', productFullArticle: 'A123.BLK', productId: 'p-1', productName: 'Чёрная',
        productTypeId: 'pt-1', quantity: 100,
        goodQuantity: 40, progressPercent: 40, status: 'Active', dueDate: null },
      { id: '4', number: 'ORD-4', productFullArticle: 'B7.BLU', productId: 'p-3', productName: 'Синее',
        productTypeId: 'pt-2', quantity: 100,
        goodQuantity: 100, progressPercent: 100, status: 'Active', dueDate: null }
    ])
    await flushPromises()

    const buttons = wrapper.findAll('button').filter(b => b.text() === 'Завершить')
    expect(buttons).toHaveLength(2)
    expect(buttons[0].attributes('disabled')).not.toBeUndefined()
    expect(buttons[1].attributes('disabled')).toBeUndefined()
  })

  it('редактирование существующего заказа вызывает ordersApi.update', async () => {
    const wrapper = mountView([
      { id: '5', number: 'ORD-5', productFullArticle: 'A123.BLK', productName: 'Чёрная', quantity: 50,
        goodQuantity: 10, progressPercent: 20, status: 'Active', dueDate: '2026-08-01T00:00:00Z',
        orderDate: '2026-07-01', productTypeId: 'pt-1', productId: 'p-1', note: 'старое примечание' }
    ])
    await flushPromises()

    const editButton = wrapper.findAll('button').find(b => b.text() === 'Редактировать')
    expect(editButton).toBeTruthy()
    await editButton.trigger('click')
    await flushPromises()

    const saveButton = wrapper.findAll('button').find(b => b.text() === 'Сохранить')
    expect(saveButton).toBeTruthy()
    await saveButton.trigger('click')
    await flushPromises()

    expect(ordersApi.update).toHaveBeenCalledWith('5', expect.objectContaining({ number: 'ORD-5' }))
    expect(ordersApi.create).not.toHaveBeenCalled()
  })

  it('форма заказа редактирует заказчика через общие подсказки и отправляет его в API', async () => {
    const row = {
      id: 'customer-1', number: 'ORD-C', customer: 'ООО Заказчик', productFullArticle: 'A123.BLK',
      productName: 'Чёрная', quantity: 50, goodQuantity: 10, progressPercent: 20, status: 'Active',
      dueDate: '2026-08-01T00:00:00Z', productTypeId: 'pt-1', productId: 'p-1'
    }
    const wrapper = mountView([row])
    await flushPromises()
    wrapper.vm.editItem(row)
    await flushPromises()

    expect(wrapper.vm.form.customer).toBe('ООО Заказчик')
    const suggest = wrapper.findComponent(SuggestInput)
    expect(suggest.exists()).toBe(true)
    await suggest.props('fetch')('Заказ')
    expect(productTypesApi.suggestCompanies).toHaveBeenCalledWith('Заказ')

    wrapper.vm.form.customer = 'ООО Новый заказчик'
    await wrapper.vm.save()
    await flushPromises()

    expect(ordersApi.update).toHaveBeenCalledWith('customer-1',
      expect.objectContaining({ customer: 'ООО Новый заказчик' }))
  })

  it('фильтр заказчика передаёт customer/customerEmpty и сохраняет остальные фильтры', async () => {
    const wrapper = mountView([])
    await flushPromises()
    const listCalls = ordersApi.getList.mock.calls.length
    await wrapper.findComponent(CustomerFilterSelect).props('fetch')('Рома')
    expect(ordersApi.getList).toHaveBeenCalledTimes(listCalls)
    wrapper.vm.filters.search = 'ORD'
    wrapper.vm.filters.status = 'Active'

    wrapper.vm.filters.customer = 'ООО Ромашка'
    wrapper.vm.filters.customerEmpty = false
    await wrapper.vm.loadOrders()
    expect(ordersApi.getList).toHaveBeenLastCalledWith({
      status: 'Active', search: 'ORD', customer: 'ООО Ромашка', customerEmpty: undefined
    })

    wrapper.vm.filters.customer = null
    wrapper.vm.filters.customerEmpty = true
    await wrapper.vm.loadOrders()
    expect(ordersApi.getList).toHaveBeenLastCalledWith({
      status: 'Active', search: 'ORD', customer: undefined, customerEmpty: true
    })

    wrapper.vm.filters.customerEmpty = false
    await wrapper.vm.loadOrders()
    expect(ordersApi.getList).toHaveBeenLastCalledWith({
      status: 'Active', search: 'ORD', customer: undefined, customerEmpty: undefined
    })
  })

  it('при смене заказчика A на B поздний ответ A не заменяет строки B', async () => {
    const wrapper = mountView([])
    await flushPromises()
    const a = deferred()
    const b = deferred()
    ordersApi.getList
      .mockImplementationOnce(() => a.promise)
      .mockImplementationOnce(() => b.promise)
    const rowA = raceOrder('race-a')
    const rowB = raceOrder('race-b')

    wrapper.vm.filters.customer = 'Заказчик A'
    const loadA = wrapper.vm.loadOrders()
    wrapper.vm.filters.customer = 'Заказчик B'
    const loadB = wrapper.vm.loadOrders()
    b.resolve({ data: [rowB] })
    await loadB
    await flushPromises()

    expect(wrapper.vm.orders).toEqual([rowB])
    expect(wrapper.vm.loading).toBe(false)

    a.resolve({ data: [rowA] })
    await loadA
    await flushPromises()

    expect(wrapper.vm.orders).toEqual([rowB])
    expect(wrapper.vm.loading).toBe(false)
  })

  it('устаревшая ошибка A не показывается и не сбрасывает loading запроса B', async () => {
    const error = vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
    const wrapper = mountView([])
    await flushPromises()
    const a = deferred()
    const b = deferred()
    ordersApi.getList
      .mockImplementationOnce(() => a.promise)
      .mockImplementationOnce(() => b.promise)
    const rowB = raceOrder('race-b')

    wrapper.vm.filters.customer = 'Заказчик A'
    const loadA = wrapper.vm.loadOrders()
    wrapper.vm.filters.customer = 'Заказчик B'
    const loadB = wrapper.vm.loadOrders()
    a.reject(new Error('старая ошибка'))
    await loadA
    await flushPromises()

    expect(error).not.toHaveBeenCalled()
    expect(wrapper.vm.loading).toBe(true)

    b.resolve({ data: [rowB] })
    await loadB
    await flushPromises()
    expect(wrapper.vm.orders).toEqual([rowB])
    expect(wrapper.vm.loading).toBe(false)
  })

  it('после размонтирования pending rejection не показывает ошибку и не меняет состояние списка', async () => {
    const error = vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
    const pending = deferred()
    ordersApi.getList.mockImplementationOnce(() => pending.promise)
    setActivePinia(createPinia())
    useAuthStore().userRole = 'Manager'
    const wrapper = mount(OrdersView, {
      global: {
        plugins: [ElementPlus],
        stubs: { 'el-select': true, 'el-option': true }
      }
    })
    await flushPromises()
    expect(wrapper.vm.loading).toBe(true)

    wrapper.unmount()
    pending.reject(new Error('сеть'))
    await flushPromises()

    expect(error).not.toHaveBeenCalled()
    expect(wrapper.vm.orders).toEqual([])
    expect(wrapper.vm.loading).toBe(true)
  })

  it('создание заказа без даты проходит и отправляет orderDate: null', async () => {
    const wrapper = mountView([])
    await flushPromises()

    await wrapper.findAll('button').find(b => b.text().includes('Создать заказ')).trigger('click')
    await flushPromises()

    await wrapper.find('input[placeholder="ORD-001"]').setValue('ORD-NODATE')
    wrapper.vm.form.dueDate = '2026-08-01'
    wrapper.vm.form.productTypeId = 'pt-1'
    await flushPromises()
    wrapper.vm.form.productId = 'p-1'
    await flushPromises()

    await wrapper.findAll('button').find(b => b.text() === 'Сохранить').trigger('click')
    await flushPromises()

    expect(ordersApi.create).toHaveBeenCalledWith(
      expect.objectContaining({ number: 'ORD-NODATE', orderDate: null })
    )
  })

  it('очистка даты при редактировании шлёт clearOrderDate: true', async () => {
    const wrapper = mountView([
      { id: '6', number: 'ORD-6', quantity: 5, goodQuantity: 0, progressPercent: 0, status: 'Active',
        dueDate: '2026-08-01T00:00:00Z', orderDate: '2026-07-01', productTypeId: 'pt-1', productId: 'p-1' }
    ])
    await flushPromises()

    await wrapper.findAll('button').find(b => b.text() === 'Редактировать').trigger('click')
    await flushPromises()
    wrapper.vm.form.orderDate = null
    await wrapper.findAll('button').find(b => b.text() === 'Сохранить').trigger('click')
    await flushPromises()

    expect(ordersApi.update).toHaveBeenCalledWith('6',
      expect.objectContaining({ orderDate: null, clearOrderDate: true }))
  })

  it('создание заказа отправляет orderDate (а не date) в ordersApi.create', async () => {
    const wrapper = mountView([])
    await flushPromises()

    const createButton = wrapper.findAll('button').find(b => b.text().includes('Создать заказ'))
    expect(createButton).toBeTruthy()
    await createButton.trigger('click')
    await flushPromises()

    await wrapper.find('input[placeholder="ORD-001"]').setValue('ORD-NEW')
    // Дата/срок/тип изделия не заполняем через UI (el-date-picker/el-select застублены) —
    // подставляем значения напрямую через vm, чтобы обойти валидацию формы и проверить payload.
    wrapper.vm.form.orderDate = '2026-07-27'
    wrapper.vm.form.dueDate = '2026-08-01'
    wrapper.vm.form.productTypeId = 'pt-1'
    await flushPromises()
    wrapper.vm.form.productId = 'p-1'
    await flushPromises()

    const saveButton = wrapper.findAll('button').find(b => b.text() === 'Сохранить')
    expect(saveButton).toBeTruthy()
    await saveButton.trigger('click')
    await flushPromises()

    expect(ordersApi.create).toHaveBeenCalledWith(
      expect.objectContaining({ orderDate: '2026-07-27' })
    )
    const callArg = ordersApi.create.mock.calls[0][0]
    expect(callArg.date).toBeUndefined()
  })

  describe('разметка и заказчик в форме заказа', () => {
    async function openCreate() {
      const wrapper = mountView([])
      await flushPromises()
      await wrapper.findAll('button').find(b => b.text().includes('Создать заказ')).trigger('click')
      await flushPromises()
      return wrapper
    }

    it('располагает номер и дату на одной строке, а остальные поля — в заданном порядке', async () => {
      const wrapper = await openCreate()
      const allItems = wrapper.findAllComponents({ name: 'ElFormItem' })
      const numberIndex = allItems.findIndex(item => item.props('label') === 'Номер')
      const items = allItems.slice(numberIndex)

      expect(items.map(item => item.props('label'))).toEqual([
        'Номер', 'Дата', 'Тип изделия', 'Изделие', 'Заказчик', 'Количество', 'Завершить до', 'Примечание'
      ])
      const numberRow = items.find(item => item.props('label') === 'Номер').element.closest('.el-row')
      const dateRow = items.find(item => item.props('label') === 'Дата').element.closest('.el-row')
      expect(numberRow).not.toBeNull()
      expect(dateRow).toBe(numberRow)
    })

    it('при выборе типа с заказчиком заменяет введённое вручную значение', async () => {
      const wrapper = await openCreate()
      wrapper.vm.form.customer = 'Введено вручную'
      wrapper.vm.form.productTypeId = 'pt-1'
      await flushPromises()

      expect(wrapper.vm.form.customer).toBe('ООО Заказчик типа')
    })

    it('при выборе типа без заказчика сохраняет введённое вручную значение', async () => {
      const wrapper = await openCreate()
      wrapper.vm.form.customer = 'Введено вручную'
      wrapper.vm.form.productTypeId = 'pt-2'
      await flushPromises()

      expect(wrapper.vm.form.customer).toBe('Введено вручную')
    })
  })

  describe('выбор типа изделия', () => {
    it('показывает артикул с наименованием и фильтрует список по частичному совпадению с обоими полями', async () => {
      productTypesApi.getList.mockResolvedValueOnce({ data: [
        { id: 'pt-1', article: 'КР-10', name: 'Крышка', products: [] },
        { id: 'pt-2', article: 'КР-20', name: 'Ведро', products: [] },
        { id: 'pt-3', article: 'БЛ-30', name: 'Крышка большая', products: [] }
      ] })
      setActivePinia(createPinia())
      useAuthStore().userRole = 'Manager'
      ordersApi.getList.mockResolvedValueOnce({ data: [] })
      const wrapper = mount(OrdersView, {
        global: { plugins: [ElementPlus], stubs: { 'el-progress': true, Plus: true } }
      })
      await flushPromises()
      wrapper.vm.showCreateModal()
      await flushPromises()

      const typeSelect = wrapper.findAllComponents({ name: 'ElSelect' })
        .find(select => select.props('placeholder') === 'Выберите тип изделия')
      const optionValues = () => typeSelect.findAllComponents({ name: 'ElOption' })
        .map(option => option.props('value'))
      expect(typeSelect.findAllComponents({ name: 'ElOption' })
        .map(option => option.props('label'))).toEqual([
        'КР-10 — Крышка',
        'КР-20 — Ведро',
        'БЛ-30 — Крышка большая'
      ])

      const filter = typeSelect.props('filterMethod')
      expect(filter).toBeTypeOf('function')

      filter('крыш')
      await flushPromises()
      expect(optionValues()).toEqual(['pt-1', 'pt-3'])

      filter('кр-')
      await flushPromises()
      expect(optionValues()).toEqual(['pt-1', 'pt-2'])

      filter('')
      await flushPromises()
      expect(optionValues()).toEqual(['pt-1', 'pt-2', 'pt-3'])
    })
  })

  describe('выбор изделия', () => {
    async function openCreate() {
      const wrapper = mountView([])
      await flushPromises()
      await wrapper.findAll('button').find(b => b.text().includes('Создать заказ')).trigger('click')
      await flushPromises()
      return wrapper
    }

    it('поле «Изделие» заблокировано, пока не выбран тип', async () => {
      const wrapper = await openCreate()
      expect(wrapper.findAll('el-select-stub').at(-1).attributes('disabled')).toBe('true')
      wrapper.vm.form.productTypeId = 'pt-1'
      await flushPromises()
      expect(wrapper.findAll('el-select-stub').at(-1).attributes('disabled')).toBe('false')
    })

    it('тип с одним активным изделием подставляет его', async () => {
      const wrapper = await openCreate()
      wrapper.vm.form.productTypeId = 'pt-1'
      await flushPromises()
      expect(wrapper.vm.form.productId).toBe('p-1')
    })

    it('тип с двумя активными изделиями не подставляет, архивное не в опциях', async () => {
      const wrapper = await openCreate()
      wrapper.vm.form.productTypeId = 'pt-2'
      await flushPromises()
      expect(wrapper.vm.form.productId).toBeNull()
      expect(wrapper.vm.productOptions.map(p => p.id)).toEqual(['p-2', 'p-3'])
    })

    it('смена типа сбрасывает изделие', async () => {
      const wrapper = await openCreate()
      wrapper.vm.form.productTypeId = 'pt-1'
      await flushPromises()
      expect(wrapper.vm.form.productId).toBe('p-1')
      wrapper.vm.form.productTypeId = 'pt-2'
      await flushPromises()
      expect(wrapper.vm.form.productId).toBeNull()
    })

    it('создание шлёт productId, а не productTypeId', async () => {
      const wrapper = await openCreate()
      await wrapper.find('input[placeholder="ORD-001"]').setValue('ORD-P')
      wrapper.vm.form.dueDate = '2026-08-01'
      wrapper.vm.form.productTypeId = 'pt-1'
      await flushPromises()
      await wrapper.findAll('button').find(b => b.text() === 'Сохранить').trigger('click')
      await flushPromises()
      const arg = ordersApi.create.mock.calls[0][0]
      expect(arg).toEqual(expect.objectContaining({ productId: 'p-1' }))
      expect(arg).not.toHaveProperty('productTypeId')
    })

    it('колонка «Изделие» показывает полный артикул', async () => {
      const wrapper = mount(OrdersView, {
        global: { plugins: [ElementPlus], stubs: { 'el-progress': true, 'el-select': true, 'el-option': true } }
      })
      await flushPromises()
      expect(wrapper.text()).toContain('A123.BLK')
    })

    it('редактирование заполняет тип и изделие из строки', async () => {
      const wrapper = mountView([
        { id: '7', number: 'ORD-7', quantity: 5, goodQuantity: 0, progressPercent: 0, status: 'Active',
          dueDate: '2026-08-01T00:00:00Z', productTypeId: 'pt-2', productId: 'p-3' }
      ])
      await flushPromises()
      await wrapper.findAll('button').find(b => b.text() === 'Редактировать').trigger('click')
      await flushPromises()
      expect(wrapper.vm.form.productTypeId).toBe('pt-2')
      expect(wrapper.vm.form.productId).toBe('p-3')
    })

    it('редактирование заказа с архивным изделием сохраняет productId и добавляет его в опции', async () => {
      const wrapper = mountView([
        { id: '8', number: 'ORD-8', productFullArticle: 'B7.OLD', productId: 'p-4', productName: 'Старое',
          productTypeId: 'pt-2', quantity: 5, goodQuantity: 0, progressPercent: 0, status: 'Active',
          dueDate: '2026-08-01T00:00:00Z' }
      ])
      await flushPromises()
      await wrapper.findAll('button').find(b => b.text() === 'Редактировать').trigger('click')
      await flushPromises()

      expect(wrapper.vm.form.productId).toBe('p-4')
      // el-select застуб не рендерит слоты, поэтому проверяем список опций, из которого строится шаблон
      expect(wrapper.vm.productOptions).toContainEqual(
        expect.objectContaining({ id: 'p-4', fullArticle: 'B7.OLD', name: 'Старое', isActive: false })
      )
    })
  })
})
