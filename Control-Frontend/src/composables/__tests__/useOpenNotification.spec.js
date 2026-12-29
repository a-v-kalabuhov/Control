// @vitest-environment jsdom
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'

const push = vi.fn()
vi.mock('vue-router', () => ({ useRouter: () => ({ push }) }))
vi.mock('@/router', () => ({ default: { push: vi.fn() } }))
vi.mock('@/api/notifications', () => ({ notificationsApi: { poll: vi.fn(), read: vi.fn() } }))
vi.mock('@/api/shiftStaffing', () => ({ shiftStaffingApi: { nearest: vi.fn(), item: vi.fn() } }))

import { notificationsApi } from '@/api/notifications'
import { shiftStaffingApi } from '@/api/shiftStaffing'
import { useAuthStore } from '@/stores/auth'
import { notificationRoute, useOpenNotification } from '../useOpenNotification'

// Полдень UTC: в любом поясе от -11 до +11 день тот же
const occurredAt = '2026-12-20T12:00:00Z'
const item = (type, extra = {}) =>
  ({ id: 4, type, immId: 'imm1', taskId: 't1', sourceId: 'ev1', occurredAt, unreadIds: [4], ...extra })
const summary = item('ConnectionLost', { taskId: null, rows: [{ id: 4 }, { id: 5 }, { id: 6 }] })

const tasks = { path: '/tasks', query: { task: 't1' } }
const mobileTasks = { path: '/mobile/tasks', query: { task: 't1' } }

describe('notificationRoute', () => {
  const unplanned = {
    path: '/unplanned-runs', query: { dateFrom: '2026-12-20', dateTo: '2026-12-20', immId: 'imm1' }
  }

  it.each([
    ['TaskIssued', tasks, mobileTasks],
    ['PlanReached', tasks, mobileTasks],
    ['SetupOutput', tasks, mobileTasks],
    ['Downtime',
      { path: '/downtimes', query: { dateFrom: '2026-12-20', dateTo: '2026-12-20', immId: 'imm1', eventId: 'ev1' } },
      { path: '/mobile/downtimes', query: { eventId: 'ev1', immId: 'imm1', start: occurredAt } }],
    ['ConnectionLost', { path: '/', query: { imm: 'imm1' } }, mobileTasks],
    ['UnplannedRun', unplanned, null]
  ])('%s', (type, manager, adjuster) => {
    expect(notificationRoute(item(type), 'Admin')).toEqual(manager)
    expect(notificationRoute(item(type), 'Manager')).toEqual(manager)
    expect(notificationRoute(item(type), 'Adjuster')).toEqual(adjuster)
    expect(notificationRoute(item(type), 'ShiftLead')).toBeNull()
  })

  it('сводная по обрывам', () => {
    expect(notificationRoute(summary, 'Manager')).toEqual({ path: '/' })
    expect(notificationRoute(summary, 'Adjuster')).toBeNull()
    expect(notificationRoute(summary, 'ShiftLead')).toBeNull()
  })
})

describe('useOpenNotification', () => {
  beforeEach(() => {
    vi.resetAllMocks()
    setActivePinia(createPinia())
    notificationsApi.read.mockResolvedValue({})
    notificationsApi.poll.mockResolvedValue({ data: { unreadCount: 0, lastId: 0, items: [] } })
    shiftStaffingApi.nearest.mockResolvedValue({ data: { item: { itemId: 'i1' } } })
    shiftStaffingApi.item.mockResolvedValue({ data: { imms: [{ tasks: [] }, { tasks: [{ id: 't1' }] }] } })
  })

  async function open(role, value, row) {
    useAuthStore().user = { id: 'u1', role }
    await useOpenNotification().open(value, row)
  }

  it('читает, затем переходит', async () => {
    await open('Manager', item('TaskIssued'))
    expect(notificationsApi.read).toHaveBeenCalledWith(4)
    expect(notificationsApi.read.mock.invocationCallOrder[0]).toBeLessThan(push.mock.invocationCallOrder.at(-1))
    expect(push).toHaveBeenLastCalledWith(tasks)
  })

  it('ошибка read переходу не мешает', async () => {
    notificationsApi.read.mockRejectedValue(new Error('net'))
    await open('Adjuster', item('TaskIssued'))
    expect(push).toHaveBeenLastCalledWith(mobileTasks)
  })

  it('строка сводной — читается и открывается она', async () => {
    await open('Adjuster', summary, { id: 5, immId: 'imm2', taskId: 't2' })
    expect(notificationsApi.read).toHaveBeenCalledWith(5)
    expect(push).toHaveBeenLastCalledWith({ path: '/mobile/tasks', query: { task: 't2' } })
  })

  it.each([['Adjuster', '/mobile/notifications'], ['ShiftLead', '/shift-lead/notifications']])(
    'сводная у %s ведёт на список', async (role, path) => {
      await open(role, summary)
      expect(push).toHaveBeenLastCalledWith(path)
    })

  it.each(['Downtime', 'ConnectionLost'])('старший: %s — задание в ближайшей смене', async type => {
    await open('ShiftLead', item(type))
    expect(shiftStaffingApi.item).toHaveBeenCalledWith('i1')
    expect(push).toHaveBeenLastCalledWith('/shift-lead/items/i1/tasks/t1')
  })

  it.each([
    ['нет смены', () => shiftStaffingApi.nearest.mockResolvedValue({ data: { item: null } })],
    ['нет задания', () => shiftStaffingApi.item.mockResolvedValue({ data: { imms: [{ tasks: [] }] } })],
    ['ошибка 500', () => shiftStaffingApi.item.mockRejectedValue({ response: { status: 500 } })]
  ])('старший: %s — список', async (_, arrange) => {
    arrange()
    await open('ShiftLead', item('Downtime'))
    expect(push).toHaveBeenLastCalledWith('/shift-lead/notifications')
  })

  it.each(['TaskIssued', 'UnplannedRun'])('старший: %s — список, смена не запрашивается', async type => {
    await open('ShiftLead', item(type))
    expect(shiftStaffingApi.nearest).not.toHaveBeenCalled()
    expect(push).toHaveBeenLastCalledWith('/shift-lead/notifications')
  })
})
