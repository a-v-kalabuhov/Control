// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus, { ElMessage } from 'element-plus'
import CompleteSetupDialog from '../CompleteSetupDialog.vue'

vi.mock('@/api/mobile', () => ({
  mobileApi: {
    getSetupSummary: vi.fn(),
    completeSetup: vi.fn()
  }
}))

import { mobileApi } from '@/api/mobile'

const summary = (cycles, parts) => ({ data: { cycles, parts, goodQuantity: parts, editable: true } })

let wrapper

async function openDialog() {
  wrapper = mount(CompleteSetupDialog, {
    props: { modelValue: false, task: { id: 't1' } },
    global: { plugins: [ElementPlus] }
  })
  await wrapper.setProps({ modelValue: true })
  await flushPromises()
  return wrapper
}

const goodInput = () => wrapper.findComponent({ name: 'ElInputNumber' })
const submitButton = () => wrapper.findAll('button').find(b => b.text().trim() === 'Завершить')

async function setTime(value) {
  wrapper.findComponent({ name: 'ElDatePicker' }).vm.$emit('update:modelValue', value)
  await flushPromises()
}

async function typeGood(value) {
  await goodInput().find('input').setValue(value)
  await goodInput().find('input').trigger('change')
}

async function submit() {
  await submitButton().trigger('click')
  await flushPromises()
}

describe('CompleteSetupDialog', () => {
  beforeEach(() => {
    vi.resetAllMocks()
    mobileApi.getSetupSummary.mockResolvedValue(summary(5, 20))
    mobileApi.completeSetup.mockResolvedValue({ data: {} })
  })

  afterEach(() => {
    wrapper.unmount()
    vi.restoreAllMocks()
  })

  it('показывает циклы и детали, по умолчанию все годные', async () => {
    await openDialog()

    expect(wrapper.text()).toContain('В наладке: 5 циклов, 20 деталей')
    expect(goodInput().props('modelValue')).toBe(20)
    expect(wrapper.text()).toContain('Брак: 0')

    await typeGood(11)
    expect(wrapper.text()).toContain('Брак: 9')
  })

  it('без правок не отправляет ни completedAt, ни goodQuantity', async () => {
    await openDialog()
    await submit()

    expect(mobileApi.completeSetup).toHaveBeenCalledWith('t1', {})
    expect(wrapper.emitted('done')).toHaveLength(1)
    expect(wrapper.emitted('update:modelValue').at(-1)).toEqual([false])
  })

  it('изменённое число годных отправляется', async () => {
    await openDialog()
    await typeGood(11)
    await submit()

    expect(mobileApi.completeSetup).toHaveBeenCalledWith('t1', { goodQuantity: 11 })
  })

  it('смена времени перезапрашивает сводку и сбрасывает годных', async () => {
    await openDialog()
    await typeGood(11)
    mobileApi.getSetupSummary.mockResolvedValueOnce(summary(3, 12))
    const time = new Date(Date.now() - 3600_000)

    await setTime(time)

    expect(mobileApi.getSetupSummary).toHaveBeenLastCalledWith('t1', time.toISOString())
    expect(goodInput().props('modelValue')).toBe(12)

    await submit()
    expect(mobileApi.completeSetup).toHaveBeenCalledWith('t1', { completedAt: time.toISOString() })
  })

  it('время в будущем заменяется на «сейчас» с сообщением', async () => {
    await openDialog()

    await setTime(new Date(Date.now() + 3600_000))
    expect(wrapper.text()).toContain('Это время ещё не наступило')
    await submit()

    expect(mobileApi.completeSetup).toHaveBeenCalledWith('t1', {})
  })

  it('стёртое поле времени не меняет время и не перезапрашивает сводку', async () => {
    await openDialog()

    await setTime(null)
    await submit()

    expect(mobileApi.getSetupSummary).toHaveBeenCalledTimes(1)
    expect(mobileApi.completeSetup).toHaveBeenCalledWith('t1', {})
  })

  it('опоздавший ответ на прежнее время не затирает новый', async () => {
    await openDialog()
    let resolveSlow
    mobileApi.getSetupSummary
      .mockReturnValueOnce(new Promise(resolve => { resolveSlow = resolve }))
      .mockResolvedValueOnce(summary(2, 8))

    await setTime(new Date(Date.now() - 7200_000))
    expect(submitButton().attributes('disabled')).toBeDefined()
    await setTime(new Date(Date.now() - 3600_000))
    resolveSlow(summary(1, 4))
    await flushPromises()

    expect(wrapper.text()).toContain('8 деталей')
    expect(goodInput().props('modelValue')).toBe(8)
  })

  it('без циклов показывает только время', async () => {
    mobileApi.getSetupSummary.mockResolvedValue(summary(0, 0))
    await openDialog()

    expect(wrapper.findComponent({ name: 'ElDatePicker' }).exists()).toBe(true)
    expect(wrapper.text()).not.toContain('Годных деталей')
    expect(wrapper.text()).not.toContain('В наладке')

    await submit()
    expect(mobileApi.completeSetup).toHaveBeenCalledWith('t1', {})
  })

  it('ошибка сервера показывается, диалог остаётся открытым', async () => {
    mobileApi.completeSetup.mockRejectedValue({ response: { data: { message: 'Задание не в статусе «Наладка»' } } })
    const error = vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
    await openDialog()

    await submit()

    expect(error).toHaveBeenCalledWith('Задание не в статусе «Наладка»')
    expect(wrapper.emitted('done')).toBeUndefined()
    expect(wrapper.emitted('update:modelValue')).toBeUndefined()
  })

  it('без сводки отправка заблокирована', async () => {
    mobileApi.getSetupSummary.mockRejectedValue(new Error('network'))
    vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
    await openDialog()

    expect(submitButton().attributes('disabled')).toBeDefined()
    await submit()
    expect(mobileApi.completeSetup).not.toHaveBeenCalled()
  })

  it('после ошибки сервера сообщает о ней списку', async () => {
    mobileApi.completeSetup.mockRejectedValue(new Error('network'))
    vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
    await openDialog()

    await submit()

    expect(wrapper.emitted('failed')).toEqual([['t1']])
  })

  it('отмена во время отправки: запоздавший ответ не закрывает диалог следующего задания', async () => {
    let resolveFirst
    mobileApi.completeSetup.mockReturnValueOnce(new Promise(resolve => { resolveFirst = resolve }))
    await openDialog()
    await submit()

    await wrapper.setProps({ modelValue: false })
    await wrapper.setProps({ task: { id: 't2' } })
    await wrapper.setProps({ modelValue: true })
    await flushPromises()
    expect(submitButton().classes()).not.toContain('is-loading')

    resolveFirst({ data: {} })
    await flushPromises()

    expect(wrapper.emitted('update:modelValue')).toBeUndefined()
    expect(wrapper.emitted('done')).toEqual([['t1']])
  })

  it('двойное нажатие отправляет один запрос', async () => {
    mobileApi.completeSetup.mockReturnValue(new Promise(() => {}))
    await openDialog()

    submitButton().element.click()
    submitButton().element.click()
    await flushPromises()

    expect(mobileApi.completeSetup).toHaveBeenCalledTimes(1)
  })
})
