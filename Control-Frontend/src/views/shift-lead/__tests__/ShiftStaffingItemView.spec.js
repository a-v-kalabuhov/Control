// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import ElementPlus, { ElMessage, ElMessageBox } from 'element-plus'
import { createPinia, setActivePinia } from 'pinia'
import { nextTick } from 'vue'
import { useRoute } from 'vue-router'
import { useShiftStaffingStore } from '@/stores/shiftStaffing'
import dayjs from 'dayjs'
import utc from 'dayjs/plugin/utc'
import timezone from 'dayjs/plugin/timezone'
import ShiftStaffingItemView from '../ShiftStaffingItemView.vue'
import { shiftStaffingApi } from '@/api/shiftStaffing'
import { deleteConfirmLines } from '@/utils/staffingTimes'
import { personnelApi } from '@/api/personnel'
import * as shiftClosuresApi from '@/api/shiftClosures'

const { route, push } = vi.hoisted(() => ({
  route: { params: { itemId: 'item-1' } },
  push: vi.fn()
}))
vi.mock('vue-router', async () => {
  const { reactive } = await import('vue')
  const state = reactive(route)
  return {
    useRoute: () => state,
    useRouter: () => ({ push })
  }
})
vi.mock('@/api/shiftStaffing', () => ({
  shiftStaffingApi: {
    nearest: vi.fn(), history: vi.fn(), item: vi.fn(), task: vi.fn(),
    operators: vi.fn(), assignOperator: vi.fn(), finishOperatorWork: vi.fn(),
    deleteOperatorAssignment: vi.fn(), updateOperatorInterval: vi.fn()
  }
}))
vi.mock('@/api/personnel', () => ({ personnelApi: { getAll: vi.fn(), getPersonnel: vi.fn() } }))
vi.mock('@/api/shiftClosures', () => ({
  getByItem: vi.fn(), saveDraft: vi.fn(), close: vi.fn()
}))

dayjs.extend(utc)
dayjs.extend(timezone)

function summary(overrides = {}) {
  return {
    itemId: 'item-1', shiftDate: '2026-11-08', position: 1,
    startAtUtc: '2026-11-08T08:00:00Z', endAtUtc: '2026-11-08T20:00:00Z',
    timeZoneId: 'Asia/Kamchatka', state: 'Current', canEditOperators: true,
    ...overrides
  }
}

function assignment(id, operatorId, name, overrides = {}) {
  return {
    id, immId: 'imm-1', operatorId, operatorName: name,
    operatorEmployeeId: `EMP-${operatorId}`, slot: 1,
    assignedAt: '2026-11-08T09:00:00Z', unassignedAt: null,
    workStart: '2026-11-08T09:00:00Z', workEnd: '2026-11-08T20:00:00Z',
    isWorkIntervalEmpty: false, ...overrides
  }
}

function task(overrides = {}) {
  return {
    id: 'task-1', immId: 'imm-1', productFullArticle: 'ТИП.001',
    productName: 'Корпус', moldName: 'ПФ-1', planQuantity: 100,
    actualQuantity: 25, status: 'InProgress', ...overrides
  }
}

function detail({
  assignments = [assignment('a1', 'op1', 'Иванов')],
  tasks = [task()],
  shift = summary(),
  secondImm = false
} = {}) {
  const imms = [{
    immId: 'imm-1', name: 'ТПА-1', inventoryNumber: 'ИНВ-1', isActive: true,
    effectiveStatus: tasks.length ? 'Production' : 'NoTask', tasks,
    activeOperatorCount: shift.state === 'Historical'
      ? 0
      : assignments.filter(item => !item.unassignedAt).length,
    assignments
  }]
  if (secondImm) {
    imms.push({
      immId: 'imm-2', name: 'ТПА-2', inventoryNumber: 'ИНВ-2', isActive: true,
      effectiveStatus: 'NoTask', tasks: [], activeOperatorCount: 1,
      assignments: [assignment('a-other', 'op2', 'Петров', { immId: 'imm-2' })]
    })
  }
  return { shift, shiftLeadId: 'lead-1', shiftLeadName: 'Старший Смены', imms }
}

function closureReport(overrides = {}) {
  return {
    id: 'closure-1', shiftPlanItemId: 'item-1', state: 'Draft',
    shiftDate: '2026-11-08', startAtUtc: '2026-11-08T08:00:00Z', endAtUtc: '2026-11-08T20:00:00Z',
    entries: [], timelines: [], ...overrides
  }
}

function deferred() {
  let resolve
  let reject
  const promise = new Promise((res, rej) => { resolve = res; reject = rej })
  return { promise, resolve, reject }
}

function mountView() {
  return mount(ShiftStaffingItemView, { global: { plugins: [ElementPlus] } })
}

async function chooseOperator(wrapper, operatorId) {
  await wrapper.find('[data-test="assign-imm-1"]').trigger('click')
  await flushPromises()
  const select = wrapper.findComponent('[data-test="operator-select"]')
  await select.vm.$emit('update:modelValue', operatorId)
  await wrapper.find('[data-test="submit-interval"]').trigger('click')
  await flushPromises()
}

async function submitFinish(wrapper, assignmentId) {
  await wrapper.find(`[data-test="finish-${assignmentId}"]`).trigger('click')
  await wrapper.find('[data-test="submit-interval"]').trigger('click')
  await flushPromises()
}

async function clickDelete(wrapper, assignmentId = 'a1') {
  await wrapper.find(`[data-test="delete-${assignmentId}"]`).trigger('click')
  await flushPromises()
}

describe('ShiftStaffingItemView', () => {
  let wrapper
  let errorMessage

  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-11-08T12:00:00Z'))
    setActivePinia(createPinia())
    vi.clearAllMocks()
    useRoute().params.itemId = 'item-1'
    shiftStaffingApi.item.mockResolvedValue({ data: detail() })
    shiftClosuresApi.getByItem.mockResolvedValue({ data: closureReport() })
    shiftStaffingApi.operators.mockResolvedValue({
      data: [
        { id: 'op1', fullName: 'Иванов', employeeId: '1' },
        { id: 'op2', fullName: 'Петров', employeeId: '2' },
        { id: 'op3', fullName: 'Без Логина', employeeId: null },
        { id: 'op4', fullName: 'Свободный', employeeId: '4' }
      ]
    })
    errorMessage = vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
  })

  afterEach(() => {
    wrapper?.unmount()
    wrapper = null
    vi.useRealTimers()
    vi.restoreAllMocks()
  })

  it('показывает активные и завершённые интервалы, browser timezone, active count и future-пояснение', async () => {
    vi.setSystemTime(new Date('2026-11-08T07:00:00Z'))
    const removed = assignment('a2', 'op2', 'Петров', {
      slot: 2, assignedAt: '2026-11-08T08:30:00Z', unassignedAt: '2026-11-08T10:15:00Z'
    })
    shiftStaffingApi.item.mockResolvedValue({ data: detail({ assignments: [assignment('a1', 'op1', 'Иванов'), removed] }) })
    wrapper = mountView()
    await flushPromises()

    expect(wrapper.text()).toContain('Иванов')
    expect(wrapper.text()).toContain('Петров')
    expect(wrapper.text()).toContain(dayjs('2026-11-08T09:00:00Z').format('DD.MM.YYYY HH:mm'))
    expect(wrapper.text()).toContain(dayjs('2026-11-08T10:15:00Z').format('DD.MM.YYYY HH:mm'))
    expect(wrapper.text()).toContain('1/2')
    expect(wrapper.text()).toContain('Работа учитывается с начала смены')
    expect(wrapper.text()).not.toContain(dayjs('2026-11-08T09:00:00Z').tz('Asia/Kamchatka').format('DD.MM.YYYY HH:mm'))
  })

  it('active styling использует current-at-now: будущее назначение не активно, явный будущий конец активен', async () => {
    const future = assignment('a-future', 'op1', 'Будущий', {
      assignedAt: '2026-11-08T13:00:00Z', workStart: '2026-11-08T13:00:00Z'
    })
    const current = assignment('a-current', 'op2', 'Текущий', {
      assignedAt: '2026-11-08T11:00:00Z', unassignedAt: '2026-11-08T13:00:00Z',
      workStart: '2026-11-08T11:00:00Z', workEnd: '2026-11-08T13:00:00Z'
    })
    shiftStaffingApi.item.mockResolvedValue({ data: detail({ assignments: [future, current] }) })
    wrapper = mountView()
    await flushPromises()

    const futureRow = wrapper.get('[data-test="assignment-a-future"]')
    const currentRow = wrapper.get('[data-test="assignment-a-current"]')
    expect(futureRow.classes()).toContain('bg-gray-50')
    expect(futureRow.text()).not.toContain('Активен')
    expect(currentRow.classes()).toContain('bg-primary-50')
  })

  it('два активных не блокируют произвольный интервал; завершение и повторное назначение создают новые mutations', async () => {
    const first = assignment('a1', 'op1', 'Иванов')
    const second = assignment('a2', 'op2', 'Петров', { slot: 2 })
    shiftStaffingApi.item.mockResolvedValue({ data: detail({ assignments: [first, second] }) })
    wrapper = mountView()
    await flushPromises()
    expect(wrapper.find('[data-test="assign-imm-1"]').exists()).toBe(true)

    shiftStaffingApi.finishOperatorWork.mockResolvedValue({ data: {} })
    shiftStaffingApi.item.mockResolvedValueOnce({ data: detail({ assignments: [first, { ...second, unassignedAt: '2026-11-08T12:00:00Z' }] }) })
    await submitFinish(wrapper, 'a2')
    expect(shiftStaffingApi.finishOperatorWork).toHaveBeenCalledWith('a2', {
      finishedAt: '2026-11-08T12:00:00.000Z'
    })
    expect(wrapper.find('[data-test="assign-imm-1"]').exists()).toBe(true)

    const assigned = assignment('a3', 'op3', 'Без Логина', { slot: 2 })
    shiftStaffingApi.assignOperator.mockResolvedValue({ data: assigned })
    shiftStaffingApi.item.mockResolvedValueOnce({ data: detail({ assignments: [first, assigned] }) })
    await chooseOperator(wrapper, 'op3')
    expect(shiftStaffingApi.assignOperator).toHaveBeenCalledWith('item-1', {
      immId: 'imm-1', operatorId: 'op3', assignedAt: '2026-11-08T12:00:00.000Z', unassignedAt: null
    })

    shiftStaffingApi.item.mockResolvedValueOnce({ data: detail({ assignments: [first, { ...assigned, unassignedAt: '2026-11-08T12:00:00Z' }] }) })
    await submitFinish(wrapper, 'a3')
    const reassigned = assignment('a4', 'op3', 'Без Логина', { slot: 2 })
    shiftStaffingApi.item.mockResolvedValueOnce({ data: detail({ assignments: [first, reassigned] }) })
    await chooseOperator(wrapper, 'op3')
    expect(shiftStaffingApi.assignOperator).toHaveBeenCalledTimes(2)
  })

  it.each([
    ['без записей', [], '2026-11-08T08:00:00Z'],
    ['с открытой записью', [assignment('a1', 'op1', 'Иванов')], '2026-11-08T12:00:00.000Z'],
    ['с завершённой записью', [assignment('a1', 'op1', 'Иванов', {
      unassignedAt: '2026-11-08T10:15:30.123Z'
    })], '2026-11-08T10:15:30.123Z']
  ])('«Назначить» на ТПА %s подставляет начало', async (_, assignments, assignedAt) => {
    shiftStaffingApi.item.mockResolvedValue({ data: detail({ assignments, secondImm: true }) })
    shiftStaffingApi.assignOperator.mockResolvedValue({ data: {} })
    wrapper = mountView()
    await flushPromises()

    await chooseOperator(wrapper, 'op3')

    expect(shiftStaffingApi.assignOperator).toHaveBeenCalledWith('item-1', {
      immId: 'imm-1', operatorId: 'op3', assignedAt, unassignedAt: null
    })
  })

  it('ТПА без задания разрешает назначение через shiftStaffingApi', async () => {
    shiftStaffingApi.item.mockResolvedValue({ data: detail({ tasks: [], assignments: [] }) })
    shiftStaffingApi.assignOperator.mockResolvedValue({ data: {} })
    wrapper = mountView()
    await flushPromises()

    expect(wrapper.text()).toContain('Задание отсутствует')
    await chooseOperator(wrapper, 'op3')
    expect(shiftStaffingApi.assignOperator).toHaveBeenCalledWith('item-1', {
      immId: 'imm-1', operatorId: 'op3', assignedAt: '2026-11-08T08:00:00Z', unassignedAt: null
    })
    expect(personnelApi.getAll).not.toHaveBeenCalled()
    expect(personnelApi.getPersonnel).not.toHaveBeenCalled()
  })

  it('кандидаты включают всех активных литейщиков: непересекающиеся интервалы проверяет сервер', async () => {
    shiftStaffingApi.item.mockResolvedValue({ data: detail({ secondImm: true }) })
    wrapper = mountView()
    await flushPromises()

    await wrapper.find('[data-test="assign-imm-1"]').trigger('click')
    await flushPromises()
    const values = wrapper.findAllComponents({ name: 'ElOption' }).map(option => option.props('value'))

    expect(values).toContain('op1')
    expect(values).toContain('op2')
    expect(values).toContain('op3')
    expect(values).toContain('op4')
  })

  it('canEditOperators=false убирает все controls у активных и исторических интервалов', async () => {
    const removed = assignment('a2', 'op2', 'Петров', { unassignedAt: '2026-11-08T10:00:00Z' })
    shiftStaffingApi.item.mockResolvedValue({
      data: detail({
        assignments: [assignment('a1', 'op1', 'Иванов'), removed],
        shift: summary({ state: 'Historical', canEditOperators: false })
      })
    })
    wrapper = mountView()
    await flushPromises()

    expect(wrapper.find('[data-test^="finish-"]').exists()).toBe(false)
    expect(wrapper.find('[data-test^="delete-"]').exists()).toBe(false)
    expect(wrapper.find('[data-test^="assign-"]').exists()).toBe(false)
    expect(wrapper.find('[data-test^="edit-"]').exists()).toBe(false)
    expect(wrapper.text()).toContain('Иванов')
    expect(wrapper.text()).toContain('Петров')
  })

  it('в исторической смене неснятое назначение не отображается активным', async () => {
    shiftStaffingApi.item.mockResolvedValue({
      data: detail({ shift: summary({ state: 'Historical', canEditOperators: false }) })
    })
    wrapper = mountView()
    await flushPromises()

    const row = wrapper.get('[data-test="assignment-a1"]')
    expect(wrapper.text()).toContain('Литейщики: 0/2')
    expect(row.text()).toContain('До конца смены')
    expect(row.text()).not.toContain('место')
    expect(row.text()).not.toContain('Активен')
    expect(row.classes()).toContain('bg-gray-50')
    expect(row.classes()).not.toContain('bg-primary-50')
  })

  it('после 409 показывает сообщение, перезагружает item и применяет server read-only', async () => {
    shiftStaffingApi.finishOperatorWork.mockRejectedValue({
      response: { status: 409, data: { message: 'Состав литейщиков уже изменился' } }
    })
    shiftStaffingApi.item
      .mockResolvedValueOnce({ data: detail() })
      .mockResolvedValueOnce({
        data: detail({ shift: summary({ state: 'Historical', canEditOperators: false }) })
      })
    wrapper = mountView()
    await flushPromises()

    await submitFinish(wrapper, 'a1')

    expect(errorMessage).toHaveBeenCalledWith('Состав литейщиков уже изменился')
    expect(shiftStaffingApi.item).toHaveBeenCalledTimes(2)
    expect(wrapper.find('[data-test^="finish-"]').exists()).toBe(false)
    expect(wrapper.find('[data-test^="assign-"]').exists()).toBe(false)
  })

  it('pending mutation блокирует повторные mutations', async () => {
    const request = deferred()
    const first = assignment('a1', 'op1', 'Иванов')
    const second = assignment('a2', 'op2', 'Петров', { slot: 2 })
    shiftStaffingApi.item.mockResolvedValue({ data: detail({ assignments: [first, second] }) })
    shiftStaffingApi.finishOperatorWork.mockReturnValue(request.promise)
    wrapper = mountView()
    await flushPromises()

    await wrapper.find('[data-test="finish-a1"]').trigger('click')
    await wrapper.find('[data-test="submit-interval"]').trigger('click')
    await wrapper.find('[data-test="submit-interval"]').trigger('click')
    expect(shiftStaffingApi.finishOperatorWork).toHaveBeenCalledTimes(1)

    request.resolve({ data: {} })
    await flushPromises()
  })

  it('всегда запускает собственный polling при переходе из Home', async () => {
    vi.useRealTimers()
    vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval', 'setTimeout', 'clearTimeout'] })
    vi.setSystemTime(new Date('2026-11-08T12:00:00Z'))
    const store = useShiftStaffingStore()
    store.nearest = summary()
    store.currentItem = detail()

    wrapper = mountView()
    await flushPromises()
    expect(shiftStaffingApi.item).toHaveBeenCalledTimes(1)

    await vi.advanceTimersByTimeAsync(60_000)
    expect(shiftStaffingApi.item).toHaveBeenCalledTimes(2)
  })

  it('forced navigation Item A отменяет in-flight Home nearest B', async () => {
    const store = useShiftStaffingStore()
    store.nearest = summary()
    store.currentItem = detail()
    const nearestRequest = deferred()
    shiftStaffingApi.nearest.mockReturnValue(nearestRequest.promise)
    const pendingNearest = store.loadNearest()
    shiftStaffingApi.item.mockImplementation(async itemId => ({
      data: detail({ shift: summary({ itemId }) })
    }))

    wrapper = mountView()
    await flushPromises()
    nearestRequest.resolve({ data: { item: summary({ itemId: 'item-b' }) } })
    await pendingNearest
    await flushPromises()

    expect(store.currentItem.shift.itemId).toBe('item-1')
    expect(shiftStaffingApi.item).not.toHaveBeenCalledWith('item-b')
  })

  it('ActiveOperatorCount=2 не является client gate: submit отправляется, занятость проверяет сервер', async () => {
    wrapper = mountView()
    await flushPromises()
    await wrapper.find('[data-test="assign-imm-1"]').trigger('click')
    await flushPromises()
    const select = wrapper.findComponent('[data-test="operator-select"]')
    await select.vm.$emit('update:modelValue', 'op3')

    const store = useShiftStaffingStore()
    store.currentItem = detail({
      assignments: [
        assignment('a1', 'op1', 'Иванов'),
        assignment('a2', 'op2', 'Петров', { slot: 2 })
      ]
    })
    await nextTick()
    shiftStaffingApi.assignOperator.mockResolvedValue({ data: {} })

    const confirm = wrapper.find('[data-test="submit-interval"]')
    expect(confirm.attributes('disabled')).toBeUndefined()
    await confirm.trigger('click')
    await flushPromises()
    expect(shiftStaffingApi.assignOperator).toHaveBeenCalledWith('item-1', {
      immId: 'imm-1', operatorId: 'op3', assignedAt: '2026-11-08T12:00:00.000Z', unassignedAt: null
    })
  })

  it('same-component itemId navigation сбрасывает форму, запросы и timers', async () => {
    vi.useRealTimers()
    vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval', 'setTimeout', 'clearTimeout'] })
    vi.setSystemTime(new Date('2026-11-08T12:00:00Z'))
    shiftStaffingApi.item.mockImplementation(async itemId => ({
      data: detail({
        shift: summary({ itemId }),
        tasks: [task({ id: `task-${itemId}` })]
      })
    }))
    wrapper = mountView()
    await flushPromises()
    await wrapper.find('[data-test="assign-imm-1"]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-test="operator-select"]').exists()).toBe(true)

    useRoute().params.itemId = 'item-b'
    await nextTick()
    await flushPromises()

    expect(shiftStaffingApi.item).toHaveBeenCalledWith('item-b')
    expect(wrapper.find('[data-test="operator-select"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="task-task-item-b"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="task-task-1"]').exists()).toBe(false)
    expect(shiftStaffingApi.item.mock.calls.filter(([id]) => id === 'item-1')).toHaveLength(1)

    await vi.advanceTimersByTimeAsync(60_000)
    expect(shiftStaffingApi.item.mock.calls.filter(([id]) => id === 'item-b')).toHaveLength(2)
    expect(shiftStaffingApi.item.mock.calls.filter(([id]) => id === 'item-1')).toHaveLength(1)
  })

  it('ручное Обновить не пересекается с polling direct item', async () => {
    vi.useRealTimers()
    vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval', 'setTimeout', 'clearTimeout'] })
    vi.setSystemTime(new Date('2026-11-08T12:00:00Z'))
    wrapper = mountView()
    await flushPromises()
    expect(shiftStaffingApi.item).toHaveBeenCalledTimes(1)

    const request = deferred()
    shiftStaffingApi.item.mockReturnValue(request.promise)
    await vi.advanceTimersByTimeAsync(60_000)
    expect(shiftStaffingApi.item).toHaveBeenCalledTimes(2)

    const manualRefresh = wrapper.vm.refreshItem()
    await Promise.resolve()
    expect(shiftStaffingApi.item).toHaveBeenCalledTimes(2)
    request.resolve({ data: detail() })
    await manualRefresh
    await flushPromises()
  })

  it('показывает server timeline и Назначить на сироте открывает форму с immId и границами', async () => {
    const orphan = {
      startAtUtc: '2026-11-08T10:00:17.123Z', endAtUtc: '2026-11-08T11:30:43.456Z',
      operators: [], automaticOutputQuantity: 4, hasOrphanOutput: true, taskOutputs: []
    }
    shiftClosuresApi.getByItem.mockResolvedValue({ data: closureReport({
      timelines: [{ immId: 'imm-1', immName: 'ТПА-1', intervals: [orphan] }]
    }) })
    shiftStaffingApi.assignOperator.mockResolvedValue({ data: {} })
    wrapper = mountView()
    await flushPromises()

    expect(wrapper.get('[data-test="timeline-interval-0"]').attributes('data-orphan')).toBe('true')
    await wrapper.get('[data-test="assign-orphan-0"]').trigger('click')
    await flushPromises()
    expect(wrapper.get('[data-test="assigned-at"]').element.value)
      .toContain(dayjs(orphan.startAtUtc).format('YYYY-MM-DDTHH:mm:ss'))
    expect(wrapper.get('[data-test="unassigned-at"]').element.value)
      .toContain(dayjs(orphan.endAtUtc).format('YYYY-MM-DDTHH:mm:ss'))
    await wrapper.findComponent('[data-test="operator-select"]').vm.$emit('update:modelValue', 'op3')
    await wrapper.get('[data-test="submit-interval"]').trigger('click')
    await flushPromises()

    expect(shiftStaffingApi.assignOperator).toHaveBeenCalledWith('item-1', {
      immId: 'imm-1', operatorId: 'op3',
      assignedAt: dayjs(orphan.startAtUtc).toISOString(),
      unassignedAt: dayjs(orphan.endAtUtc).toISOString()
    })
    expect(shiftClosuresApi.getByItem).toHaveBeenCalledTimes(2)
  })

  it('ended unclosed показывает mutations для открытого и завершённого интервалов, edit отправляет PUT', async () => {
    const ended = assignment('a2', 'op2', 'Петров', {
      assignedAt: '2026-11-08T08:30:00Z', unassignedAt: '2026-11-08T10:15:00Z'
    })
    shiftStaffingApi.item.mockResolvedValue({ data: detail({
      assignments: [assignment('a1', 'op1', 'Иванов'), ended],
      shift: summary({ state: 'Historical', canEditOperators: true })
    }) })
    shiftStaffingApi.updateOperatorInterval.mockResolvedValue({ data: ended })
    wrapper = mountView()
    await flushPromises()

    expect(wrapper.find('[data-test="assign-imm-1"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="finish-a1"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="finish-a2"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="delete-a1"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="delete-a2"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="edit-a1"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="edit-a2"]').exists()).toBe(true)
    await wrapper.get('[data-test="edit-a2"]').trigger('click')
    const localEnd = dayjs('2026-11-08T11:00:00Z').format('YYYY-MM-DDTHH:mm')
    await wrapper.get('[data-test="unassigned-at"]').setValue(localEnd)
    await wrapper.get('[data-test="submit-interval"]').trigger('click')
    await flushPromises()

    expect(shiftStaffingApi.updateOperatorInterval).toHaveBeenCalledWith('a2', {
      assignedAt: ended.assignedAt,
      unassignedAt: dayjs(localEnd).toISOString()
    })
    expect(shiftClosuresApi.getByItem).toHaveBeenCalledTimes(2)
  })

  it('400 shiftClosed перезагружает item/report и скрывает mutations', async () => {
    shiftStaffingApi.finishOperatorWork.mockRejectedValue({
      response: { status: 400, data: { code: 'shiftClosed', message: 'Сменный рапорт уже закрыт' } }
    })
    shiftStaffingApi.item
      .mockResolvedValueOnce({ data: detail() })
      .mockResolvedValueOnce({
        data: detail({ shift: summary({ state: 'Historical', canEditOperators: false }) })
      })
    shiftClosuresApi.getByItem
      .mockResolvedValueOnce({ data: closureReport() })
      .mockResolvedValueOnce({ data: closureReport({ state: 'Closed' }) })
    wrapper = mountView()
    await flushPromises()

    await submitFinish(wrapper, 'a1')

    expect(shiftStaffingApi.item).toHaveBeenCalledTimes(2)
    expect(shiftClosuresApi.getByItem).toHaveBeenCalledTimes(2)
    expect(wrapper.find('[data-test^="assign-"]').exists()).toBe(false)
    expect(wrapper.find('[data-test^="edit-"]').exists()).toBe(false)
    expect(wrapper.find('[data-test^="finish-"]').exists()).toBe(false)
    expect(wrapper.find('[data-test^="delete-"]').exists()).toBe(false)
  })

  it('«Завершить» видна только у открытой начавшейся записи, остальные кнопки у всех', async () => {
    shiftStaffingApi.item.mockResolvedValue({ data: detail({ assignments: [
      assignment('open', 'op1', 'Иванов'),
      assignment('done', 'op2', 'Петров', { unassignedAt: '2026-11-08T10:00:00Z' }),
      assignment('later', 'op3', 'Сидоров', {
        assignedAt: '2026-11-08T13:00:00Z', workStart: '2026-11-08T13:00:00Z'
      })
    ] }) })
    wrapper = mountView()
    await flushPromises()

    expect(wrapper.find('[data-test="finish-open"]').exists()).toBe(true)
    expect(wrapper.find('[data-test="finish-done"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="finish-later"]').exists()).toBe(false)
    for (const id of ['open', 'done', 'later']) {
      expect(wrapper.find(`[data-test="edit-${id}"]`).text()).toBe('Изменить время')
      expect(wrapper.find(`[data-test="delete-${id}"]`).text()).toBe('Удалить')
    }
  })

  it('в будущей смене «Завершить» скрыта', async () => {
    vi.setSystemTime(new Date('2026-11-08T07:00:00Z'))
    wrapper = mountView()
    await flushPromises()

    expect(wrapper.find('[data-test="finish-a1"]').exists()).toBe(false)
    expect(wrapper.find('[data-test="delete-a1"]').exists()).toBe(true)
  })

  it('в завершённой незакрытой смене «Завершить» подставляет конец смены', async () => {
    vi.setSystemTime(new Date('2026-11-08T21:00:00Z'))
    shiftStaffingApi.finishOperatorWork.mockResolvedValue({ data: {} })
    wrapper = mountView()
    await flushPromises()

    await submitFinish(wrapper, 'a1')

    expect(shiftStaffingApi.finishOperatorWork).toHaveBeenCalledWith('a1', {
      finishedAt: '2026-11-08T20:00:00Z'
    })
    expect(shiftClosuresApi.getByItem).toHaveBeenCalledTimes(2)
  })

  it('подписывает окончание по времени и не использует «Снять»/«Снят»', async () => {
    shiftStaffingApi.item.mockResolvedValue({ data: detail({ assignments: [
      assignment('past', 'op1', 'Иванов', { unassignedAt: '2026-11-08T10:00:00Z' }),
      assignment('future', 'op2', 'Петров', { unassignedAt: '2026-11-08T14:00:00Z' }),
      assignment('open', 'op3', 'Сидоров')
    ] }) })
    wrapper = mountView()
    await flushPromises()

    const row = id => wrapper.get(`[data-test="assignment-${id}"]`).text()
    expect(row('past')).toContain(`Завершил работу: ${dayjs('2026-11-08T10:00:00Z').format('DD.MM.YYYY HH:mm')}`)
    expect(row('future')).toContain(`Работает до: ${dayjs('2026-11-08T14:00:00Z').format('DD.MM.YYYY HH:mm')}`)
    expect(row('open')).toContain('Активен')
    expect(wrapper.text()).not.toContain('Снять')
    expect(wrapper.text()).not.toContain('Снят')
  })

  it('удаление после подтверждения вызывает API и перечитывает смену и рапорт', async () => {
    const confirm = vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm')
    shiftStaffingApi.deleteOperatorAssignment.mockResolvedValue({ data: '' })
    wrapper = mountView()
    await flushPromises()

    await clickDelete(wrapper)

    const [message, title, options] = confirm.mock.calls[0]
    expect(message.children.map(child => child.children))
      .toEqual(deleteConfirmLines(assignment('a1', 'op1', 'Иванов')))
    expect(title).toBe('Удаление записи')
    expect(options).toEqual({
      confirmButtonText: 'Удалить', cancelButtonText: 'Отмена', type: 'warning'
    })
    expect(shiftStaffingApi.deleteOperatorAssignment).toHaveBeenCalledWith('a1')
    expect(shiftStaffingApi.item).toHaveBeenCalledTimes(2)
    expect(shiftClosuresApi.getByItem).toHaveBeenCalledTimes(2)
  })

  it('отменённое удаление не отправляет запрос', async () => {
    vi.spyOn(ElMessageBox, 'confirm').mockRejectedValue('cancel')
    wrapper = mountView()
    await flushPromises()

    await clickDelete(wrapper)

    expect(shiftStaffingApi.deleteOperatorAssignment).not.toHaveBeenCalled()
    expect(shiftClosuresApi.getByItem).toHaveBeenCalledTimes(1)
  })

  it('удаление с 404 показывает сообщение и перечитывает смену и рапорт', async () => {
    vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm')
    shiftStaffingApi.deleteOperatorAssignment.mockRejectedValue({
      response: { status: 404, data: { message: 'Запись не найдена' } }
    })
    wrapper = mountView()
    await flushPromises()

    await clickDelete(wrapper)

    expect(errorMessage).toHaveBeenCalledWith('Запись не найдена')
    expect(shiftStaffingApi.item).toHaveBeenCalledTimes(2)
    expect(shiftClosuresApi.getByItem).toHaveBeenCalledTimes(2)
  })

  it('смена маршрута при открытом подтверждении отменяет удаление', async () => {
    const answer = deferred()
    vi.spyOn(ElMessageBox, 'confirm').mockReturnValue(answer.promise)
    shiftStaffingApi.item.mockImplementation(async itemId => ({
      data: detail({ shift: summary({ itemId }) })
    }))
    wrapper = mountView()
    await flushPromises()
    await clickDelete(wrapper)

    useRoute().params.itemId = 'item-b'
    await nextTick()
    await flushPromises()
    answer.resolve('confirm')
    await flushPromises()

    expect(shiftStaffingApi.deleteOperatorAssignment).not.toHaveBeenCalled()
  })

  it.each([
    ['переход на другую смену', async () => {
      useRoute().params.itemId = 'item-b'
      await nextTick()
    }],
    ['уход с экрана', async () => {
      wrapper.unmount()
      wrapper = null
    }]
  ])('%s закрывает открытое подтверждение удаления', async (_, leave) => {
    vi.spyOn(ElMessageBox, 'confirm').mockReturnValue(deferred().promise)
    const close = vi.spyOn(ElMessageBox, 'close').mockImplementation(() => {})
    shiftStaffingApi.item.mockImplementation(async itemId => ({
      data: detail({ shift: summary({ itemId }) })
    }))
    wrapper = mountView()
    await flushPromises()
    await clickDelete(wrapper)
    expect(close).not.toHaveBeenCalled()

    await leave()
    await flushPromises()

    expect(close).toHaveBeenCalledTimes(1)
  })

  it('без открытого подтверждения чужие окна не закрываются', async () => {
    vi.spyOn(ElMessageBox, 'confirm').mockRejectedValue('cancel')
    const close = vi.spyOn(ElMessageBox, 'close').mockImplementation(() => {})
    shiftStaffingApi.item.mockImplementation(async itemId => ({
      data: detail({ shift: summary({ itemId }) })
    }))
    wrapper = mountView()
    await flushPromises()
    await clickDelete(wrapper)

    useRoute().params.itemId = 'item-b'
    await nextTick()
    await flushPromises()
    wrapper.unmount()
    wrapper = null

    expect(close).not.toHaveBeenCalled()
  })

  it('фоновое обновление не сбрасывает введённое время в «Завершить»', async () => {
    vi.useRealTimers()
    vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval', 'setTimeout', 'clearTimeout'] })
    vi.setSystemTime(new Date('2026-11-08T12:00:00Z'))
    shiftStaffingApi.item.mockImplementation(async () => ({ data: detail() }))
    wrapper = mountView()
    await flushPromises()
    await wrapper.get('[data-test="finish-a1"]').trigger('click')
    const local = dayjs('2026-11-08T11:00:15Z').format('YYYY-MM-DDTHH:mm:ss')
    await wrapper.get('[data-test="unassigned-at"]').setValue(local)

    await vi.advanceTimersByTimeAsync(60_000)
    await flushPromises()

    expect(shiftStaffingApi.item).toHaveBeenCalledTimes(2)
    expect(wrapper.get('[data-test="unassigned-at"]').element.value).toContain(local)
  })

  it('click задания ведёт в read-only task маршрут', async () => {
    wrapper = mountView()
    await flushPromises()

    await wrapper.find('[data-test="task-task-1"]').trigger('click')
    expect(push).toHaveBeenCalledWith('/shift-lead/items/item-1/tasks/task-1')
  })
})
