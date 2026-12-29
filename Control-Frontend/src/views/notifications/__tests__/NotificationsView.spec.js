// @vitest-environment jsdom
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import { createPinia, setActivePinia } from 'pinia'
import dayjs from 'dayjs'

const open = vi.fn()
vi.mock('@/composables/useOpenNotification', () => ({ useOpenNotification: () => ({ open }) }))
vi.mock('@/router', () => ({ default: { push: vi.fn() } }))
vi.mock('@/api/notifications', () => ({
  notificationsApi: {
    list: vi.fn(), poll: vi.fn(), read: vi.fn(), getSubscriptions: vi.fn(), setSubscription: vi.fn()
  }
}))

import { notificationsApi } from '@/api/notifications'
import { useAuthStore } from '@/stores/auth'
import { useNotificationsStore } from '@/stores/notifications'
import NotificationsView from '../NotificationsView.vue'

const occurredAt = '2026-12-20T12:00:00Z'
const item = (id, extra = {}) => ({
  id, type: 'Downtime', text: `Текст ${id}`, immId: 'imm1', taskId: 't1', sourceId: 'ev1',
  occurredAt, createdAt: occurredAt, status: 'New', rows: null, unreadIds: [id], ...extra
})
const page = (items, nextCursor = null) => ({ data: { items, nextCursor } })
const summary = item(9, {
  type: 'ConnectionLost', text: 'Нет связи с 3 ТПА', taskId: null,
  rows: [
    { id: 9, text: 'ТПА-1: нет связи', immId: 'a', taskId: null, status: 'New' },
    { id: 8, text: 'ТПА-2: нет связи', immId: 'b', taskId: null, status: 'New' }
  ]
})

async function mountView(role = 'Manager') {
  useAuthStore().user = { id: 'u1', role }
  const wrapper = mount(NotificationsView, { global: { plugins: [ElementPlus] } })
  await flushPromises()
  return wrapper
}

const rows = wrapper => wrapper.findAll('[data-test="notification-item"]')
const typeOptions = wrapper => wrapper.vm.typeOptions.map(o => o.value)

describe('NotificationsView', () => {
  beforeEach(() => {
    vi.resetAllMocks()
    localStorage.clear()
    setActivePinia(createPinia())
    notificationsApi.list.mockResolvedValue(page([item(2), item(1, { status: 'Read' })]))
    notificationsApi.getSubscriptions.mockResolvedValue({ data: [] })
    open.mockResolvedValue()
  })

  it('показывает оба статуса, заголовок, текст и время', async () => {
    const wrapper = await mountView()

    expect(rows(wrapper)[0].text()).toContain('Новое')
    expect(rows(wrapper)[0].text()).toContain('Простой: укажите причину')
    expect(rows(wrapper)[0].text()).toContain('Текст 2')
    expect(rows(wrapper)[0].text()).toContain(dayjs(occurredAt).format('DD.MM.YYYY HH:mm'))
    expect(rows(wrapper)[1].text()).toContain('Прочитано')
  })

  it('смена фильтра запрашивает список с новыми параметрами и без cursor', async () => {
    notificationsApi.list.mockResolvedValue(page([item(2)], 2))
    const wrapper = await mountView()

    wrapper.vm.filters.type = 'Downtime'
    wrapper.vm.filters.status = 'New'
    wrapper.vm.filters.dateRange = ['2026-12-01', '2026-12-03']
    await flushPromises()

    expect(notificationsApi.list).toHaveBeenLastCalledWith({
      type: 'Downtime',
      status: 'New',
      from: dayjs('2026-12-01').startOf('day').toISOString(),
      to: dayjs('2026-12-04').startOf('day').toISOString()
    })
    expect(notificationsApi.list.mock.lastCall[0].cursor).toBeUndefined()
  })

  it('«Показать ещё» передаёт cursor и добавляет строки', async () => {
    notificationsApi.list
      .mockResolvedValueOnce(page([item(3)], 3))
      .mockResolvedValueOnce(page([item(2)]))
    const wrapper = await mountView()

    await wrapper.find('[data-test="load-more"]').trigger('click')
    await flushPromises()

    expect(notificationsApi.list.mock.lastCall[0].cursor).toBe(3)
    expect(rows(wrapper)).toHaveLength(2)
    expect(wrapper.find('[data-test="load-more"]').exists()).toBe(false)
  })

  it('поздний ответ прежнего фильтра не перезаписывает список', async () => {
    let resolveFirst
    notificationsApi.list
      .mockReturnValueOnce(new Promise(resolve => { resolveFirst = resolve }))
      .mockResolvedValueOnce(page([item(5)]))
    const wrapper = await mountView()

    wrapper.vm.filters.status = 'New'
    await flushPromises()
    resolveFirst(page([item(1)]))
    await flushPromises()

    expect(rows(wrapper)).toHaveLength(1)
    expect(rows(wrapper)[0].text()).toContain('Текст 5')
  })

  it('клик открывает уведомление и помечает строку прочитанной', async () => {
    const wrapper = await mountView('ShiftLead')

    await wrapper.find('[data-test="notification-open-item"]').trigger('click')
    await flushPromises()

    expect(open).toHaveBeenCalledWith(expect.objectContaining({ id: 2 }), undefined)
    expect(rows(wrapper)[0].text()).toContain('Прочитано')
  })

  it('сводная раскрывается без прочтения; клик по строке открывает её и читает группу', async () => {
    notificationsApi.list.mockResolvedValue(page([summary]))
    const wrapper = await mountView()
    expect(wrapper.text()).not.toContain('ТПА-2: нет связи')

    await wrapper.find('[data-test="notification-expand"]').trigger('click')
    await flushPromises()

    expect(wrapper.text()).toContain('ТПА-2: нет связи')
    expect(open).not.toHaveBeenCalled()
    expect(notificationsApi.read).not.toHaveBeenCalled()
    expect(rows(wrapper)[0].text()).toContain('Новое')

    await wrapper.findAll('[data-test="notification-row"]')[1].trigger('click')
    await flushPromises()

    expect(open).toHaveBeenCalledWith(expect.objectContaining({ id: 9 }), expect.objectContaining({ id: 8 }))
    expect(rows(wrapper)[0].text()).not.toContain('Новое')
  })

  it('кнопки «Прочитать все» нет', async () => {
    const wrapper = await mountView()

    expect(wrapper.text()).not.toContain('Прочитать все')
  })

  it('при росте счётчика предлагает «Показать новые» и сама не перечитывается', async () => {
    const wrapper = await mountView()
    const store = useNotificationsStore()
    // Первый опрос — не рост: накопившееся уже в списке
    store.$patch({ lastId: 2, unreadCount: 1 })
    await flushPromises()
    expect(wrapper.find('[data-test="show-new"]').exists()).toBe(false)

    store.unreadCount = 2
    await flushPromises()
    expect(notificationsApi.list).toHaveBeenCalledTimes(1)

    await wrapper.find('[data-test="show-new"]').trigger('click')
    await flushPromises()

    expect(notificationsApi.list).toHaveBeenCalledTimes(2)
    expect(wrapper.find('[data-test="show-new"]').exists()).toBe(false)
  })

  it.each([
    ['Adjuster', ['TaskIssued', 'PlanReached', 'Downtime', 'ConnectionLost', 'SetupOutput']],
    ['ShiftLead', ['Downtime', 'ConnectionLost', 'UnplannedRun']],
    ['Manager', ['Downtime', 'ConnectionLost', 'SetupOutput', 'UnplannedRun']],
    ['Admin', ['Downtime', 'ConnectionLost', 'SetupOutput', 'UnplannedRun']]
  ])('типы в фильтре для %s', async (role, types) => {
    const wrapper = await mountView(role)

    expect(typeOptions(wrapper)).toEqual(types)
  })

  it.each(['Manager', 'Admin'])('панель подписки видна %s', async role => {
    const wrapper = await mountView(role)

    expect(wrapper.find('[data-test="notification-subscriptions"]').exists()).toBe(true)
    expect(notificationsApi.getSubscriptions).toHaveBeenCalled()
  })

  it.each(['Adjuster', 'ShiftLead'])('панели подписки у %s нет', async role => {
    const wrapper = await mountView(role)

    expect(wrapper.find('[data-test="notification-subscriptions"]').exists()).toBe(false)
    expect(notificationsApi.getSubscriptions).not.toHaveBeenCalled()
  })
})
