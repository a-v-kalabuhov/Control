// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import ElementPlus, { ElMessage } from 'element-plus'
import { createPinia, setActivePinia } from 'pinia'
import { nextTick } from 'vue'
import dayjs from 'dayjs'
import OperatorIntervalDialog from '../OperatorIntervalDialog.vue'
import { useShiftStaffingStore } from '@/stores/shiftStaffing'
import { shiftStaffingApi } from '@/api/shiftStaffing'

vi.mock('@/api/shiftStaffing', () => ({
  shiftStaffingApi: {
    nearest: vi.fn(), history: vi.fn(), item: vi.fn(), task: vi.fn(), operators: vi.fn(),
    assignOperator: vi.fn(), finishOperatorWork: vi.fn(), updateOperatorInterval: vi.fn()
  }
}))

const shift = {
  itemId: 'item-1', shiftDate: '2026-11-18', position: 1,
  startAtUtc: '2026-11-18T05:00:00Z', endAtUtc: '2026-11-18T17:00:00Z',
  state: 'Current', canEditOperators: true
}
const assignment = {
  id: 'assignment-1', immId: 'imm-1', operatorId: 'op-1', operatorName: 'Иванов', slot: 1,
  assignedAt: '2026-11-18T06:00:00Z', unassignedAt: null
}

async function mountDialog(props = {}) {
  const wrapper = mount(OperatorIntervalDialog, {
    props: {
      modelValue: true,
      mode: 'create',
      itemId: 'item-1',
      immId: 'imm-1',
      operators: [{ id: 'op-1', fullName: 'Иванов', employeeId: '001' }],
      canEdit: true,
      ...props
    },
    global: { plugins: [ElementPlus] }
  })
  await nextTick()
  return wrapper
}

async function chooseOperator(wrapper, id = 'op-1') {
  await wrapper.findComponent('[data-test="operator-select"]').vm.$emit('update:modelValue', id)
}

async function submit(wrapper) {
  await wrapper.get('[data-test="submit-interval"]').trigger('click')
  await flushPromises()
}

describe('OperatorIntervalDialog', () => {
  let wrapper

  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    const store = useShiftStaffingStore()
    store.activateItem('item-1')
    store.currentItem = { shift, imms: [] }
    shiftStaffingApi.item.mockResolvedValue({ data: { shift, imms: [] } })
    shiftStaffingApi.assignOperator.mockResolvedValue({ data: assignment })
    shiftStaffingApi.finishOperatorWork.mockResolvedValue({ data: assignment })
    shiftStaffingApi.updateOperatorInterval.mockResolvedValue({ data: assignment })
    vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
  })

  afterEach(() => {
    wrapper?.unmount()
    wrapper = null
    vi.restoreAllMocks()
    document.body.innerHTML = ''
  })

  it('create заполняет начало из initialInterval и отправляет его той же строкой без окончания', async () => {
    const initialInterval = { assignedAt: '2026-11-18T06:15:27.123Z', unassignedAt: null }
    wrapper = await mountDialog({ initialInterval })

    expect(wrapper.get('[data-test="assigned-at"]').element.value)
      .toContain(dayjs(initialInterval.assignedAt).format('YYYY-MM-DDTHH:mm:ss'))
    expect(wrapper.text()).not.toContain('Если пусто, сервер использует начало смены')
    expect(wrapper.text()).toContain('Если пусто — до конца смены')
    await chooseOperator(wrapper)
    await submit(wrapper)

    expect(shiftStaffingApi.assignOperator).toHaveBeenCalledWith('item-1', {
      immId: 'imm-1', operatorId: 'op-1',
      assignedAt: '2026-11-18T06:15:27.123Z', unassignedAt: null
    })
    expect(shiftStaffingApi.item).toHaveBeenCalledWith('item-1')
    expect(wrapper.emitted('saved')).toHaveLength(1)
    expect(wrapper.emitted('reload')).toHaveLength(1)
  })

  it('create со стёртым началом блокирует отправку', async () => {
    wrapper = await mountDialog({ initialInterval: { assignedAt: '2026-11-18T06:00:00Z', unassignedAt: null } })
    await chooseOperator(wrapper)
    await wrapper.get('[data-test="assigned-at"]').setValue('')

    expect(wrapper.get('[data-test="submit-interval"]').attributes('disabled')).toBeDefined()
    await submit(wrapper)
    expect(shiftStaffingApi.assignOperator).not.toHaveBeenCalled()
  })

  it('create для сироты предзаполняет границы в browser timezone и отправляет ISO UTC', async () => {
    const initialInterval = {
      assignedAt: '2026-11-18T06:15:27.123Z',
      unassignedAt: '2026-11-18T08:45:41.456Z'
    }
    wrapper = await mountDialog({ initialInterval })

    expect(wrapper.get('[data-test="assigned-at"]').element.value)
      .toContain(dayjs(initialInterval.assignedAt).format('YYYY-MM-DDTHH:mm:ss'))
    expect(wrapper.get('[data-test="assigned-at"]').attributes('step')).toBe('1')
    expect(wrapper.get('[data-test="unassigned-at"]').element.value)
      .toContain(dayjs(initialInterval.unassignedAt).format('YYYY-MM-DDTHH:mm:ss'))
    expect(wrapper.get('[data-test="unassigned-at"]').attributes('step')).toBe('1')
    await chooseOperator(wrapper)
    await submit(wrapper)

    expect(shiftStaffingApi.assignOperator).toHaveBeenCalledWith('item-1', {
      immId: 'imm-1', operatorId: 'op-1',
      assignedAt: dayjs(initialInterval.assignedAt).toISOString(),
      unassignedAt: dayjs(initialInterval.unassignedAt).toISOString()
    })
  })

  const finishProps = {
    mode: 'finish',
    assignment,
    initialInterval: { assignedAt: null, unassignedAt: '2026-11-18T10:20:30.456Z' }
  }

  it('finish показывает только окончание и отправляет неизменённое значение с исходной точностью', async () => {
    wrapper = await mountDialog(finishProps)

    expect(wrapper.text()).toContain('Завершить работу')
    expect(wrapper.get('[data-test="submit-interval"]').text()).toBe('Завершить')
    expect(wrapper.find('[data-test="assigned-at"]').exists()).toBe(false)
    expect(wrapper.text()).not.toContain('Если пусто')
    await submit(wrapper)

    expect(shiftStaffingApi.finishOperatorWork).toHaveBeenCalledWith('assignment-1', {
      finishedAt: '2026-11-18T10:20:30.456Z'
    })
  })

  it('finish с изменённым окончанием отправляет ISO UTC', async () => {
    wrapper = await mountDialog(finishProps)
    const local = dayjs('2026-11-18T11:00:00Z').format('YYYY-MM-DDTHH:mm')
    await wrapper.get('[data-test="unassigned-at"]').setValue(local)
    await submit(wrapper)

    expect(shiftStaffingApi.finishOperatorWork).toHaveBeenCalledWith('assignment-1', {
      finishedAt: dayjs(local).toISOString()
    })
  })

  it('finish со стёртым окончанием блокирует отправку', async () => {
    wrapper = await mountDialog(finishProps)
    await wrapper.get('[data-test="unassigned-at"]').setValue('')

    expect(wrapper.get('[data-test="submit-interval"]').attributes('disabled')).toBeDefined()
    await submit(wrapper)
    expect(shiftStaffingApi.finishOperatorWork).not.toHaveBeenCalled()
  })

  it('edit называется «Изменить время работы»', async () => {
    wrapper = await mountDialog({ mode: 'edit', assignment })

    expect(wrapper.text()).toContain('Изменить время работы')
  })

  function rejectFinish400(assignments) {
    shiftStaffingApi.finishOperatorWork.mockRejectedValue({
      response: { status: 400, data: { message: 'Ошибка завершения' } }
    })
    shiftStaffingApi.item.mockResolvedValue({
      data: { shift, imms: [{ immId: 'imm-1', assignments }] }
    })
  }

  it.each([
    ['уже завершена', [{ ...assignment, unassignedAt: '2026-11-18T09:00:00Z' }]],
    ['удалена', []]
  ])('finish 400: запись %s в свежей смене, диалог закрыт', async (_, assignments) => {
    rejectFinish400(assignments)
    wrapper = await mountDialog(finishProps)
    await submit(wrapper)

    expect(wrapper.emitted('update:modelValue')?.at(-1)).toEqual([false])
    expect(wrapper.emitted('reload')).toHaveLength(1)
  })

  it('finish 400: запись по-прежнему открыта, диалог и введённое время на месте', async () => {
    rejectFinish400([assignment])
    wrapper = await mountDialog(finishProps)
    const local = dayjs('2026-11-18T11:00:15Z').format('YYYY-MM-DDTHH:mm:ss')
    await wrapper.get('[data-test="unassigned-at"]').setValue(local)
    await submit(wrapper)

    expect(shiftStaffingApi.item).toHaveBeenCalledWith('item-1')
    expect(wrapper.emitted('update:modelValue')).toBeUndefined()
    expect(wrapper.get('[data-test="unassigned-at"]').element.value).toContain(local)
  })

  it('edit отправляет PUT с выбранными фактическими границами', async () => {
    wrapper = await mountDialog({ mode: 'edit', assignment })
    const assignedAt = dayjs('2026-11-18T06:30:00Z').format('YYYY-MM-DDTHH:mm')
    const unassignedAt = dayjs('2026-11-18T09:30:00Z').format('YYYY-MM-DDTHH:mm')
    await wrapper.get('[data-test="assigned-at"]').setValue(assignedAt)
    await wrapper.get('[data-test="unassigned-at"]').setValue(unassignedAt)
    await submit(wrapper)

    expect(shiftStaffingApi.updateOperatorInterval).toHaveBeenCalledWith('assignment-1', {
      assignedAt: dayjs(assignedAt).toISOString(),
      unassignedAt: dayjs(unassignedAt).toISOString()
    })
    expect(wrapper.emitted('saved')).toHaveLength(1)
    expect(wrapper.emitted('reload')).toHaveLength(1)
  })

  it('edit без пользовательских правок отправляет исходные ISO с fractional seconds', async () => {
    const preciseAssignment = {
      ...assignment,
      assignedAt: '2026-11-18T06:00:17.123Z',
      unassignedAt: '2026-11-18T09:00:43.456Z'
    }
    wrapper = await mountDialog({ mode: 'edit', assignment: preciseAssignment })
    await submit(wrapper)

    expect(shiftStaffingApi.updateOperatorInterval).toHaveBeenCalledWith('assignment-1', {
      assignedAt: preciseAssignment.assignedAt,
      unassignedAt: preciseAssignment.unassignedAt
    })
  })

  it('409 показывает сообщение и запрашивает перезагрузку item/report', async () => {
    shiftStaffingApi.assignOperator.mockRejectedValue({
      response: { status: 409, data: { message: 'Занятость и интервалы уже изменились' } }
    })
    wrapper = await mountDialog({ initialInterval: { assignedAt: '2026-11-18T06:00:00Z', unassignedAt: null } })
    await chooseOperator(wrapper)
    await submit(wrapper)

    expect(ElMessage.error).toHaveBeenCalledWith('Занятость и интервалы уже изменились')
    expect(shiftStaffingApi.item).toHaveBeenCalledWith('item-1')
    expect(wrapper.emitted('reload')).toHaveLength(1)
    expect(wrapper.emitted('saved')).toBeUndefined()
  })

  it.each([
    ['edit', 'updateOperatorInterval', 404],
    ['edit', 'updateOperatorInterval', 409],
    ['finish', 'finishOperatorWork', 404],
    ['finish', 'finishOperatorWork', 409]
  ])('%s: после ошибки закрывает stale interval и не даёт отправить повторно (%s %i)', async (mode, apiMethod, status) => {
    shiftStaffingApi[apiMethod].mockRejectedValue({
      response: { status, data: { message: 'Интервал уже изменён' } }
    })
    shiftStaffingApi.item.mockResolvedValue({
      data: { shift, imms: [{ immId: 'imm-1', assignments: [assignment] }] }
    })
    wrapper = await mountDialog({ ...finishProps, mode })
    await submit(wrapper)

    expect(wrapper.emitted('update:modelValue')?.at(-1)).toEqual([false])
    expect(wrapper.emitted('reload')).toHaveLength(1)
    await wrapper.setProps({ modelValue: false })
    await nextTick()
    expect(wrapper.find('[data-test="submit-interval"]').exists()).toBe(false)

    await wrapper.vm.submit()
    expect(shiftStaffingApi[apiMethod]).toHaveBeenCalledTimes(1)
  })

  it.each(['create', 'finish', 'edit'])('%s: ширина диалога не превышает экран', async mode => {
    wrapper = await mountDialog({ ...finishProps, mode })

    expect(wrapper.findComponent({ name: 'ElDialog' }).props('width'))
      .toBe('min(480px, calc(100vw - 32px))')
  })

  it('canEdit=false блокирует mutation controls', async () => {
    wrapper = await mountDialog({
      canEdit: false, initialInterval: { assignedAt: '2026-11-18T06:00:00Z', unassignedAt: null }
    })
    await chooseOperator(wrapper)

    expect(wrapper.get('[data-test="submit-interval"]').attributes('disabled')).toBeDefined()
    await submit(wrapper)
    expect(shiftStaffingApi.assignOperator).not.toHaveBeenCalled()
  })
})
