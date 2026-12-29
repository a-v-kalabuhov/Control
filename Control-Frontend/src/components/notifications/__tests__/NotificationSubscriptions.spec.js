// @vitest-environment jsdom
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus from 'element-plus'

vi.mock('@/api/notifications', () => ({
  notificationsApi: { getSubscriptions: vi.fn(), setSubscription: vi.fn() }
}))

import { notificationsApi } from '@/api/notifications'
import NotificationSubscriptions from '../NotificationSubscriptions.vue'

const subscriptions = [
  { type: 'Downtime', isEnabled: false },
  { type: 'ConnectionLost', isEnabled: true },
  { type: 'SetupOutput', isEnabled: true },
  { type: 'UnplannedRun', isEnabled: true }
]

async function mountPanel() {
  const wrapper = mount(NotificationSubscriptions, { global: { plugins: [ElementPlus] } })
  await flushPromises()
  return wrapper
}

const box = (wrapper, type) => wrapper.find(`[data-test="subscription-${type}"] input`)

describe('NotificationSubscriptions', () => {
  beforeEach(() => {
    vi.resetAllMocks()
    notificationsApi.getSubscriptions.mockResolvedValue({ data: subscriptions.map(s => ({ ...s })) })
    notificationsApi.setSubscription.mockResolvedValue({})
  })

  it('показывает четыре галочки из ответа и пояснение', async () => {
    const wrapper = await mountPanel()

    expect(wrapper.findAll('input[type="checkbox"]')).toHaveLength(4)
    expect(box(wrapper, 'Downtime').element.checked).toBe(false)
    expect(box(wrapper, 'ConnectionLost').element.checked).toBe(true)
    expect(wrapper.text()).toContain('Уведомления о случаях, начавшихся раньше включения, не приходят')
  })

  it('клик сохраняет сразу', async () => {
    const wrapper = await mountPanel()

    await box(wrapper, 'Downtime').setValue(true)
    await flushPromises()

    expect(notificationsApi.setSubscription).toHaveBeenCalledWith('Downtime', true)
    expect(box(wrapper, 'Downtime').element.checked).toBe(true)
  })

  it('при ошибке галочка возвращается', async () => {
    notificationsApi.setSubscription.mockRejectedValue(new Error('x'))
    const wrapper = await mountPanel()

    await box(wrapper, 'Downtime').setValue(true)
    await flushPromises()

    expect(box(wrapper, 'Downtime').element.checked).toBe(false)
  })
})
