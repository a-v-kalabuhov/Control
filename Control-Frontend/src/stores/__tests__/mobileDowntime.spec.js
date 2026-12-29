import { describe, it, expect, vi, beforeEach } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'

vi.mock('@/api/mobile', () => ({ mobileApi: { startDowntime: vi.fn(), stopDowntime: vi.fn() } }))
vi.mock('element-plus', () => ({
  ElMessage: { success: vi.fn(), error: vi.fn(), info: vi.fn(), warning: vi.fn() },
  ElMessageBox: { confirm: vi.fn() }
}))

import { ElMessage, ElMessageBox } from 'element-plus'
import { mobileApi } from '@/api/mobile'
import { useMobileStore } from '../mobile'

const fail = (status, data) => ({ response: { status, data } })
const autoStop = fail(409, { code: 'autoDowntimeStop', message: 'авто' })

describe('mobile store — простой', () => {
  let store
  beforeEach(() => {
    vi.resetAllMocks()
    setActivePinia(createPinia())
    store = useMobileStore()
    store.activeDowntime = { immId: 'a' }
  })

  it('авто-простой: спрашивает и завершает после подтверждения', async () => {
    mobileApi.stopDowntime.mockRejectedValueOnce(autoStop).mockResolvedValueOnce({ data: {} })
    ElMessageBox.confirm.mockResolvedValue('confirm')

    expect(await store.stopDowntime('a')).toEqual({ success: true })
    expect(ElMessageBox.confirm.mock.calls[0][0]).toBe(
      'Простой зарегистрирован автоматически. Ручное завершение не требуется. Всё равно завершить?')
    expect(mobileApi.stopDowntime.mock.calls[1][0]).toMatchObject({ immId: 'a', confirmAutoStop: true })
    expect(store.activeDowntime).toBeNull()
  })

  it('отказ: простой не завершается, ошибки нет', async () => {
    mobileApi.stopDowntime.mockRejectedValueOnce(autoStop)
    ElMessageBox.confirm.mockRejectedValue('cancel')

    expect(await store.stopDowntime('a')).toEqual({ success: false })
    expect(mobileApi.stopDowntime).toHaveBeenCalledTimes(1)
    expect(store.activeDowntime).toEqual({ immId: 'a' })
    expect(ElMessage.error).not.toHaveBeenCalled()
  })

  it('ручной простой завершается без вопроса', async () => {
    mobileApi.stopDowntime.mockResolvedValue({ data: {} })

    expect(await store.stopDowntime('a')).toEqual({ success: true })
    expect(ElMessageBox.confirm).not.toHaveBeenCalled()
  })

  it('простой уже закрылся сам (404) — не ошибка, кнопка не залипает', async () => {
    mobileApi.stopDowntime.mockRejectedValue(fail(404))

    expect(await store.stopDowntime('a')).toEqual({ success: true })
    expect(store.activeDowntime).toBeNull()
    expect(ElMessage.info).toHaveBeenCalledWith('Простой уже завершён')
  })

  it('начало при открытом авто-простое — сообщает, что причина записана', async () => {
    mobileApi.startDowntime.mockResolvedValue({ data: { isAuto: true } })

    expect(await store.startDowntime('a', 'r')).toEqual({ success: true })
    expect(ElMessage.success).toHaveBeenCalledWith('Простой уже зарегистрирован автоматически, причина записана')
  })

  it('начало при открытом ручном простое — показывает причину отказа', async () => {
    mobileApi.startDowntime.mockRejectedValue(fail(409, { code: 'downtimeAlreadyOpen', message: 'На этом ТПА уже идёт простой' }))

    expect(await store.startDowntime('a', 'r')).toEqual({ success: false })
    expect(ElMessage.error).toHaveBeenCalledWith('На этом ТПА уже идёт простой')
  })

  it('начало на архивном ТПА — показывает причину отказа', async () => {
    mobileApi.startDowntime.mockRejectedValue(fail(409, { code: 'immArchived', message: 'ТПА в архиве' }))

    expect(await store.startDowntime('a', 'r')).toEqual({ success: false })
    expect(ElMessage.error).toHaveBeenCalledWith('ТПА в архиве')
  })
})
