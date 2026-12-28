// @vitest-environment jsdom
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus from 'element-plus'

vi.mock('@/router', () => ({ default: { push: vi.fn() } }))
vi.mock('vue-router', () => ({ useRoute: () => ({ query: {} }), onBeforeRouteUpdate: vi.fn() }))
vi.mock('@/api/imm', () => ({ immApi: { getList: vi.fn().mockResolvedValue({ data: [] }) } }))
vi.mock('@/api/downtime', () => ({
  downtimeApi: {
    getReasons: vi.fn().mockResolvedValue({ data: [] }),
    getEvents: vi.fn().mockResolvedValue({
      data: [{ id: 'e1', immName: 'ТПА-1', startTime: '2026-01-01T08:00:00Z', reasonName: 'Нет сырья' }]
    })
  }
}))
vi.mock('@/api/unplannedRuns', () => ({
  unplannedRunsApi: {
    getList: vi.fn().mockResolvedValue({
      data: [{ id: 'r1', immName: 'ТПА-1', startTime: '2026-01-01T08:00:00Z', cycleCount: 3 }]
    })
  }
}))

import DowntimeLogView from '../downtimes/DowntimeLogView.vue'
import UnplannedRunLogView from '../unplanned/UnplannedRunLogView.vue'
import { downtimeApi } from '@/api/downtime'
import { useAuthStore } from '@/stores/auth'

globalThis.ResizeObserver ??= class { observe() {} unobserve() {} disconnect() {} }

async function mountAs(view, role) {
  const auth = useAuthStore()
  auth.isAuthenticated = true
  auth.user = { role, fullName: 'Тест' }
  const wrapper = mount(view, { global: { plugins: [ElementPlus] } })
  await flushPromises()
  return wrapper
}

describe('журналы: наблюдатель только читает (BL-43)', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    setActivePinia(createPinia())
  })

  it.each([
    ['простоев', DowntimeLogView, 'Изменить причину'],
    ['работы без задания', UnplannedRunLogView, 'Назначить']
  ])('журнал %s: строки видны, кнопка правки — только руководителю', async (_, view, action) => {
    const observer = await mountAs(view, 'Observer')
    expect(observer.text()).toContain('ТПА-1')
    expect(observer.text()).not.toContain(action)
    observer.unmount()

    const manager = await mountAs(view, 'Manager')
    expect(manager.text()).toContain(action)
    manager.unmount()
  })

  it('не запрашивает у наблюдателя закрытый список причин', async () => {
    const observer = await mountAs(DowntimeLogView, 'Observer')
    expect(downtimeApi.getReasons).not.toHaveBeenCalled()
    observer.unmount()

    const manager = await mountAs(DowntimeLogView, 'Manager')
    expect(downtimeApi.getReasons).toHaveBeenCalledOnce()
    manager.unmount()
  })
})
