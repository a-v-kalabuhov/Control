// @vitest-environment jsdom
import { describe, it, expect, vi } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus from 'element-plus'

vi.mock('@/api/imm', () => ({ immApi: { getList: vi.fn() } }))
vi.mock('@/api/templates', () => ({ templatesApi: { getList: vi.fn(() => Promise.resolve({ data: [] })) } }))

const { immApi } = await import('@/api/imm')
const { default: ImmDictionary } = await import('../ImmDictionary.vue')

describe('ImmDictionary: сортировка', () => {
  it.each([
    ['Наименование', ['b', 'c', 'a']],
    ['Инвентарный номер', ['c', 'a', 'b']],
    ['Производитель', ['b', 'c', 'a']],
    ['Модель', ['a', 'b', 'c']],
    ['Статус', ['a', 'c', 'b']],
    ['Введён в эксплуатацию', ['b', 'c', 'a']],
    ['Создан', ['c', 'a', 'b']]
  ])('клик по заголовку «%s»', async (header, ids) => {
    immApi.getList.mockResolvedValue({ data: [
      { id: 'a', name: 'ТПА-10', inventoryNumber: 'INV-2', manufacturer: 'Haitian', model: 'A1', isActive: true, commissioningDate: '2026-05-01', createdAt: '2026-02-01T00:00:00Z' },
      { id: 'b', name: 'ТПА-2', inventoryNumber: 'INV-3', manufacturer: 'Borche', model: 'B1', isActive: false, commissioningDate: null, createdAt: '2026-03-01T00:00:00Z' },
      { id: 'c', name: 'ТПА-3', inventoryNumber: 'INV-1', manufacturer: 'Engel', model: 'C1', isActive: true, commissioningDate: '2026-01-01', createdAt: '2026-01-01T00:00:00Z' }
    ] })
    const w = mount(ImmDictionary, { global: { plugins: [ElementPlus], stubs: { Plus: true } } })
    await flushPromises()

    await w.findAll('th').find(th => th.text() === header).trigger('click')
    await flushPromises()

    expect(w.findComponent({ name: 'ElTable' }).vm.store.states.data.value.map(i => i.id)).toEqual(ids)
  })
})
