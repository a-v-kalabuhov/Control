// @vitest-environment jsdom
import { describe, it, expect, vi } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus from 'element-plus'

vi.mock('@/api/downtime', () => ({ downtimeApi: { getReasons: vi.fn() } }))

const { downtimeApi } = await import('@/api/downtime')
const { default: DowntimeDictionary } = await import('../DowntimeDictionary.vue')

describe('DowntimeDictionary', () => {
  it.each([
    ['Наименование', ['b', 'c', 'a']],
    ['Тип', ['b', 'a', 'c']],
    ['Статус', ['b', 'c', 'a']]
  ])('клик по заголовку «%s» сортирует причины', async (header, ids) => {
    downtimeApi.getReasons.mockResolvedValue({ data: [
      { id: 'a', name: 'Ремонт', type: 'Planned', isActive: false },
      { id: 'b', name: 'Авария', type: 'Emergency', isActive: true },
      { id: 'c', name: 'Наладка', type: 'Planned', isActive: true }
    ] })
    const w = mount(DowntimeDictionary, { global: { plugins: [ElementPlus], stubs: { Plus: true } } })
    await flushPromises()

    await w.findAll('th').find(th => th.text() === header).trigger('click')
    await flushPromises()

    expect(w.findComponent({ name: 'ElTable' }).vm.store.states.data.value.map(r => r.id)).toEqual(ids)
  })
})
