// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import { formatRunStatus } from '../unplannedRunFormat'
import UnplannedRunLogView from '../UnplannedRunLogView.vue'
import { unplannedRunsApi } from '@/api/unplannedRuns'

const router = vi.hoisted(() => ({ query: {}, onUpdate: null }))
vi.mock('vue-router', () => ({
  useRoute: () => ({ query: router.query }),
  onBeforeRouteUpdate: (guard) => { router.onUpdate = guard }
}))
vi.mock('@/api/unplannedRuns', () => ({ unplannedRunsApi: { getList: vi.fn(() => Promise.resolve({ data: [] })) } }))
vi.mock('@/api/imm', () => ({ immApi: { getList: vi.fn(() => Promise.resolve({ data: [] })) } }))
vi.mock('@/composables/usePermissions', () => ({ usePermissions: () => ({ canAccess: () => false }) }))

describe('formatRunStatus', () => {
  it('показывает «Назначено» при наличии задания', () => {
    expect(formatRunStatus({ assignedTaskId: 'x', assignedTaskLabel: 'ПФ · план 50' }))
      .toBe('Назначено: ПФ · план 50')
  })
  it('показывает «Не назначено» без задания', () => {
    expect(formatRunStatus({ assignedTaskId: null })).toBe('Не назначено')
  })
})

describe('UnplannedRunLogView — период и ТПА из адреса', () => {
  let wrapper
  // Границы суток в поясе браузера
  const from = (day) => new Date(2026, 11, day, 0, 0, 0, 0).toISOString()
  const to = (day) => new Date(2026, 11, day, 23, 59, 59, 999).toISOString()

  beforeEach(() => {
    vi.clearAllMocks()
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date(2026, 11, 27, 12, 0))
  })

  afterEach(() => {
    wrapper.unmount()
    vi.useRealTimers()
  })

  const open = async (query) => {
    router.query = query
    wrapper = mount(UnplannedRunLogView, { global: { plugins: [ElementPlus], stubs: { 'el-date-picker': true } } })
    await flushPromises()
  }

  it('берёт период и ТПА из адреса', async () => {
    await open({ dateFrom: '2026-12-20', dateTo: '2026-12-20', immId: 'i1' })

    expect(unplannedRunsApi.getList).toHaveBeenCalledOnce()
    expect(unplannedRunsApi.getList).toHaveBeenCalledWith({ from: from(20), to: to(20), immId: 'i1' })
  })

  it('без параметров — сегодня, все ТПА', async () => {
    await open({})

    expect(unplannedRunsApi.getList).toHaveBeenCalledWith({ from: from(27), to: to(27) })
  })

  it('смена адреса на открытой странице перечитывает журнал', async () => {
    await open({})

    router.onUpdate({ query: { dateFrom: '2026-12-21', dateTo: '2026-12-22', immId: 'i2' } })
    await flushPromises()

    expect(unplannedRunsApi.getList).toHaveBeenLastCalledWith({ from: from(21), to: to(22), immId: 'i2' })
  })

  it('поздний ответ прежнего адреса не заменяет новый', async () => {
    let resolveOld
    unplannedRunsApi.getList.mockImplementationOnce(() => new Promise((resolve) => { resolveOld = resolve }))
    await open({})
    unplannedRunsApi.getList.mockResolvedValueOnce({ data: [{ id: 'new', immName: 'ТПА-новый', startTime: from(21) }] })

    router.onUpdate({ query: { dateFrom: '2026-12-21', dateTo: '2026-12-21' } })
    await flushPromises()
    resolveOld({ data: [{ id: 'old', immName: 'ТПА-старый', startTime: from(27) }] })
    await flushPromises()

    expect(wrapper.text()).toContain('ТПА-новый')
    expect(wrapper.text()).not.toContain('ТПА-старый')
  })
})
