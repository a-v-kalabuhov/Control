// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { ref } from 'vue'

const push = vi.fn()
const sound = vi.hoisted(() => ({ create: vi.fn(), play: vi.fn(), dispose: vi.fn() }))
vi.mock('vue-router', () => ({ useRouter: () => ({ push }) }))
vi.mock('@/router', () => ({ default: { push: vi.fn() } }))
vi.mock('@/api/notifications', () => ({ notificationsApi: { poll: vi.fn(), read: vi.fn() } }))
vi.mock('@/utils/notificationSound', () => ({ createNotificationSound: sound.create }))

import { notificationsApi } from '@/api/notifications'
import { useAuthStore } from '@/stores/auth'
import { NOTIFICATIONS_POLL_MS } from '@/stores/notifications'
import NotificationCenter from '../NotificationCenter.vue'

const item = id => ({
  id, unreadIds: [id], type: 'TaskIssued', text: `ТПА-${id} · Крышка`, immId: 'imm1', taskId: 't1'
})
const response = (unreadCount, lastId, items = []) => ({ data: { unreadCount, lastId, items } })
const tick = () => vi.advanceTimersByTimeAsync(NOTIFICATIONS_POLL_MS)

describe('NotificationCenter', () => {
  let wrapper

  beforeEach(() => {
    vi.useFakeTimers()
    vi.resetAllMocks()
    setActivePinia(createPinia())
    sound.create.mockReturnValue({ needsUnlock: ref(true), play: sound.play, dispose: sound.dispose })
    notificationsApi.read.mockResolvedValue({})
    notificationsApi.poll.mockResolvedValueOnce(response(5, 0)).mockResolvedValue(response(6, 1, [item(1)]))
  })

  afterEach(() => {
    wrapper?.unmount()
    vi.useRealTimers()
  })

  async function mountAs(role) {
    useAuthStore().user = { id: 'u1', role }
    wrapper = mount(NotificationCenter)
    await vi.advanceTimersByTimeAsync(0)
  }

  it('первый опрос не даёт ни карточек, ни звука', async () => {
    await mountAs('Adjuster')
    expect(wrapper.find('[data-test="notification-card"]').exists()).toBe(false)
    expect(sound.play).not.toHaveBeenCalled()
  })

  it.each(['Adjuster', 'ShiftLead'])('%s — полоска и один сигнал на уведомление', async role => {
    await mountAs(role)
    expect(wrapper.text()).toContain('Коснитесь, чтобы включить звук')
    await tick()
    await tick()
    expect(sound.play.mock.calls).toEqual([[1]])
  })

  it.each(['Manager', 'Admin'])('%s — без звука и полоски', async role => {
    await mountAs(role)
    await tick()
    expect(wrapper.find('[data-test="notification-card"]').exists()).toBe(true)
    expect(sound.create).not.toHaveBeenCalled()
    expect(wrapper.text()).not.toContain('Коснитесь')
  })

  it('клик по карточке — read и переход', async () => {
    await mountAs('Manager')
    await tick()
    expect(wrapper.text()).toContain('Выдано задание')
    expect(wrapper.text()).toContain('ТПА-1 · Крышка')
    await wrapper.find('[data-test="notification-open"]').trigger('click')
    await vi.advanceTimersByTimeAsync(0)
    expect(notificationsApi.read).toHaveBeenCalledWith(1)
    expect(push).toHaveBeenCalledWith({ path: '/tasks', query: { task: 't1' } })
    expect(wrapper.find('[data-test="notification-card"]').exists()).toBe(false)
  })

  it('крестик закрывает без прочтения', async () => {
    await mountAs('Manager')
    await tick()
    await wrapper.find('[data-test="notification-close"]').trigger('click')
    expect(wrapper.find('[data-test="notification-card"]').exists()).toBe(false)
    expect(notificationsApi.read).not.toHaveBeenCalled()
  })

  it('сводная карточка ведёт на список и ничего не помечает', async () => {
    notificationsApi.poll.mockReset()
    notificationsApi.poll.mockResolvedValueOnce(response(0, 0))
      .mockResolvedValue(response(2, 2, [item(2), item(1)]))
    await mountAs('Adjuster')
    await tick()
    expect(wrapper.text()).toContain('Новых уведомлений: 2')
    await wrapper.find('[data-test="notification-open"]').trigger('click')
    expect(push).toHaveBeenCalledWith('/mobile/notifications')
    expect(notificationsApi.read).not.toHaveBeenCalled()
  })

  it('размонтирование останавливает опрос и звук', async () => {
    await mountAs('Adjuster')
    wrapper.unmount()
    wrapper = null
    await tick()
    expect(notificationsApi.poll).toHaveBeenCalledTimes(1)
    expect(sound.dispose).toHaveBeenCalled()
  })
})
