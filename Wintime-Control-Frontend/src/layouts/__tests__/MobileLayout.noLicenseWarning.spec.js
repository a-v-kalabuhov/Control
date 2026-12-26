// @vitest-environment jsdom
import { describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'

vi.mock('vue-router', async (importOriginal) => ({
  ...(await importOriginal()),
  useRoute: () => ({ path: '/mobile', meta: {} }),
  useRouter: () => ({ push: vi.fn() })
}))
vi.mock('@/api/licensing', () => ({ licensingApi: { getWarning: vi.fn() } }))

import MobileLayout from '../MobileLayout.vue'
import { useAuthStore } from '@/stores/auth'
import { licensingApi } from '@/api/licensing'

describe('MobileLayout', () => {
  it('не рендерит и не опрашивает предупреждение о лицензии', async () => {
    vi.useFakeTimers()
    setActivePinia(createPinia())
    const auth = useAuthStore()
    auth.isAuthenticated = true
    auth.user = { role: 'Adjuster', fullName: 'Т' }
    const w = mount(MobileLayout, { global: { stubs: { 'router-view': true, 'router-link': true, 'el-button': true, 'el-icon': true, 'el-tooltip': true, Document: true, Scan: true, Timer: true } } })
    await flushPromises()
    await vi.advanceTimersByTimeAsync(120_000)
    expect(licensingApi.getWarning).not.toHaveBeenCalled()
    expect(w.find('[data-test="license-warning"]').exists()).toBe(false)
    w.unmount()
    vi.useRealTimers()
  })
})
