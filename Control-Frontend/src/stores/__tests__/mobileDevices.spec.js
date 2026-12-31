import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { setActivePinia, createPinia } from 'pinia'

vi.mock('@/api/mobileDevices', () => ({
  mobileDevicesApi: { getPendingCount: vi.fn() }
}))

import { mobileDevicesApi } from '@/api/mobileDevices'
import { useMobileDevicesStore, MOBILE_DEVICES_REFRESH_MS } from '../mobileDevices'

describe('mobileDevices store', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    vi.useFakeTimers()
    mobileDevicesApi.getPendingCount.mockResolvedValue({ data: { count: 3 } })
  })
  afterEach(() => vi.useRealTimers())

  it('load — кладёт count', async () => {
    const store = useMobileDevicesStore()
    expect(await store.load()).toBe(true)
    expect(store.pendingCount).toBe(3)
  })

  it('ошибка загрузки — остаётся прошлое число', async () => {
    const store = useMobileDevicesStore()
    await store.load()
    mobileDevicesApi.getPendingCount.mockRejectedValueOnce(new Error('net'))
    expect(await store.load()).toBe(false)
    expect(store.pendingCount).toBe(3)
  })

  it('start опрашивает раз в минуту, повторный start не дублирует, stop останавливает', async () => {
    const store = useMobileDevicesStore()
    expect(MOBILE_DEVICES_REFRESH_MS).toBe(60_000)
    store.start()
    store.start()
    expect(mobileDevicesApi.getPendingCount).toHaveBeenCalledTimes(1)
    await vi.advanceTimersByTimeAsync(MOBILE_DEVICES_REFRESH_MS)
    expect(mobileDevicesApi.getPendingCount).toHaveBeenCalledTimes(2)
    store.stop()
    await vi.advanceTimersByTimeAsync(MOBILE_DEVICES_REFRESH_MS)
    expect(mobileDevicesApi.getPendingCount).toHaveBeenCalledTimes(2)
  })
})
