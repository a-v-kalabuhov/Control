// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus, { ElMessage, ElMessageBox } from 'element-plus'
import SetupGoodBlock from '../SetupGoodBlock.vue'

vi.mock('@/api/mobile', () => ({
  mobileApi: {
    getSetupSummary: vi.fn(),
    setSetupGood: vi.fn()
  }
}))

import { mobileApi } from '@/api/mobile'

const summary = (patch) => ({ data: { cycles: 5, parts: 20, goodQuantity: 11, editable: true, ...patch } })

let wrapper

let onChanged

async function mountBlock() {
  onChanged = vi.fn()
  wrapper = mount(SetupGoodBlock, {
    props: { task: { id: 't1' }, onChanged },
    global: { plugins: [ElementPlus] }
  })
  await flushPromises()
  return wrapper
}

const editButton = () => wrapper.findAll('button').find(b => b.text().includes('Изменить'))

describe('SetupGoodBlock', () => {
  beforeEach(() => {
    vi.resetAllMocks()
    mobileApi.getSetupSummary.mockResolvedValue(summary())
    mobileApi.setSetupGood.mockResolvedValue({ data: {} })
  })

  afterEach(() => {
    wrapper.unmount()
    vi.restoreAllMocks()
  })

  it('показывает «Наладка: годных 11 из 20» и кнопку «Изменить»', async () => {
    vi.spyOn(ElMessageBox, 'prompt').mockResolvedValue({ value: '15' })
    await mountBlock()
    expect(wrapper.text()).toContain('Наладка: годных 11 из 20')
    mobileApi.getSetupSummary.mockResolvedValue(summary({ goodQuantity: 15 }))

    await editButton().trigger('click')
    await flushPromises()

    expect(mobileApi.setSetupGood).toHaveBeenCalledWith('t1', 15)
    expect(onChanged).toHaveBeenCalledTimes(1)
    expect(wrapper.text()).toContain('Наладка: годных 15 из 20')
  })

  it('не принимает пустое и лишнее число', async () => {
    const prompt = vi.spyOn(ElMessageBox, 'prompt').mockRejectedValue('cancel')
    await mountBlock()

    await editButton().trigger('click')
    await flushPromises()

    const { inputValidator } = prompt.mock.calls[0][2]
    expect(inputValidator('20')).toBe(true)
    expect(inputValidator('0')).toBe(true)
    expect(inputValidator('21')).not.toBe(true)
    expect(inputValidator('')).not.toBe(true)
    expect(mobileApi.setSetupGood).not.toHaveBeenCalled()
  })

  it('после 409 показывает ошибку и перечитывает сводку', async () => {
    vi.spyOn(ElMessageBox, 'prompt').mockResolvedValue({ value: '15' })
    const error = vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
    mobileApi.setSetupGood.mockRejectedValue({ response: { status: 409, data: { message: 'Смена уже закрыта' } } })
    await mountBlock()
    mobileApi.getSetupSummary.mockResolvedValue(summary({ editable: false }))

    await editButton().trigger('click')
    await flushPromises()

    expect(error).toHaveBeenCalledWith('Смена уже закрыта')
    expect(onChanged).not.toHaveBeenCalled()
    expect(editButton()).toBeUndefined()
  })

  it('при editable=false — без кнопки, с причиной', async () => {
    mobileApi.getSetupSummary.mockResolvedValue(summary({ editable: false }))
    await mountBlock()

    expect(wrapper.text()).toContain('Изменить нельзя: смена с наладкой уже закрыта')
    expect(editButton()).toBeUndefined()
  })

  it('карточку закрыли во время сохранения — о правке всё равно сообщает', async () => {
    vi.spyOn(ElMessageBox, 'prompt').mockResolvedValue({ value: '15' })
    let resolveSave
    mobileApi.setSetupGood.mockReturnValue(new Promise(resolve => { resolveSave = resolve }))
    await mountBlock()
    await editButton().trigger('click')
    await flushPromises()

    wrapper.unmount()
    resolveSave({ data: {} })
    await flushPromises()

    expect(onChanged).toHaveBeenCalledTimes(1)
  })

  it('сводка не загрузилась — сообщение и повтор', async () => {
    mobileApi.getSetupSummary.mockRejectedValueOnce(new Error('network'))
    await mountBlock()
    expect(wrapper.text()).toContain('Не удалось загрузить данные наладки')

    await wrapper.findAll('button').find(b => b.text().includes('Повторить')).trigger('click')
    await flushPromises()

    expect(wrapper.text()).toContain('Наладка: годных 11 из 20')
  })

  it('при parts=0 не показывается', async () => {
    mobileApi.getSetupSummary.mockResolvedValue(summary({ cycles: 0, parts: 0, goodQuantity: 0, editable: false }))
    await mountBlock()

    expect(wrapper.text()).toBe('')
  })
})
