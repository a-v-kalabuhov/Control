// @vitest-environment jsdom
import { describe, it, expect, vi } from 'vitest'
import { nextTick } from 'vue'
import { usePlanConflictsStore } from '@/stores/planConflicts'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus from 'element-plus'
import dayjs from 'dayjs'
import { useAuthStore } from '@/stores/auth'
import CompleteSetupDialog from '@/components/mobile/CompleteSetupDialog.vue'
import TaskDetailModal from '../TaskDetailModal.vue'

vi.mock('@/api/mobile', () => ({
  mobileApi: {
    getSetupSummary: vi.fn(() => Promise.resolve({ data: { cycles: 2, parts: 8, goodQuantity: 8, editable: true } })),
    completeSetup: vi.fn(() => Promise.resolve({ data: {} }))
  }
}))

function mountModal(task) {
  setActivePinia(createPinia())
  return mount(TaskDetailModal, {
    props: { modelValue: true, task },
    global: { plugins: [ElementPlus] },
    attachTo: document.body
  })
}

describe('TaskDetailModal — рабочий режим', () => {
  // Находка 4: до загрузки задания (task === null) строка «Рабочий режим»
  // должна показывать прочерк, как соседние строки, а не «Автомат» по умолчанию.
  it('без задания показывает прочерк, а не «Автомат»', async () => {
    const wrapper = mountModal(null)
    await flushPromises()
    expect(wrapper.text()).toContain('—')
    expect(wrapper.text()).not.toContain('Автомат')
  })

  it('workMode отсутствует в загруженном задании → прочерк', async () => {
    const wrapper = mountModal({ id: 't1', status: 'Planned' })
    await flushPromises()
    const cells = wrapper.findAll('.el-descriptions__cell')
    const idx = cells.findIndex(c => c.text() === 'Рабочий режим')
    expect(cells[idx + 1].text()).toBe('—')
  })

  it('workMode: Auto → «Автомат»', async () => {
    const wrapper = mountModal({ id: 't1', status: 'Planned', workMode: 'Auto' })
    await flushPromises()
    const cells = wrapper.findAll('.el-descriptions__cell')
    const idx = cells.findIndex(c => c.text() === 'Рабочий режим')
    expect(cells[idx + 1].text()).toBe('Автомат')
  })

  it('workMode: SemiAuto → «Полуавтомат»', async () => {
    const wrapper = mountModal({ id: 't1', status: 'Planned', workMode: 'SemiAuto' })
    await flushPromises()
    const cells = wrapper.findAll('.el-descriptions__cell')
    const idx = cells.findIndex(c => c.text() === 'Рабочий режим')
    expect(cells[idx + 1].text()).toBe('Полуавтомат')
  })
})

describe('TaskDetailModal — план задания (PZP-14)', () => {
  const cellText = (wrapper, label) => {
    const cells = wrapper.findAll('.el-descriptions__cell')
    const idx = cells.findIndex(c => c.text() === label)
    return cells[idx + 1].text()
  }

  it('показывает норматив, выпуск, буфер с расшифровкой и плановое окончание', async () => {
    const wrapper = mountModal({
      id: 't1', status: 'Issued',
      plannedSetupMinutes: 30, releaseBufferFixedMinutes: 10, releaseBufferPercent: 10,
      plannedReleaseSeconds: 1500, plannedReleaseBufferSeconds: 750,
      plannedEndAt: '2026-10-15T06:07:30Z'
    })
    await flushPromises()

    expect(cellText(wrapper, 'Норматив наладки')).toBe('30 мин')
    expect(cellText(wrapper, 'Выпуск (расчёт)')).toBe('25 мин')
    expect(cellText(wrapper, 'Буфер выпуска')).toBe('13 мин (10 мин + 10 %)')
    expect(cellText(wrapper, 'Плановое окончание'))
      .toBe(dayjs('2026-10-15T06:07:30Z').format('DD.MM.YYYY HH:mm'))
  })

  it('без расчёта выпуска показывает прочерки, норматив — всегда', async () => {
    const wrapper = mountModal({
      id: 't1', status: 'Planned',
      plannedSetupMinutes: 45, releaseBufferFixedMinutes: 10, releaseBufferPercent: 10,
      plannedReleaseSeconds: null, plannedReleaseBufferSeconds: null, plannedEndAt: null
    })
    await flushPromises()

    expect(cellText(wrapper, 'Норматив наладки')).toBe('45 мин')
    expect(cellText(wrapper, 'Выпуск (расчёт)')).toBe('—')
    expect(cellText(wrapper, 'Буфер выпуска')).toBe('—')
    expect(cellText(wrapper, 'Плановое окончание')).toBe('—')
  })
})

describe('TaskDetailModal — гнёздовость задания (PZP-36)', () => {
  const cellText = (wrapper, label) => {
    const cells = wrapper.findAll('.el-descriptions__cell')
    const idx = cells.findIndex(c => c.text() === label)
    return cells[idx + 1]?.text()
  }

  it('показывает рабочую гнёздовость задания или прочерк', async () => {
    const wrapper = mountModal({ id: 't1', status: 'Planned', cavities: 2 })
    await flushPromises()
    expect(cellText(wrapper, 'Гнёзда')).toBe('2')

    await wrapper.setProps({ task: { id: 't1', status: 'Planned', cavities: null } })
    await flushPromises()
    expect(cellText(wrapper, 'Гнёзда')).toBe('—')
  })
})

describe('TaskDetailModal — вкладки', () => {
  it('по умолчанию «Данные задания»; «Результаты выполнения» монтируют вкладку итогов с id задания', async () => {
    const wrapper = mount(TaskDetailModal, {
      props: { modelValue: true, task: { id: 't1', status: 'InProgress' } },
      global: {
        plugins: [ElementPlus, createPinia()],
        stubs: { TaskResultsTab: { name: 'TaskResultsTab', props: ['taskId'], template: '<div class="results-stub" />' } }
      },
      attachTo: document.body
    })
    await flushPromises()

    const tabs = wrapper.findAll('.el-tabs__item').map(t => t.text())
    expect(tabs).toEqual(['Данные задания', 'Результаты выполнения'])
    expect(wrapper.findComponent({ name: 'TaskResultsTab' }).exists()).toBe(false)

    await wrapper.findAll('.el-tabs__item')[1].trigger('click')
    await flushPromises()

    const tab = wrapper.findComponent({ name: 'TaskResultsTab' })
    expect(tab.exists()).toBe(true)
    expect(tab.props('taskId')).toBe('t1')

    await wrapper.setProps({ task: { id: 't2', status: 'Completed' } })
    await flushPromises()
    expect(wrapper.findComponent({ name: 'TaskResultsTab' }).exists()).toBe(false)   // сброс на «Данные задания»
  })

  it('закрытие снаружи (modelValue=false) сбрасывает вкладку на «Данные задания»', async () => {
    const task = { id: 't1', status: 'InProgress' }
    const wrapper = mount(TaskDetailModal, {
      props: { modelValue: true, task },
      global: {
        plugins: [ElementPlus, createPinia()],
        stubs: { TaskResultsTab: { name: 'TaskResultsTab', props: ['taskId'], template: '<div class="results-stub" />' } }
      },
      attachTo: document.body
    })
    await flushPromises()
    await wrapper.findAll('.el-tabs__item')[1].trigger('click')
    await flushPromises()
    expect(wrapper.findComponent({ name: 'TaskResultsTab' }).exists()).toBe(true)

    await wrapper.setProps({ modelValue: false })
    await flushPromises()
    await wrapper.setProps({ modelValue: true })
    await flushPromises()

    expect(wrapper.findComponent({ name: 'TaskResultsTab' }).exists()).toBe(false)
  })
})

describe('TaskDetailModal — только чтение', () => {
  it('readonly: нет кнопок действий и поля причины закрытия, вкладки на месте', async () => {
    setActivePinia(createPinia())
    const { useAuthStore } = await import('@/stores/auth')
    useAuthStore().userRole = 'Manager'   // у менеджера без readonly были бы «Редактировать», «Закрыть задание» и поле причины
    const wrapper = mount(TaskDetailModal, {
      props: { modelValue: true, task: { id: 't1', status: 'InProgress', planQuantity: 10, actualQuantity: 1 }, readonly: true },
      global: { plugins: [ElementPlus], stubs: { TaskResultsTab: true } },
      attachTo: document.body
    })
    await flushPromises()

    const buttons = wrapper.findAll('button').map(b => b.text())
    for (const label of ['Редактировать', 'Выдать', 'Завершить', 'Закрыть задание']) {
      expect(buttons).not.toContain(label)
    }
    expect(buttons).toContain('Назад')
    expect(wrapper.find('textarea').exists()).toBe(false)
    expect(wrapper.findAll('.el-tabs__item').map(t => t.text())).toEqual(['Данные задания', 'Результаты выполнения'])
    wrapper.unmount()
  })
})

describe('TaskDetailModal — заказ', () => {
  const cellText = (wrapper, label) => {
    const cells = wrapper.findAll('.el-descriptions__cell')
    const idx = cells.findIndex(c => c.text() === label)
    return idx >= 0 ? cells[idx + 1].text() : undefined
  }

  it('показывает номер и дату заказа', async () => {
    const wrapper = mountModal({ id: 't1', status: 'Planned', orderId: 'o1', orderNumber: 'ORD-77', orderDate: '2026-10-01T00:00:00Z' })
    await flushPromises()

    expect(cellText(wrapper, 'Заказ')).toBe(`ORD-77 от ${dayjs('2026-10-01T00:00:00Z').format('DD.MM.YYYY')}`)
  })

  it('без заказа показывает компанию типа изделия', async () => {
    const wrapper = mountModal({
      id: 't1', status: 'Planned', orderId: null, orderCustomer: 'Не используется',
      productTypeCompany: 'ООО Компания'
    })
    await flushPromises()

    expect(cellText(wrapper, 'Заказчик')).toBe('ООО Компания')
    expect(wrapper.find('[data-test="customer-mismatch"]').exists()).toBe(false)
  })

  it('привязанный заказ без заказчика не подставляет компанию типа', async () => {
    const wrapper = mountModal({
      id: 't1', status: 'Planned', orderId: 'o1', orderCustomer: null,
      productTypeCompany: 'ООО Компания'
    })
    await flushPromises()

    expect(cellText(wrapper, 'Заказчик')).toBe('—')
  })

  it('при разных заказчиках показывает значение заказа и предупреждение', async () => {
    const wrapper = mountModal({
      id: 't1', status: 'Planned', orderId: 'o1', orderCustomer: 'ООО Заказ',
      productTypeCompany: 'ООО Тип'
    })
    await flushPromises()

    expect(cellText(wrapper, 'Заказчик')).toBe('ООО Заказ')
    expect(wrapper.find('[data-test="customer-mismatch"]').exists()).toBe(true)
  })

  it('заказ без даты — только номер; без заказа — прочерк', async () => {
    const noDate = mountModal({ id: 't1', status: 'Planned', orderId: 'o1', orderNumber: 'ORD-78', orderDate: null })
    await flushPromises()
    expect(cellText(noDate, 'Заказ')).toBe('ORD-78')
    noDate.unmount()

    const none = mountModal({ id: 't2', status: 'Planned', orderId: null, orderNumber: null })
    await flushPromises()
    expect(cellText(none, 'Заказ')).toBe('—')
  })
})

describe('TaskDetailModal — вес детали (PZP-24)', () => {
  it('показывает вес и разрешает менеджеру открыть закрытое задание на правку', async () => {
    const wrapper = mountModal({ id: 't1', status: 'Closed', partWeightGrams: 12.5 })
    const { useAuthStore } = await import('@/stores/auth')
    useAuthStore().userRole = 'Manager'
    await nextTick()

    const cells = wrapper.findAll('.el-descriptions__cell')
    const idx = cells.findIndex(c => c.text() === 'Вес детали')
    expect(cells[idx + 1].text()).toBe('12.5 г')
    expect(wrapper.vm.canEdit).toBe(true)
    wrapper.unmount()
  })
  it('администратор тоже может открыть закрытое задание на правку веса', async () => {
    const wrapper = mountModal({ id: 't1', status: 'Closed', partWeightGrams: 12.5 })
    const { useAuthStore } = await import('@/stores/auth')
    useAuthStore().userRole = 'Admin'
    await nextTick()

    expect(wrapper.vm.canEdit).toBe(true)
    wrapper.unmount()
  })
})

describe('TaskDetailModal — тарная единица (PZP-29)', () => {
  it('показывает тарную единицу в данных задания', async () => {
    const wrapper = mountModal({ id: 't1', status: 'Planned', packagingUnit: 24 })
    await flushPromises()

    const cells = wrapper.findAll('.el-descriptions__cell')
    const idx = cells.findIndex(c => c.text() === 'Тарная единица')
    expect(cells[idx + 1].text()).toBe('24 шт.')
    wrapper.unmount()
  })
})

describe('TaskDetailModal — конфликты (PZP-07b)', () => {
  const items = [{ kind: 'Plan', resource: 'Imm', overlapSeconds: 3000,
    task: { id: 't1', productArticle: 'A1.0', moldName: 'ПФ-1', immName: 'ТПА-1' },
    other: { id: 't2', productArticle: 'A2.0', moldName: 'ПФ-2', immName: 'ТПА-1' } }]

  it('показывает блок конфликтов, клик по строке — open-task с другим заданием', async () => {
    const wrapper = mountModal({ id: 't1', status: 'Planned' })
    usePlanConflictsStore().data = { taskCount: 2, planCount: 1, deviationCount: 0, items }
    await nextTick()

    const block = wrapper.find('[data-test="task-conflicts"]')
    expect(block.text()).toContain('Конфликт плана по ТПА с «A2.0 · ПФ-2 · ТПА-1», пересечение 50м')
    await block.find('[data-test="task-conflict-row"]').trigger('click')
    expect(wrapper.emitted('open-task')[0]).toEqual(['t2'])
  })

  it('нет конфликтов — нет блока', async () => {
    const wrapper = mountModal({ id: 't9', status: 'Planned' })
    usePlanConflictsStore().data = { taskCount: 2, planCount: 1, deviationCount: 0, items }
    await nextTick()
    expect(wrapper.find('[data-test="task-conflicts"]').exists()).toBe(false)
  })
})

describe('TaskDetailModal — завершение забытой наладки (BL-85)', () => {
  const button = (wrapper) => wrapper.find('[data-test="complete-setup"]')

  async function mountAs(role, props) {
    const wrapper = mountModal(null)
    useAuthStore().userRole = role
    await wrapper.setProps({ task: { id: 't1', status: 'Setup' }, ...props })
    return wrapper
  }

  it.each([
    ['Manager', true], ['Admin', true], ['Adjuster', false], ['Observer', false], ['Operator', false]
  ])('роль %s: кнопка видна — %s', async (role, visible) => {
    const wrapper = await mountAs(role)
    expect(button(wrapper).exists()).toBe(visible)
    wrapper.unmount()
  })

  it('кнопки нет вне наладки и в режиме просмотра', async () => {
    const wrapper = await mountAs('Manager', { task: { id: 't1', status: 'InProgress' } })
    expect(button(wrapper).exists()).toBe(false)
    await wrapper.setProps({ task: { id: 't1', status: 'Setup' }, readonly: true })
    expect(button(wrapper).exists()).toBe(false)
    wrapper.unmount()
  })

  it('кнопка открывает диалог, завершение отдаёт id задания родителю', async () => {
    const wrapper = await mountAs('Manager')
    await button(wrapper).trigger('click')
    await flushPromises()

    const dialog = wrapper.findComponent(CompleteSetupDialog)
    expect(dialog.props('modelValue')).toBe(true)
    expect(document.body.textContent).toContain('В наладке: 2 цикла, 8 деталей')
    // Диалог рендерится в body, вне дерева wrapper'а
    const submit = [...document.body.querySelectorAll('button')].filter(b => b.textContent.trim() === 'Завершить')
    expect(submit).toHaveLength(1)
    submit[0].click()
    await flushPromises()

    expect(wrapper.emitted('setup-completed')).toEqual([['t1']])
    expect(dialog.props('modelValue')).toBe(false)
    wrapper.unmount()
  })
})
