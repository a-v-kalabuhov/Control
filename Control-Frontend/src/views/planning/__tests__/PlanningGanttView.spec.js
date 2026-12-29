// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus from 'element-plus'
import PlanningGanttView from '../PlanningGanttView.vue'
import GanttBoard from '@/components/planning/GanttBoard.vue'
import OrderDetailModal from '@/components/orders/OrderDetailModal.vue'
import GanttLegend from '@/components/planning/GanttLegend.vue'
import TaskDetailModal from '@/views/tasks/TaskDetailModal.vue'
import { useTasksStore } from '@/stores/tasks'

vi.mock('@/api/planning', () => ({
  planningApi: {
    getBoard: vi.fn(() => Promise.resolve({ data: {
      from: '2026-10-12T00:00:00Z', to: '2026-10-19T00:00:00Z', now: '2026-10-15T10:00:00Z',
      rows: [{ imm: { id: 'i1', name: 'ТПА-1', isActive: true }, tasks: [] }]
    } })),
    getOrdersBoard: vi.fn(),
    getConflicts: vi.fn(() => Promise.resolve({ data: { taskCount: 0, planCount: 0, deviationCount: 0, items: [] } }))
  }
}))
vi.mock('@/api/shifts', () => ({
  shiftsApi: { getShifts: vi.fn(() => Promise.resolve({ data: [{ startMinutes: 480, durationMinutes: 720 }] })) }
}))
import { planningApi } from '@/api/planning'

const mountView = (props = {}) => mount(PlanningGanttView, {
  props,
  global: {
    plugins: [ElementPlus],
    stubs: { OrderDetailModal: true, TaskDetailModal: true, TaskFormModal: true, IssueTaskDialog: true }
  }
})

const boardWith = (name) => ({ data: {
  from: '2026-10-12T00:00:00Z', to: '2026-10-19T00:00:00Z', now: '2026-10-15T10:00:00Z',
  rows: [{ imm: { id: name, name, isActive: true }, tasks: [] }]
} })


describe('PlanningGanttView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval', 'Date'] })
    vi.setSystemTime(new Date(2026, 9, 15, 10, 0))
    vi.clearAllMocks()
    planningApi.getBoard.mockImplementation(() => Promise.resolve(boardWith('ТПА-1')))
  })
  afterEach(() => {
    vi.useRealTimers()
    document.cookie = 'gantt_mode_v1=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/'
  })

  const lastFrom = () => new Date(planningApi.getBoard.mock.calls.at(-1)[0].from)
  const setScale = async (w, value) => {
    await w.find(`input[type="radio"][value="${value}"]`).setValue(true)
    await flushPromises()
  }

  it('по умолчанию — 7 суток со вчерашнего дня, строки ТПА', async () => {
    const w = mountView()
    await flushPromises()

    const { from, to } = planningApi.getBoard.mock.calls.at(-1)[0]
    expect(new Date(from)).toEqual(new Date(2026, 9, 14))
    expect(new Date(to)).toEqual(new Date(2026, 9, 21))
    expect(w.text()).toContain('ТПА-1')
    expect(w.text()).toContain('14.10.2026 — 20.10.2026')
  })

  it('«По заказам» загружает доску заказов, выбор режима запоминается', async () => {
    planningApi.getOrdersBoard.mockResolvedValue({ data: {
      board: boardWith('ТПА-1').data,
      orders: [{ id: 'o1', number: 'З-7', orderDate: null, dueDate: '2026-10-20', dueAt: '2026-10-19T21:00:00Z', status: 'Active',
        quantity: 100, coveredQuantity: 0, shortageQuantity: 100, lateSeconds: null, tasks: [] }]
    } })
    const w = mountView()
    await flushPromises()
    await w.find('input[type="radio"][value="orders"]').setValue(true)
    await flushPromises()

    expect(planningApi.getOrdersBoard).toHaveBeenCalledWith(planningApi.getBoard.mock.calls.at(-1)[0])
    expect(w.find('[data-order-id="o1"]').text()).toContain('№ З-7')
    expect(w.findComponent(GanttBoard).exists()).toBe(false)
    expect(w.find('[data-test="order-warnings-banner"]').text()).toContain('1 заказ требует внимания')

    const boardCalls = planningApi.getBoard.mock.calls.length
    const again = mountView()
    await flushPromises()
    expect(again.find('[data-order-id="o1"]').exists()).toBe(true)
    expect(planningApi.getBoard.mock.calls.length).toBe(boardCalls)
  })

  it('фильтр заказов есть только в режиме «По заказам»; переход к скрытому заказу сбрасывает его', async () => {
    const o = (id, status, shortageQuantity) => ({ id, number: id, orderDate: null, dueDate: '2026-10-20', dueAt: '2026-10-19T21:00:00Z',
      status, quantity: 100, coveredQuantity: 0, shortageQuantity, lateSeconds: null, tasks: [] })
    planningApi.getOrdersBoard.mockResolvedValue({ data: {
      board: boardWith('ТПА-1').data, orders: [o('a', 'Active', 100), o('c', 'Completed', 0)] } })
    const w = mountView()
    await flushPromises()
    expect(w.find('[data-test="order-filter"]').exists()).toBe(false)
    await w.find('input[type="radio"][value="orders"]').setValue(true)
    await flushPromises()
    const shown = () => w.findAll('[data-order-id]').map(b => b.attributes('data-order-id'))
    expect(shown()).toEqual(['a', 'c'])

    await w.find('input[type="radio"][value="active"]').setValue(true)
    expect(shown()).toEqual(['a'])
    await w.find('input[type="radio"][value="completed"]').setValue(true)
    expect(shown()).toEqual(['c'])

    Element.prototype.scrollIntoView = vi.fn()
    await w.find('[data-test="order-warnings-toggle"]').trigger('click')
    await w.find('[data-test="order-warning-row"]').trigger('click')
    await flushPromises()
    expect(shown()).toEqual(['a', 'c'])
    expect(Element.prototype.scrollIntoView).toHaveBeenCalled()
  })

  it('ссылка на заказ открывает «По заказам» с периодом по умолчанию и прокручивает к заказу', async () => {
    planningApi.getOrdersBoard.mockResolvedValue({ data: {
      board: boardWith('ТПА-1').data,
      orders: [{ id: 'o9', number: 'З-9', orderDate: null, dueDate: '2026-09-20', dueAt: '2026-09-19T21:00:00Z', status: 'Completed',
        quantity: 100, coveredQuantity: 100, shortageQuantity: 0, lateSeconds: null, tasks: [] }]
    } })
    const scrolled = []
    Element.prototype.scrollIntoView = function () { scrolled.push(this.getAttribute('data-order-id')) }
    const w = mountView({ orderId: 'o9' })
    await flushPromises()

    expect(planningApi.getBoard).not.toHaveBeenCalled()
    const params = planningApi.getOrdersBoard.mock.calls.at(-1)[0]
    expect(params.orderId).toBe('o9')
    expect(new Date(params.from)).toEqual(new Date(2026, 9, 14))
    expect(scrolled).toEqual(['o9'])
    expect(w.find('[data-order-id="o9"]').classes()).toContain('bundle--active')

    await w.find('[data-test="open-order"]').trigger('click')
    const card = w.findComponent(OrderDetailModal)
    expect(card.props()).toMatchObject({ modelValue: true, orderId: 'o9', readonly: true, ganttLink: false })
    expect(document.cookie).not.toContain('gantt_mode_v1') // ссылка не меняет запомненный режим
  })

  it('показывает легенду диаграммы вне прокручиваемой карточки', async () => {
    const w = mountView()
    await flushPromises()

    const legend = w.findComponent(GanttLegend)
    expect(legend.exists()).toBe(true)
    expect(legend.element.closest('.gantt-card')).toBeNull()
  })

  it('«→» сдвигает неделю на сутки, месяц — на 7 суток; «Сегодня» возвращает к началу по умолчанию', async () => {
    const w = mountView()
    await flushPromises()

    await w.find('[data-test="next"]').trigger('click')
    await flushPromises()
    expect(lastFrom()).toEqual(new Date(2026, 9, 15))

    await setScale(w, 'month')
    expect(lastFrom()).toEqual(new Date(2026, 9, 15)) // смена режима сохраняет первый день
    await w.find('[data-test="next"]').trigger('click')
    await flushPromises()
    expect(lastFrom()).toEqual(new Date(2026, 9, 22))

    await w.find('[data-test="today"]').trigger('click')
    await flushPromises()
    expect(lastFrom()).toEqual(new Date(2026, 9, 14))
  })

  it('без выбранного дня «Сутки» показывают текущие, а не вчерашние', async () => {
    const w = mountView()
    await flushPromises()
    await setScale(w, 'day')
    expect(lastFrom()).toEqual(new Date(2026, 9, 15, 8))
  })

  it('дата начала: период с выбранного дня во всех режимах', async () => {
    const w = mountView()
    await flushPromises()

    w.findComponent({ name: 'ElDatePicker' }).vm.$emit('update:modelValue', new Date(2026, 10, 5))
    await flushPromises()
    expect(lastFrom()).toEqual(new Date(2026, 10, 5))

    await setScale(w, 'day')
    expect(lastFrom()).toEqual(new Date(2026, 10, 5, 8))
  })

  it('обновляется раз в 60 секунд', async () => {
    mountView()
    await flushPromises()
    const calls = planningApi.getBoard.mock.calls.length

    vi.advanceTimersByTime(60_000)
    await flushPromises()

    expect(planningApi.getBoard.mock.calls.length).toBe(calls + 1)
  })

  it('устаревший ответ не перезаписывает доску нового периода', async () => {
    const pending = []
    planningApi.getBoard.mockImplementation(() => new Promise(resolve => pending.push(resolve)))
    const w = mountView()
    await flushPromises()
    pending.splice(0).forEach(r => r(boardWith('ТПА-БАЗА')))
    await flushPromises()

    await w.find('[data-test="next"]').trigger('click')
    await w.find('[data-test="next"]').trigger('click')
    await flushPromises()
    expect(pending.length).toBeGreaterThanOrEqual(2)
    const older = pending[0]
    const newer = pending[pending.length - 1]

    newer(boardWith('ТПА-НОВЫЙ'))
    await flushPromises()
    older(boardWith('ТПА-СТАРЫЙ'))
    await flushPromises()

    expect(w.text()).toContain('ТПА-НОВЫЙ')
    expect(w.text()).not.toContain('ТПА-СТАРЫЙ')
  })

  it('размонтирование до окончания загрузки не оставляет таймер', async () => {
    const w = mountView()
    w.unmount()
    await flushPromises()
    const calls = planningApi.getBoard.mock.calls.length

    vi.advanceTimersByTime(60_000)
    await flushPromises()

    expect(planningApi.getBoard.mock.calls.length).toBe(calls)
  })
  describe('карточка задания', () => {
    const boardWithTask = (task) => ({ data: {
      from: '2026-10-12T00:00:00Z', to: '2026-10-19T00:00:00Z', now: '2026-10-15T10:00:00Z',
      rows: [{ imm: { id: 'i1', name: 'ТПА-1', isActive: true }, tasks: [{ task }] }]
    } })
    const mountWithStubbedBoard = () => mount(PlanningGanttView, {
      global: {
        plugins: [ElementPlus],
        stubs: { GanttBoard: true, TaskDetailModal: true, TaskFormModal: true, IssueTaskDialog: true }
      }
    })
    const openCard = async (w, task) => {
      w.findComponent(GanttBoard).vm.$emit('select', task)
      await flushPromises()
    }

    it('замена ингредиента обновляет карточку и доску, игнорируя более старую загрузку', async () => {
      const staleTask = { id: 't1', recipeIngredients: [{ id: 'old' }] }
      const replacedTask = { id: 't1', recipeIngredients: [{ id: 'new' }] }
      const pending = []
      planningApi.getBoard.mockImplementation(() => new Promise(resolve => pending.push(resolve)))
      const w = mountWithStubbedBoard()
      await flushPromises()
      pending[0](boardWithTask(staleTask))
      await flushPromises()
      await openCard(w, staleTask)

      vi.advanceTimersByTime(60_000)
      await flushPromises()
      expect(pending).toHaveLength(2)
      w.findComponent(TaskDetailModal).vm.$emit('recipe-changed', replacedTask)
      await flushPromises()

      expect(w.findComponent(TaskDetailModal).props('task')).toEqual(replacedTask)
      expect(pending).toHaveLength(3)
      pending[2](boardWithTask(replacedTask))
      await flushPromises()
      pending[1](boardWithTask(staleTask))
      await flushPromises()

      expect(w.findComponent(TaskDetailModal).props('task')).toEqual(replacedTask)
      const board = w.findComponent(GanttBoard).props('board')
      expect(board.rows[0].tasks[0].task).toEqual(replacedTask)

      w.findComponent(TaskDetailModal).vm.$emit('update:modelValue', false)
      await flushPromises()
      await openCard(w, w.findComponent(GanttBoard).props('board').rows[0].tasks[0].task)
      expect(w.findComponent(TaskDetailModal).props('task')).toEqual(replacedTask)
    })

    it('поздний ответ замены старого задания не переключает открытую карточку нового', async () => {
      const taskA = { id: 'task-a', planQuantity: 1 }
      const taskB = { id: 'task-b', planQuantity: 2 }
      const w = mountWithStubbedBoard()
      await flushPromises()
      await openCard(w, taskA)
      await openCard(w, taskB)

      w.findComponent(TaskDetailModal).vm.$emit('recipe-changed', { id: 'task-a', planQuantity: 3 })
      await flushPromises()

      expect(w.findComponent(TaskDetailModal).props('task')).toEqual(taskB)
    })

    it('неудачное закрытие оставляет карточку открытой и не перезагружает доску', async () => {
      planningApi.getBoard.mockImplementation(() => Promise.resolve(boardWithTask({ id: 't1', planQuantity: 1 })))
      const w = mountWithStubbedBoard()
      await flushPromises()
      vi.spyOn(useTasksStore(), 'closeTask').mockResolvedValue({ success: false, message: 'x' })
      await openCard(w, { id: 't1' })
      const calls = planningApi.getBoard.mock.calls.length

      w.findComponent(TaskDetailModal).vm.$emit('close', { id: 't1' }, 'причина')
      await flushPromises()

      expect(w.findComponent(TaskDetailModal).props('modelValue')).toBe(true)
      expect(planningApi.getBoard.mock.calls.length).toBe(calls)
    })

    it('успешное закрытие скрывает карточку и перезагружает доску', async () => {
      planningApi.getBoard.mockImplementation(() => Promise.resolve(boardWithTask({ id: 't1', planQuantity: 1 })))
      const w = mountWithStubbedBoard()
      await flushPromises()
      vi.spyOn(useTasksStore(), 'closeTask').mockResolvedValue({ success: true })
      await openCard(w, { id: 't1' })
      const calls = planningApi.getBoard.mock.calls.length

      w.findComponent(TaskDetailModal).vm.$emit('close', { id: 't1' }, 'причина')
      await flushPromises()

      expect(w.findComponent(TaskDetailModal).props('modelValue')).toBe(false)
      expect(planningApi.getBoard.mock.calls.length).toBe(calls + 1)
    })

    it('завершение наладки скрывает карточку и перезагружает доску', async () => {
      planningApi.getBoard.mockImplementation(() => Promise.resolve(boardWithTask({ id: 't1', planQuantity: 1 })))
      const w = mountWithStubbedBoard()
      await flushPromises()
      await openCard(w, { id: 't1' })
      const calls = planningApi.getBoard.mock.calls.length

      w.findComponent(TaskDetailModal).vm.$emit('setup-completed', 't1')
      await flushPromises()

      expect(w.findComponent(TaskDetailModal).props('modelValue')).toBe(false)
      expect(planningApi.getBoard.mock.calls.length).toBe(calls + 1)
    })

    it('открытая карточка обновляется свежими данными после перезагрузки доски', async () => {
      planningApi.getBoard.mockImplementation(() => Promise.resolve(boardWithTask({ id: 't1', planQuantity: 1 })))
      const w = mountWithStubbedBoard()
      await flushPromises()
      await openCard(w, { id: 't1', planQuantity: 1 })

      planningApi.getBoard.mockImplementation(() => Promise.resolve(boardWithTask({ id: 't1', planQuantity: 2 })))
      vi.advanceTimersByTime(60_000)
      await flushPromises()

      expect(w.findComponent(TaskDetailModal).props('task').planQuantity).toBe(2)
    })

    it('если задание пропало с доски, остаётся старый снимок', async () => {
      planningApi.getBoard.mockImplementation(() => Promise.resolve(boardWithTask({ id: 't1', planQuantity: 1 })))
      const w = mountWithStubbedBoard()
      await flushPromises()
      await openCard(w, { id: 't1', planQuantity: 1 })

      planningApi.getBoard.mockImplementation(() => Promise.resolve(boardWith('ТПА-1')))
      vi.advanceTimersByTime(60_000)
      await flushPromises()

      expect(w.findComponent(TaskDetailModal).props('task').planQuantity).toBe(1)
    })
  })

  describe('показ конфликта', () => {
    const ref = (id, immId) => ({ id, immId, immName: immId, moldName: 'ПФ', plannedStartAt: '2026-10-01T00:00:00Z' })
    const conflict = {
      kind: 'Plan', resource: 'Mold', task: ref('t1', 'i1'), other: ref('t2', 'i2'), overlapSeconds: 3600,
      overlapStart: new Date(2026, 9, 28, 10).toISOString(), overlapEnd: new Date(2026, 9, 28, 11).toISOString()
    }
    const task = (id) => ({
      task: { id, status: 'Planned', planQuantity: 1 },
      plan: { setupStart: conflict.overlapStart, setupEnd: conflict.overlapEnd }, fact: {}
    })
    const conflictsResponse = (items) => ({ data: { taskCount: items.length * 2, planCount: items.length, deviationCount: 0, items } })
    let scrolled
    beforeEach(() => {
      scrolled = []
      Element.prototype.scrollIntoView = function () { scrolled.push(this.dataset.taskId) }
      planningApi.getConflicts.mockImplementation(() => Promise.resolve(conflictsResponse([conflict])))
      planningApi.getBoard.mockImplementation(() => Promise.resolve({ data: {
        now: '2026-10-15T10:00:00Z',
        rows: [['i1', 't1'], ['i2', 't2'], ['i3', 't3']].map(([id, t]) => ({ imm: { id, name: id, isActive: true }, tasks: [task(t)] }))
      } }))
    })
    afterEach(() => planningApi.getConflicts.mockImplementation(() => Promise.resolve(conflictsResponse([]))))

    async function openList() {
      const w = mountView()
      await flushPromises()
      await w.find('[data-test="plan-conflicts-toggle"]').trigger('click')
      return w
    }

    it('клик по строке: период — за сутки до пересечения, прокрутка и подсветка, карточка не открывается', async () => {
      const w = await openList()
      await w.find('[data-test="plan-conflict-row"]').trigger('click')
      await flushPromises()

      expect(new Date(planningApi.getBoard.mock.calls.at(-1)[0].from)).toEqual(new Date(2026, 9, 27))
      expect(scrolled).toEqual(['t1'])
      expect(w.findAll('.pair--highlighted').map(p => p.attributes('data-task-id'))).toEqual(['t1', 't2'])
      expect(w.findComponent(TaskDetailModal).props('modelValue')).toBe(false)

      await w.find('[data-test="clear-highlight"]').trigger('click')
      expect(w.findAll('.pair--highlighted')).toHaveLength(0)
    })

    it('фокус оставляет ТПА конфликта; «Показать все» возвращает остальные', async () => {
      const w = await openList()
      await w.find('[data-test="plan-conflict-focus"] input').setValue(true)
      await flushPromises()
      expect(w.findAll('.gantt__row')).toHaveLength(2)
      expect(w.find('[data-test="conflict-note"]').text()).toContain('Показаны ТПА конфликта')

      await w.find('[data-test="show-all"]').trigger('click')
      expect(w.findAll('.gantt__row')).toHaveLength(3)
    })

    it('конфликт исчез после обновления — фокус снимается', async () => {
      const w = await openList()
      await w.find('[data-test="plan-conflict-focus"] input').setValue(true)
      await flushPromises()

      planningApi.getConflicts.mockImplementation(() => Promise.resolve(conflictsResponse([])))
      vi.advanceTimersByTime(60_000)
      await flushPromises()

      expect(w.findAll('.gantt__row')).toHaveLength(3)
      expect(w.find('[data-test="conflict-note"]').exists()).toBe(false)
    })
  })

  it('загрузка доски обновляет и конфликты', async () => {
    mountView()
    await flushPromises()
    expect(planningApi.getConflicts).toHaveBeenCalled()
  })
})
