// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus, { ElMessage } from 'element-plus'
import { createPinia, setActivePinia } from 'pinia'

vi.mock('@/api/imm', () => ({
  immApi: {
    getList: vi.fn(() => Promise.resolve({ data: [] })),
    create: vi.fn(() => Promise.resolve({ data: {} })),
    update: vi.fn(() => Promise.resolve({ data: {} })),
    getQr: vi.fn()
  }
}))
vi.mock('@/api/templates', () => ({
  templatesApi: { getList: vi.fn(() => Promise.resolve({ data: [{ id: 't1', name: 'T', manufacturer: 'M', model: 'X' }] })) }
}))

import ImmDictionary from '../ImmDictionary.vue'
import { immApi } from '@/api/imm'

async function openCreate() {
  const w = mount(ImmDictionary, { global: { plugins: [ElementPlus], stubs: { Plus: true } }, attachTo: document.body })
  await flushPromises()
  w.vm.showCreateModal()
  await flushPromises()
  return w
}

describe('ImmDictionary: создание с явным ID', () => {
  beforeEach(() => { setActivePinia(createPinia()); vi.clearAllMocks(); document.body.innerHTML = '' })

  it('пустой ID — поле id не отправляется', async () => {
    const w = await openCreate()
    Object.assign(w.vm.form, { name: 'ТПА-1', templateId: 't1', id: '' })
    await w.vm.saveImm()
    await flushPromises()
    expect(immApi.create.mock.calls[0][0]).not.toHaveProperty('id')
  })

  it('GUID отправляется без изменений', async () => {
    const w = await openCreate()
    const id = '3fa85f64-5717-4562-b3fc-2c963f66afa6'
    Object.assign(w.vm.form, { name: 'ТПА-1', templateId: 't1', id })
    await w.vm.saveImm()
    await flushPromises()
    expect(immApi.create.mock.calls[0][0].id).toBe(id)
  })

  it.each([
    [409, 'immIdConflict', 'ТПА с таким ID уже существует'],
    [409, 'inventoryNumberConflict', 'Инвентарный номер уже занят'],
    [400, undefined, 'Неверный ID ТПА']
  ])('ошибка %s/%s — своё сообщение', async (status, code, text) => {
    const spy = vi.spyOn(ElMessage, 'error')
    immApi.create.mockRejectedValueOnce({ response: { status, data: { code } } })
    const w = await openCreate()
    Object.assign(w.vm.form, { name: 'ТПА-1', templateId: 't1' })
    await w.vm.saveImm()
    await flushPromises()
    expect(spy.mock.calls.at(-1)[0]).toContain(text)
  })

  it('400 с message при редактировании — показывает message сервера', async () => {
    const spy = vi.spyOn(ElMessage, 'error')
    immApi.update.mockRejectedValueOnce({ response: { status: 400, data: { message: 'Нельзя перевести ТПА в архив: есть задания' } } })
    const w = await openCreate()
    w.vm.editImm({ id: 'x', name: 'A', templateId: 't1', isActive: false })
    await flushPromises()
    await w.vm.saveImm()
    await flushPromises()
    const msg = spy.mock.calls.at(-1)[0]
    expect(msg).toContain('Нельзя перевести ТПА в архив')
    expect(msg).not.toContain('Неверный ID ТПА')
  })

  it('при создании поле ID есть, при редактировании — нет', async () => {
    const w = await openCreate()
    expect(document.querySelector('[data-test="imm-id-input"]')).not.toBeNull()
    w.vm.editImm({ id: 'x', name: 'A', templateId: 't1', isActive: true })
    await flushPromises()
    expect(document.querySelector('[data-test="imm-id-input"]')).toBeNull()
  })
})
