// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'

vi.mock('@/router', () => ({ default: { push: vi.fn() } }))
vi.mock('@/api/notifications', () => ({
  notificationsApi: { poll: vi.fn(), read: vi.fn() }
}))

import { notificationsApi } from '@/api/notifications'
import { useAuthStore } from '@/stores/auth'
import { resetAuthScopedStores } from '@/stores/authScopedStores'
import { NOTIFICATIONS_POLL_MS, useNotificationsStore } from '../notifications'

const item = id => ({ id, unreadIds: [id], type: 'Downtime', text: `n${id}` })
const response = (unreadCount, lastId, items = []) => ({ data: { unreadCount, lastId, items } })
const tick = () => vi.advanceTimersByTimeAsync(NOTIFICATIONS_POLL_MS)

describe('notifications store', () => {
  let store

  beforeEach(() => {
    vi.useFakeTimers()
    vi.resetAllMocks()
    setActivePinia(createPinia())
    useAuthStore().user = { id: 'u1', role: 'Adjuster' }
    notificationsApi.poll.mockResolvedValue(response(5, 0))
    notificationsApi.read.mockResolvedValue({})
    store = useNotificationsStore()
  })

  afterEach(() => {
    store.stop()
    vi.useRealTimers()
  })

  it('первый опрос без afterId, дальше — с запомненным lastId, в том числе 0', async () => {
    store.start()
    await tick()
    expect(notificationsApi.poll.mock.calls).toEqual([[undefined], [0]])
    expect(store.unreadCount).toBe(5)
    expect(store.cards).toEqual([])
  })

  it('lastId дальше не меняется, новые дают карточки', async () => {
    notificationsApi.poll
      .mockResolvedValueOnce(response(0, 7))
      .mockResolvedValue(response(1, 9, [item(9)]))
    store.start()
    await tick()
    await tick()
    expect(notificationsApi.poll.mock.calls).toEqual([[undefined], [7], [7]])
    expect(store.cards).toHaveLength(1)
    expect(store.items).toEqual([item(9)])
  })

  it('повторный start — один таймер', async () => {
    store.start()
    store.start()
    await tick()
    expect(notificationsApi.poll).toHaveBeenCalledTimes(2)
  })

  it('пока прежний запрос идёт, новый не уходит', async () => {
    notificationsApi.poll.mockReturnValue(new Promise(() => {}))
    store.start()
    await tick()
    await tick()
    expect(notificationsApi.poll).toHaveBeenCalledTimes(1)
  })

  it('ошибка оставляет показанное, опрос продолжается', async () => {
    notificationsApi.poll
      .mockResolvedValueOnce(response(3, 1))
      .mockRejectedValueOnce(new Error('net'))
      .mockResolvedValue(response(4, 2))
    store.start()
    await tick()
    expect(store.unreadCount).toBe(3)
    await tick()
    expect(store.unreadCount).toBe(4)
  })

  it('dismiss убирает карточку, прочтением не считается и не возвращает её', async () => {
    notificationsApi.poll.mockResolvedValueOnce(response(0, 0)).mockResolvedValue(response(1, 1, [item(1)]))
    store.start()
    await tick()
    store.dismiss(store.cards[0].key)
    await tick()
    expect(store.cards).toEqual([])
    expect(notificationsApi.read).not.toHaveBeenCalled()
  })

  it('read отмечает и сразу опрашивает', async () => {
    store.start()
    await vi.advanceTimersByTimeAsync(0)
    await store.read(3)
    await vi.advanceTimersByTimeAsync(0)
    expect(notificationsApi.read).toHaveBeenCalledWith(3)
    expect(notificationsApi.poll).toHaveBeenCalledTimes(2)
  })

  it('read дожидается идущего опроса и опрашивает ещё раз', async () => {
    let finish
    notificationsApi.poll.mockReturnValueOnce(new Promise(resolve => { finish = resolve }))
    store.start()
    await store.read(3)
    expect(notificationsApi.poll).toHaveBeenCalledTimes(1)
    finish(response(1, 3))
    await vi.advanceTimersByTimeAsync(0)
    expect(notificationsApi.poll).toHaveBeenCalledTimes(2)
  })

  it('ошибка read не выбрасывается', async () => {
    notificationsApi.read.mockRejectedValue(new Error('net'))
    await expect(store.read(3)).resolves.toBeUndefined()
  })

  it('смена пользователя: поздний ответ прежнего опроса отбрасывается', async () => {
    let finish
    notificationsApi.poll.mockResolvedValueOnce(response(2, 0)).mockResolvedValueOnce(response(3, 1, [item(1)]))
      .mockReturnValueOnce(new Promise(resolve => { finish = resolve }))
      .mockResolvedValue(response(0, 0))
    store.start()
    await tick()
    await tick()
    resetAuthScopedStores('u2', true)
    expect(store.unreadCount).toBe(0)
    expect(store.cards).toEqual([])
    finish(response(8, 9, [item(9)]))
    await vi.advanceTimersByTimeAsync(0)
    expect(store.unreadCount).toBe(0)
    expect(store.cards).toEqual([])
    expect(store.items).toEqual([])
    await tick()
    expect(notificationsApi.poll).toHaveBeenLastCalledWith(undefined)
  })

  it('другой пользователь без force тоже очищает', async () => {
    store.start()
    await vi.advanceTimersByTimeAsync(0)
    resetAuthScopedStores('u2')
    expect(store.unreadCount).toBe(0)
  })

  it('тот же пользователь без force — состояние сохранено', async () => {
    store.start()
    await vi.advanceTimersByTimeAsync(0)
    resetAuthScopedStores('u1')
    expect(store.unreadCount).toBe(5)
  })
})
