// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises, enableAutoUnmount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus, { ElMessage, ElMessageBox } from 'element-plus'
import MobileTasksView from '../MobileTasksView.vue'
import MobileTaskDetailView from '../MobileTaskDetailView.vue'

const task = {
  id: 't1',
  immId: 'imm-1',
  immName: 'ТПА-1',
  moldName: 'ПФ-1',
  planQuantity: 100,
  actualQuantity: 80,
  status: 'InProgress',
  personnelName: 'Иванов',
  issuedAt: '2026-07-01T00:00:00Z'
}

// Смонтированные страницы следят за общим адресом: без размонтирования реагировали бы на чужие тесты
enableAutoUnmount(afterEach)

vi.mock('@/router', () => ({ default: { push: vi.fn() } }))
const router = vi.hoisted(() => ({ route: null, replace: vi.fn() }))
vi.mock('vue-router', async () => {
  const { reactive } = await import('vue')
  router.route = reactive({ query: {} })
  return { useRoute: () => router.route, useRouter: () => ({ replace: router.replace }) }
})
// Переход по адресу: replace меняет query, как настоящий роутер
const resetRoute = (query = {}) => {
  router.route.query = query
  router.replace.mockImplementation(({ query }) => { router.route.query = query })
}

vi.mock('@/api/mobile', () => ({
  mobileApi: {
    getMyTasks: vi.fn(() => Promise.resolve({ data: {
      active: [task],
      queue: [],
      archive: { items: [], total: 0, page: 1, pageSize: 20 }
    } })),
    getDowntimeReasons: vi.fn(() => Promise.resolve({ data: [] })),
    completeTask: vi.fn(() => Promise.resolve({ data: {} })),
    startSetup: vi.fn(() => Promise.resolve({ data: {} })),
    completeSetup: vi.fn(() => Promise.resolve({ data: {} })),
    getSetupSummary: vi.fn(() => Promise.resolve({ data: { cycles: 0, parts: 0, goodQuantity: 0, editable: true } })),
    cancelSetup: vi.fn(() => Promise.resolve({ data: {} })),
    addQuantity: vi.fn(() => Promise.resolve({ data: {} })),
    closeTask: vi.fn(() => Promise.resolve({ data: {} })),
    setSetupGood: vi.fn(),
    getTaskById: vi.fn(() => Promise.resolve({ data: task }))
  }
}))

import { mobileApi } from '@/api/mobile'

describe('MobileTasksView — завершение задания с браком', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    setActivePinia(createPinia())
  })

  it('диалог завершения содержит поле «Брак» и отправляет defectQuantity', async () => {
    const wrapper = mount(MobileTasksView, {
      global: {
        plugins: [createPinia(), ElementPlus],
        stubs: { QrScanner: true }
      }
    })
    await flushPromises()

    const completeButton = wrapper.findAll('button').find(b => b.text().includes('Завершить') && !b.text().includes('наладку'))
    expect(completeButton).toBeTruthy()
    await completeButton.trigger('click')
    await flushPromises()

    const dialogText = wrapper.text()
    expect(dialogText).toContain('Брак')

    const defectInput = wrapper.find('input[aria-label="Брак"], .complete-defect-input input')
    expect(defectInput.exists()).toBe(true)
    await defectInput.setValue(5)
    // Факт (80) меньше плана (100) — без причины форма не отправится
    await wrapper.find('.el-dialog textarea').setValue('Нет сырья')
    await flushPromises()

    const confirmButton = wrapper.findAll('button').find(b => b.text().trim() === 'Завершить' && b.element.closest('.el-dialog'))
    await confirmButton.trigger('click')
    await flushPromises()

    expect(mobileApi.completeTask).toHaveBeenCalledWith(
      't1',
      expect.objectContaining({ defectQuantity: 5 })
    )
  })

  it('«Брак» max следует за живым значением «Фактическое количество», не за снапшотом задания', async () => {
    const wrapper = mount(MobileTasksView, {
      global: {
        plugins: [createPinia(), ElementPlus],
        stubs: { QrScanner: true }
      }
    })
    await flushPromises()

    const completeButton = wrapper.findAll('button').find(b => b.text().includes('Завершить') && !b.text().includes('наладку'))
    await completeButton.trigger('click')
    await flushPromises()

    const inputNumbers = wrapper.findAllComponents({ name: 'ElInputNumber' })
    expect(inputNumbers.length).toBe(2)
    const [actualQtyField, defectField] = inputNumbers

    // Изначально форма заполнена посчитанным выпуском (80); max «Брака» должен
    // смотреть на живое значение формы, а не на снапшот задания.
    expect(defectField.props('max')).toBe(80)

    await actualQtyField.find('input').setValue(50)
    await actualQtyField.find('input').trigger('change')
    await flushPromises()

    expect(defectField.props('max')).toBe(50)
  })
})

describe('MobileTasksView — предзаполнение факта при завершении', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    setActivePinia(createPinia())
  })

  async function openCompleteDialog() {
    const wrapper = mount(MobileTasksView, {
      global: {
        plugins: [createPinia(), ElementPlus],
        stubs: { QrScanner: true }
      }
    })
    await flushPromises()
    const completeButton = wrapper.findAll('button').find(b => b.text().includes('Завершить') && !b.text().includes('наладку'))
    await completeButton.trigger('click')
    await flushPromises()
    return wrapper
  }

  it('подставляет посчитанный системой выпуск, свежий с сервера, а не план', async () => {
    mobileApi.getTaskById.mockResolvedValueOnce({ data: { ...task, actualQuantity: 90 } })

    const wrapper = await openCompleteDialog()

    expect(mobileApi.getTaskById).toHaveBeenCalledWith('t1')
    const [actualQtyField] = wrapper.findAllComponents({ name: 'ElInputNumber' })
    expect(actualQtyField.props('modelValue')).toBe(90)
  })

  it('если свежие данные не получены — подставляет выпуск из списка заданий', async () => {
    mobileApi.getTaskById.mockRejectedValueOnce(new Error('network'))

    const wrapper = await openCompleteDialog()

    const [actualQtyField] = wrapper.findAllComponents({ name: 'ElInputNumber' })
    expect(actualQtyField.props('modelValue')).toBe(80)
  })
})

describe('MobileTasksView — очередь по плановому началу (PZP-13)', () => {
  beforeEach(() => { vi.clearAllMocks(); setActivePinia(createPinia()) })

  it('показывает разделы «В работе», «Очередь» и метки', async () => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date(2026, 9, 15, 12, 0))
    mobileApi.getMyTasks.mockResolvedValueOnce({ data: {
      active: [task],
      queue: [
        { ...task, id: 'q1', status: 'Issued', immName: 'ТПА-2', plannedDate: '2026-10-15', plannedSetupStartTime: '08:00:00',
          plannedStartAt: new Date(2026, 9, 15, 8, 0).toISOString() },
        { ...task, id: 'q2', status: 'Issued', immName: 'ТПА-3', plannedDate: '2026-10-15', plannedSetupStartTime: '18:00:00',
          plannedStartAt: new Date(2026, 9, 15, 18, 0).toISOString() }
      ],
      archive: { items: [], total: 0, page: 1, pageSize: 20 }
    } })

    const wrapper = mount(MobileTasksView, {
      global: { plugins: [createPinia(), ElementPlus], stubs: { QrScanner: true } }
    })
    await flushPromises()

    const text = wrapper.text()
    expect(text).toContain('В работе')
    expect(text).toContain('Очередь')
    expect(text).toContain('15.10 08:00')
    expect(text).toContain('опаздывает')
    expect(text).toContain('сегодня')
    expect(text).not.toContain('Текущая смена')
    expect(mobileApi.getMyTasks).toHaveBeenCalledWith(expect.not.objectContaining({ boundary: expect.anything() }))
    vi.useRealTimers()
  })
})

describe('MobileTasksView — пресс-форма занята на другом ТПА', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    setActivePinia(createPinia())
  })

  const mountView = () => mount(MobileTasksView, {
    global: { plugins: [createPinia(), ElementPlus], stubs: { QrScanner: true } }
  })

  it('409 moldBusy → подтверждение → повтор с confirmMoldBusy', async () => {
    mobileApi.startSetup
      .mockRejectedValueOnce({ response: { status: 409, data: {
        message: 'Пресс-форма сейчас используется на ТПА «ТПА-2»', moldBusy: { immName: 'ТПА-2', taskId: 'x' } } } })
      .mockResolvedValueOnce({ data: {} })
    const confirm = vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm')
    const wrapper = mountView()
    await flushPromises()

    await wrapper.vm.startTask({ id: 't1' })
    await flushPromises()

    expect(confirm.mock.calls[0][0]).toContain('ТПА «ТПА-2»')
    expect(mobileApi.startSetup).toHaveBeenNthCalledWith(1, 't1')
    expect(mobileApi.startSetup).toHaveBeenNthCalledWith(2, 't1', true)
    confirm.mockRestore()
  })

  it('отмена подтверждения — наладка не начинается', async () => {
    mobileApi.startSetup.mockRejectedValueOnce({ response: { status: 409, data: {
      message: 'Пресс-форма сейчас используется на ТПА «ТПА-2»', moldBusy: { immName: 'ТПА-2', taskId: 'x' } } } })
    const confirm = vi.spyOn(ElMessageBox, 'confirm').mockRejectedValue('cancel')
    const wrapper = mountView()
    await flushPromises()

    await wrapper.vm.startTask({ id: 't1' })
    await flushPromises()

    expect(mobileApi.startSetup).toHaveBeenCalledTimes(1)
    confirm.mockRestore()
  })
})

describe('MobileTasksView — завершение наладки (BL-21)', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    setActivePinia(createPinia())
  })

  const setupTask = { ...task, status: 'Setup', moldVerifiedAt: null }

  async function clickCompleteSetup() {
    const wrapper = mount(MobileTasksView, {
      global: { plugins: [createPinia(), ElementPlus], stubs: { QrScanner: true } }
    })
    await flushPromises()
    await wrapper.vm.completeSetup(setupTask)
    await flushPromises()
    return wrapper
  }

  it('после подтверждения неотсканированной ПФ открывает диалог, не завершая наладку', async () => {
    const confirm = vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm')

    const wrapper = await clickCompleteSetup()

    expect(confirm).toHaveBeenCalledTimes(1)
    expect(wrapper.text()).toContain('Наладка завершена')
    expect(mobileApi.getSetupSummary).toHaveBeenCalledWith('t1', undefined)
    expect(mobileApi.completeSetup).not.toHaveBeenCalled()
    confirm.mockRestore()
  })

  it('правка годных в карточке задания в работе перечитывает задание', async () => {
    mobileApi.getSetupSummary.mockResolvedValue({ data: { cycles: 5, parts: 20, goodQuantity: 11, editable: true } })
    mobileApi.setSetupGood.mockResolvedValue({ data: {} })
    const prompt = vi.spyOn(ElMessageBox, 'prompt').mockResolvedValue({ value: '15' })
    const wrapper = mount(MobileTasksView, {
      global: { plugins: [createPinia(), ElementPlus], stubs: { QrScanner: true } }
    })
    await flushPromises()

    await wrapper.findComponent({ name: 'MobileTaskCard' }).trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('Наладка: годных 11 из 20')
    await wrapper.findAll('button').find(b => b.text().includes('Изменить')).trigger('click')
    await flushPromises()

    expect(mobileApi.setSetupGood).toHaveBeenCalledWith('t1', 15)
    expect(mobileApi.getTaskById).toHaveBeenCalledWith('t1')
    expect(mobileApi.getMyTasks).toHaveBeenCalledTimes(2)
    prompt.mockRestore()
  })

  it('отказ от подтверждения — диалог не открывается', async () => {
    const confirm = vi.spyOn(ElMessageBox, 'confirm').mockRejectedValue('cancel')

    await clickCompleteSetup()

    expect(mobileApi.getSetupSummary).not.toHaveBeenCalled()
    confirm.mockRestore()
  })
})

describe('MobileTasksView — выпуск при завершении задания и список после наладки (BL-21)', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    setActivePinia(createPinia())
  })

  const mountView = async () => {
    const wrapper = mount(MobileTasksView, {
      global: { plugins: [createPinia(), ElementPlus], stubs: { QrScanner: true } }
    })
    await flushPromises()
    return wrapper
  }

  const complete = async (wrapper, typed) => {
    await wrapper.findAll('button').find(b => b.text().includes('Завершить') && !b.text().includes('наладку')).trigger('click')
    await flushPromises()
    if (typed !== undefined) {
      const [actualQtyField] = wrapper.findAllComponents({ name: 'ElInputNumber' })
      await actualQtyField.find('input').setValue(typed)
      await actualQtyField.find('input').trigger('change')
    }
    await wrapper.find('.el-dialog textarea').setValue('Нет сырья')
    await wrapper.findAll('button').find(b => b.text().trim() === 'Завершить' && b.element.closest('.el-dialog')).trigger('click')
    await flushPromises()
    return mobileApi.completeTask.mock.calls[0][1]
  }

  it('предзаполненный факт без правок не отправляется: сервер оставляет накопленный', async () => {
    const body = await complete(await mountView())

    expect(body.actualQuantity).toBeUndefined()
    expect(body.completionReason).toBe('Нет сырья')
  })

  it('изменённый факт отправляется', async () => {
    const body = await complete(await mountView(), 70)

    expect(body.actualQuantity).toBe(70)
  })

  it.each(['done', 'failed'])('после события «%s» диалога наладки список перечитывается', async (event) => {
    const wrapper = await mountView()
    expect(mobileApi.getMyTasks).toHaveBeenCalledTimes(1)

    wrapper.findComponent({ name: 'CompleteSetupDialog' }).vm.$emit(event, 't1')
    await flushPromises()

    expect(mobileApi.getMyTasks).toHaveBeenCalledTimes(2)
  })
})

describe('MobileTasksView — перечитывание факта перед завершением (BL-21)', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    setActivePinia(createPinia())
    mobileApi.getTaskById.mockImplementation(() => Promise.resolve({ data: task }))
  })

  afterEach(() => vi.restoreAllMocks())

  const openDialog = async () => {
    const wrapper = mount(MobileTasksView, {
      global: { plugins: [createPinia(), ElementPlus], stubs: { QrScanner: true } }
    })
    await flushPromises()
    await wrapper.findAll('button').find(b => b.text().includes('Завершить') && !b.text().includes('наладку')).trigger('click')
    await flushPromises()
    return wrapper
  }

  const confirmButton = (wrapper) =>
    wrapper.findAll('button').find(b => b.text().trim() === 'Завершить' && b.element.closest('.el-dialog'))
  const confirm = async (wrapper) => {
    await confirmButton(wrapper).trigger('click')
    await flushPromises()
  }
  const serverQuantity = (actualQuantity) =>
    mobileApi.getTaskById.mockImplementation(() => Promise.resolve({ data: { ...task, actualQuantity } }))

  it('факт не меньше плана — отправляется без причины и без числа', async () => {
    serverQuantity(105)
    const wrapper = await openDialog()

    await confirm(wrapper)

    expect(mobileApi.completeTask).toHaveBeenCalledWith('t1', { defectQuantity: 0, completionReason: '' })
  })

  it('выпуск изменился — показывает новое число и ждёт повторного подтверждения', async () => {
    const warning = vi.spyOn(ElMessage, 'warning').mockImplementation(() => {})
    const wrapper = await openDialog()
    serverQuantity(104)

    await confirm(wrapper)

    expect(mobileApi.completeTask).not.toHaveBeenCalled()
    expect(warning.mock.calls[0][0]).toContain('104')
    expect(wrapper.findAllComponents({ name: 'ElInputNumber' })[0].props('modelValue')).toBe(104)

    await confirm(wrapper)

    expect(mobileApi.completeTask).toHaveBeenCalledWith('t1', { defectQuantity: 0, completionReason: '' })
  })

  it('перечитать не удалось — ошибка, задание не завершается', async () => {
    const error = vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
    const wrapper = await openDialog()
    await wrapper.find('.el-dialog textarea').setValue('Нет сырья')
    mobileApi.getTaskById.mockImplementation(() => Promise.reject(new Error('network')))

    await confirm(wrapper)

    expect(error).toHaveBeenCalledTimes(1)
    expect(mobileApi.completeTask).not.toHaveBeenCalled()
  })

  it('двойное нажатие во время перечитывания отправляет один запрос', async () => {
    serverQuantity(105)
    const wrapper = await openDialog()

    confirmButton(wrapper).element.click()
    confirmButton(wrapper).element.click()
    await flushPromises()

    expect(mobileApi.completeTask).toHaveBeenCalledTimes(1)
  })

  it.each([['t2', true], ['t1', false]])(
    'наладка задания t1 завершена при открытой карточке %s — карточка остаётся открытой: %s',
    async (openedId, stays) => {
      const wrapper = await openDialog()
      const card = wrapper.findComponent({ name: 'MobileTaskDetailView' })
      wrapper.vm.openTaskDetail({ ...task, id: openedId })
      await flushPromises()

      wrapper.findComponent({ name: 'CompleteSetupDialog' }).vm.$emit('done', 't1')
      await flushPromises()

      expect(card.props('modelValue')).toBe(stays)
    })
})

describe('MobileTasksView — переход из уведомления (?task=)', () => {
  let error

  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    resetRoute()
    error = vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
    mobileApi.getTaskById.mockImplementation(() => Promise.resolve({ data: task }))
  })

  afterEach(() => error.mockRestore())

  const open = async () => {
    const wrapper = mount(MobileTasksView, {
      global: { plugins: [createPinia(), ElementPlus], stubs: { QrScanner: true, MobileTaskDetailView: true } }
    })
    await flushPromises()
    return wrapper
  }
  const card = (wrapper) => wrapper.findComponent(MobileTaskDetailView)

  it('открывает карточку и убирает task из адреса; повторный переход открывает снова', async () => {
    resetRoute({ task: 't1' })
    const wrapper = await open()

    expect(mobileApi.getTaskById).toHaveBeenCalledWith('t1')
    expect(card(wrapper).props('modelValue')).toBe(true)
    expect(card(wrapper).props('task')).toEqual(task)
    expect(router.route.query).toEqual({})

    card(wrapper).vm.$emit('update:modelValue', false)
    router.route.query = { task: 't1' }
    await flushPromises()

    expect(mobileApi.getTaskById).toHaveBeenCalledTimes(2)
    expect(card(wrapper).props('modelValue')).toBe(true)
  })

  it('задания нет — сообщение, карточка закрыта, task убран', async () => {
    mobileApi.getTaskById.mockImplementation(() => Promise.reject({ response: { status: 404 } }))
    resetRoute({ task: 't1' })
    const wrapper = await open()

    expect(error).toHaveBeenCalledWith('Задание не найдено')
    expect(card(wrapper).props('modelValue')).toBe(false)
    expect(router.route.query).toEqual({})
  })

  it('без параметра задание не запрашивается', async () => {
    await open()

    expect(mobileApi.getTaskById).not.toHaveBeenCalled()
  })
})
