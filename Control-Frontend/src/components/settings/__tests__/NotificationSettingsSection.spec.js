// @vitest-environment jsdom
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus, { ElMessage } from 'element-plus'

vi.mock('@/api/settings', () => ({
  settingsApi: { getNotificationSettings: vi.fn(), updateNotificationSettings: vi.fn() }
}))

import { settingsApi } from '@/api/settings'
import NotificationSettingsSection from '../NotificationSettingsSection.vue'

async function mountSection() {
  const wrapper = mount(NotificationSettingsSection, { global: { plugins: [ElementPlus] } })
  await flushPromises()
  return wrapper
}

const input = (wrapper, name) => wrapper.find(`[data-test="${name}"] input`)
const save = async wrapper => {
  await wrapper.find('[data-test="notification-save"]').trigger('click')
  await flushPromises()
}

describe('NotificationSettingsSection', () => {
  beforeEach(() => {
    vi.resetAllMocks()
    settingsApi.getNotificationSettings.mockResolvedValue({
      data: { retentionDays: 90, setupOutputThresholdMinutes: 30, updatedAt: null }
    })
    settingsApi.updateNotificationSettings.mockResolvedValue({ data: {} })
  })

  it('загружает и сохраняет значения', async () => {
    const wrapper = await mountSection()
    expect(input(wrapper, 'retention-days').element.value).toBe('90')
    expect(input(wrapper, 'setup-output-threshold').element.value).toBe('30')

    await input(wrapper, 'retention-days').setValue('30')
    await input(wrapper, 'setup-output-threshold').setValue('45')
    await save(wrapper)

    expect(settingsApi.updateNotificationSettings).toHaveBeenCalledWith(
      { retentionDays: 30, setupOutputThresholdMinutes: 45 })
  })

  it('очищенные поля получают значения по умолчанию, а не минимум', async () => {
    settingsApi.getNotificationSettings.mockResolvedValue({
      data: { retentionDays: 180, setupOutputThresholdMinutes: 60, updatedAt: null }
    })
    const wrapper = await mountSection()

    await input(wrapper, 'retention-days').setValue('')
    await input(wrapper, 'setup-output-threshold').setValue('')
    await save(wrapper)

    expect(settingsApi.updateNotificationSettings).toHaveBeenCalledWith(
      { retentionDays: 90, setupOutputThresholdMinutes: 30 })
  })

  it('принимает только целые значения', async () => {
    const wrapper = await mountSection()

    await input(wrapper, 'retention-days').setValue('30.4')
    await input(wrapper, 'setup-output-threshold').setValue('45.4')
    await save(wrapper)

    expect(settingsApi.updateNotificationSettings).toHaveBeenCalledWith(
      { retentionDays: 30, setupOutputThresholdMinutes: 45 })
  })

  it('при ошибке 400 показывает текст сервера', async () => {
    const error = vi.spyOn(ElMessage, 'error')
    settingsApi.updateNotificationSettings.mockRejectedValue(
      { response: { status: 400, data: { message: 'Срок хранения уведомлений должен быть от 1 до 365 дней' } } })
    const wrapper = await mountSection()

    await save(wrapper)

    expect(error).toHaveBeenCalledWith('Срок хранения уведомлений должен быть от 1 до 365 дней')
  })

  it('не даёт сохранить, если настройки не загрузились', async () => {
    settingsApi.getNotificationSettings.mockRejectedValue(new Error('x'))
    const wrapper = await mountSection()

    expect(wrapper.find('[data-test="notification-save"]').attributes('disabled')).toBeDefined()
  })
})
