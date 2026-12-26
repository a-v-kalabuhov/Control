// @vitest-environment jsdom
import { describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'

vi.mock('vue-router', async (importOriginal) => ({
  ...(await importOriginal()),
  useRoute: () => ({ path: '/shift-lead', meta: {} }),
  useRouter: () => ({ push: vi.fn() })
}))
vi.mock('@/api/licensing', () => ({ licensingApi: { getWarning: vi.fn() } }))

import ShiftLeadLayout from '../ShiftLeadLayout.vue'
import { useAuthStore } from '@/stores/auth'
import { licensingApi } from '@/api/licensing'

describe('ShiftLeadLayout', () => {
  it('не рендерит и не опрашивает предупреждение о лицензии', async () => {
    vi.useFakeTimers()
    setActivePinia(createPinia())
    const auth = useAuthStore()
    auth.isAuthenticated = true
    auth.user = { role: 'ShiftLead', fullName: 'Т' }
    const w = mount(ShiftLeadLayout, { global: { stubs: { 'router-view': true, 'router-link': { props: ['to'], template: '<a :href="to"><slot /></a>' }, 'el-button': true } } })
    await flushPromises()
    await vi.advanceTimersByTimeAsync(120_000)
    expect(licensingApi.getWarning).not.toHaveBeenCalled()
    expect(w.find('[data-test="license-warning"]').exists()).toBe(false)
    w.unmount()
    vi.useRealTimers()
  })
})
