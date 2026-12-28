// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus from 'element-plus'
import OrderDetailModal from '../OrderDetailModal.vue'
import TaskFormModal from '@/views/tasks/TaskFormModal.vue'
import { useAuthStore } from '@/stores/auth'

vi.mock('@/api/orders', () => ({
  ordersApi: {
    getById: vi.fn(() => Promise.resolve({ data: {
      id: '1', number: 'ORD-1', quantity: 100, producedQuantity: 110,
      defectQuantity: 10, goodQuantity: 100, progressPercent: 100, status: 'Active',
      productId: 'p-1', productTypeId: 'pt-1', productFullArticle: 'A123.BLK', dueDate: '2026-08-01T00:00:00Z',
      tasks: [
        { taskId: 't1', immName: 'ТПА-1', moldName: 'ПФ-1', productFullArticle: 'A123.BLK', planQuantity: 60, actualQuantity: 60, defectQuantity: 0, status: 'Completed' }
      ]
    } })),
    detachTask: vi.fn(() => Promise.resolve({ data: {} })),
    attachTask: vi.fn(() => Promise.resolve({ data: {} })),
  }
}))

vi.mock('@/api/tasks', () => ({
  tasksApi: {
    getList: vi.fn(() => Promise.resolve({ data: [] }))
  }
}))

vi.mock('@/api/molds', () => ({
  moldsApi: {
    getList: vi.fn(() => Promise.resolve({ data: [] }))
  }
}))

import { ordersApi } from '@/api/orders'
import { tasksApi } from '@/api/tasks'
import { moldsApi } from '@/api/molds'

function mountModal(role = 'Manager', props = {}) {
  setActivePinia(createPinia())
  useAuthStore().userRole = role
  return mount(OrderDetailModal, {
    props: { modelValue: true, orderId: '1', ...props },
    global: {
      plugins: [ElementPlus],
      stubs: { 'el-progress': true, TaskFormModal: true }
    }
  })
}

function findButton(wrapper, text) {
  return wrapper.findAll('button').find(b => b.text() === text)
}

describe('OrderDetailModal', () => {
  beforeEach(() => vi.clearAllMocks())

  it('«Показать на план-графике» — только со страницы заказов, в том числе у Observer', async () => {
    const plain = mountModal()
    await flushPromises()
    expect(findButton(plain, 'Показать на план-графике')).toBeUndefined()

    const w = mountModal('Observer', { ganttLink: true })
    await flushPromises()
    await findButton(w, 'Показать на план-графике').trigger('click')
    expect(w.emitted('show-on-gantt')).toEqual([['1']])
  })

  it('план и нехватка: итог, сколько не выпущено, выделение; у закрытого заказа не показываются', async () => {
    const base = (await ordersApi.getById()).data
    ordersApi.getById.mockResolvedValueOnce({ data: { ...base, goodQuantity: 65, finishedGoodQuantity: 40, unfinishedPlanQuantity: 50, shortageQuantity: 10 } })
    const w = mountModal()
    await flushPromises()
    expect(w.find('[data-test="planned"]').text()).toBe('90')
    expect(w.find('[data-test="not-produced"]').text()).toBe('25')
    expect(w.find('[data-test="shortage"]').text()).toBe('10')
    expect(w.find('[data-test="shortage"]').classes()).toContain('text-orange-700')

    ordersApi.getById.mockResolvedValueOnce({ data: { ...base, goodQuantity: 95, finishedGoodQuantity: 40, unfinishedPlanQuantity: 50 } })
    const over = mountModal()
    await flushPromises()
    expect(over.find('[data-test="not-produced"]').text()).toBe('0')

    ordersApi.getById.mockResolvedValueOnce({ data: { ...base, status: 'Completed' } })
    const done = mountModal()
    await flushPromises()
    expect(done.find('[data-test="planned"]').exists()).toBe(false)
    expect(done.find('[data-test="shortage"]').exists()).toBe(false)
  })

  it('номер и дата заказа — в заголовке; без даты — только номер', async () => {
    const base = (await ordersApi.getById()).data
    const heading = (w) => w.find('.el-dialog__title').text()
    ordersApi.getById.mockReturnValueOnce(new Promise(() => {})) // ещё не загружен
    const pending = mountModal()
    await flushPromises()
    expect(heading(pending)).toBe('Карточка заказа')

    const w = mountModal()
    await flushPromises()
    expect(heading(w)).toBe('Карточка заказа № ORD-1')

    ordersApi.getById.mockResolvedValueOnce({ data: { ...base, orderDate: '2026-07-15T12:00:00Z' } })
    const dated = mountModal()
    await flushPromises()
    expect(heading(dated)).toBe('Карточка заказа № ORD-1 от 15.07.2026')
  })

  it('readonly: менеджер видит данные без кнопок изменения', async () => {
    const w = mountModal('Manager', { readonly: true })
    await flushPromises()
    expect(w.text()).toContain('ТПА-1')
    for (const text of ['Создать задание', 'Привязать существующее', 'Отвязать']) expect(findButton(w, text), text).toBeUndefined()
  })

  it('показывает разбивку прогресса и список заданий', async () => {
    const wrapper = mountModal()
    await flushPromises()
    expect(wrapper.text()).toContain('ТПА-1')
    expect(wrapper.text()).toContain('100') // годных
  })

  it('отвязывает задание по кнопке «Отвязать»', async () => {
    const wrapper = mountModal()
    await flushPromises()

    const detachButton = findButton(wrapper, 'Отвязать')
    expect(detachButton).toBeTruthy()
    await detachButton.trigger('click')
    await flushPromises()

    expect(ordersApi.detachTask).toHaveBeenCalledWith('1', 't1')
    expect(wrapper.emitted('updated')).toBeTruthy()
  })

  it('на активном заказе кнопки создания и привязки доступны', async () => {
    const wrapper = mountModal()
    await flushPromises()

    expect(findButton(wrapper, 'Создать задание').element.disabled).toBe(false)
    expect(findButton(wrapper, 'Привязать существующее').element.disabled).toBe(false)
  })

  it.each(['Completed', 'Cancelled'])(
    'на заказе в статусе %s обе кнопки заблокированы',
    async (status) => {
      ordersApi.getById.mockResolvedValueOnce({ data: {
        id: '1', number: 'ORD-1', quantity: 100, producedQuantity: 100,
        defectQuantity: 0, goodQuantity: 100, progressPercent: 100, status,
        productId: 'p-1', productTypeId: 'pt-1', productFullArticle: 'A123.BLK',
        dueDate: '2026-08-01T00:00:00Z', tasks: []
      } })

      const wrapper = mountModal()
      await flushPromises()

      expect(findButton(wrapper, 'Создать задание').element.disabled).toBe(true)
      expect(findButton(wrapper, 'Привязать существующее').element.disabled).toBe(true)
    }
  )

  it('по кнопке «Создать задание» открывает форму с заказом текущей карточки', async () => {
    const wrapper = mountModal()
    await flushPromises()

    await findButton(wrapper, 'Создать задание').trigger('click')
    await flushPromises()

    const form = wrapper.findComponent(TaskFormModal)
    expect(form.props('modelValue')).toBe(true)
    expect(form.props('lockedOrder')).toEqual({
      id: '1',
      number: 'ORD-1',
      productId: 'p-1',
      productTypeId: 'pt-1',
      productFullArticle: 'A123.BLK'
    })
  })

  it('кандидаты на привязку — задания без заказа с тем же изделием, без запроса ПФ', async () => {
    tasksApi.getList.mockResolvedValueOnce({ data: [
      { id: 'a', immName: 'ТПА-1', moldName: 'ПФ-1', productId: 'p-1', productFullArticle: 'A123.BLK' },
      { id: 'b', immName: 'ТПА-2', moldName: 'ПФ-2', productId: 'p-2', productFullArticle: 'A123.RED' },
      { id: 'c', immName: 'ТПА-3', moldName: 'ПФ-3', productId: 'p-1', productFullArticle: 'A123.BLK', orderId: 'x' }
    ] })
    const wrapper = mountModal()
    await flushPromises()
    await findButton(wrapper, 'Привязать существующее').trigger('click')
    await flushPromises()
    expect(wrapper.vm.attachableTasks.map(t => t.id)).toEqual(['a'])
    expect(moldsApi.getList).not.toHaveBeenCalled()
  })

  it('в таблице заданий колонка «Изделие» — полный артикул', async () => {
    const wrapper = mountModal()
    await flushPromises()
    const table = wrapper.find('.el-table')
    expect(table.text()).toContain('Изделие')
    expect(table.text()).toContain('A123.BLK')
  })

  it('после создания задания перечитывает заказ и эмитит updated', async () => {
    const wrapper = mountModal()
    await flushPromises()
    expect(ordersApi.getById).toHaveBeenCalledTimes(1)

    wrapper.findComponent(TaskFormModal).vm.$emit('success')
    await flushPromises()

    expect(ordersApi.getById).toHaveBeenCalledTimes(2)
    expect(wrapper.emitted('updated')).toBeTruthy()
  })

  it('Observer не видит создание, привязку и отвязку заданий', async () => {
    const wrapper = mountModal('Observer')
    await flushPromises()

    expect(wrapper.text()).toContain('ТПА-1')
    expect(findButton(wrapper, 'Создать задание')).toBeUndefined()
    expect(findButton(wrapper, 'Привязать существующее')).toBeUndefined()
    expect(findButton(wrapper, 'Отвязать')).toBeUndefined()
  })

  it.each([[9, true], [0, false]])('брак при наладке %i — подпись видна: %s', async (value, shown) => {
    const { data } = await ordersApi.getById()
    ordersApi.getById.mockResolvedValueOnce({ data: { ...data, setupDefectQuantity: value } })
    const w = mountModal()
    await flushPromises()

    const line = w.find('[data-test="setup-defect"]')
    expect(line.exists()).toBe(shown)
    expect(w.text().includes('Брак при наладке')).toBe(shown)
    if (shown) expect(line.text()).toBe('Брак при наладке: 9')
    // обычный брак не меняется
    expect(w.text()).toMatch(/Брак\s*10/)
  })
})
