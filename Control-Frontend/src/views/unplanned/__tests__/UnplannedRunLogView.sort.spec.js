// @vitest-environment jsdom
import { describe, it, expect, vi } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus from 'element-plus'

vi.mock('vue-router', () => ({ useRoute: () => ({ query: {} }), onBeforeRouteUpdate: vi.fn() }))
vi.mock('@/api/unplannedRuns', () => ({ unplannedRunsApi: { getList: vi.fn() } }))
vi.mock('@/api/imm', () => ({ immApi: { getList: vi.fn(() => Promise.resolve({ data: [] })) } }))
vi.mock('@/composables/usePermissions', () => ({ usePermissions: () => ({ canAccess: () => false }) }))

const { unplannedRunsApi } = await import('@/api/unplannedRuns')
const { default: UnplannedRunLogView } = await import('../UnplannedRunLogView.vue')

describe('UnplannedRunLogView: сортировка', () => {
  it.each([
    ['ТПА', ['b', 'c', 'a']],
    ['Начало', ['c', 'a', 'b']],
    ['Конец', ['a', 'c', 'b']],
    ['Циклов', ['b', 'c', 'a']],
    ['Статус', ['b', 'c', 'a']],
    ['Наладчик', ['b', 'c', 'a']]
  ])('клик по заголовку «%s»', async (header, ids) => {
    unplannedRunsApi.getList.mockResolvedValue({ data: [
      { id: 'a', immName: 'ТПА-10', startTime: '2026-12-21T02:00:00Z', endTime: '2026-12-21T02:30:00Z', cycleCount: 30, assignedTaskId: null, personnelName: 'Петров' },
      { id: 'b', immName: 'ТПА-2', startTime: '2026-12-21T03:00:00Z', endTime: null, cycleCount: 5, assignedTaskId: 't1', assignedTaskLabel: 'А', personnelName: null },
      { id: 'c', immName: 'ТПА-3', startTime: '2026-12-21T01:00:00Z', endTime: '2026-12-21T05:00:00Z', cycleCount: 12, assignedTaskId: 't2', assignedTaskLabel: 'Б', personnelName: 'Иванов' }
    ] })
    const w = mount(UnplannedRunLogView, {
      global: { plugins: [ElementPlus], stubs: { 'el-date-picker': true } }
    })
    await flushPromises()

    await w.findAll('th').find(th => th.text() === header).trigger('click')
    await flushPromises()

    expect(w.findComponent({ name: 'ElTable' }).vm.store.states.data.value.map(r => r.id)).toEqual(ids)
  })
})
