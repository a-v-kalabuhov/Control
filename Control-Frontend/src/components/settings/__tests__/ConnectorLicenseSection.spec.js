// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus from 'element-plus'

vi.mock('@/api/licensing', () => ({
  licensingApi: { get: vi.fn(), preview: vi.fn(), confirm: vi.fn() }
}))
import { licensingApi } from '@/api/licensing'
import ConnectorLicenseSection from '../ConnectorLicenseSection.vue'

const claims = {
  kid: 'k', jti: 'lic-1', customerName: 'ООО Тест', expiresOn: '2026-12-31', timeZone: 'Europe/Moscow',
  expiresAtUtc: '2026-12-31T21:00:00Z', issuedAtUtc: '2026-12-01T00:00:00Z',
  licensedImmIds: ['a1'], maxImms: 1
}
const state = (o = {}) => ({
  installationId: '11111111-1111-1111-1111-111111111111', state: 'Valid', reason: null, claims,
  configuredImmCount: 2, unlicensedImms: [{ id: 'b2', name: 'ТПА-02' }], unlicensedImmCount: 1,
  inactiveLicensedImmIds: [], expiringSoon: false, daysRemaining: 40, uploadedAtUtc: null, ...o
})
const preview = (o = {}) => ({
  status: 'Valid', reason: null, claims: { ...claims, jti: 'lic-2' }, expiringSoon: true, daysRemaining: 3,
  diff: { oldJti: 'lic-1', newJti: 'lic-2', oldCustomerName: 'ООО Тест', newCustomerName: 'ООО Тест',
    oldExpiresOn: '2026-12-31', newExpiresOn: '2027-12-31', oldTimeZone: 'Europe/Moscow', newTimeZone: 'Europe/Moscow',
    addedImms: [{ id: 'c3', name: '' }], removedImms: [{ id: 'a1', name: 'ТПА-01' }], shortensTerm: false, reducesImms: true },
  candidateTokenSha256: 'cand', baseTokenSha256: 'base', configuredImmCount: 2,
  unlicensedImms: [], unlicensedImmCount: 0, inactiveLicensedImmIds: ['c3'], ...o
})

async function mountWithPreview(p = preview()) {
  licensingApi.get.mockResolvedValue({ data: state() })
  licensingApi.preview.mockResolvedValue({ data: p })
  const w = mount(ConnectorLicenseSection, { global: { plugins: [ElementPlus] } })
  await flushPromises()
  await w.vm.onFileSelected(new File(['jwt'], 'l.jwt'))
  await flushPromises()
  return w
}

describe('ConnectorLicenseSection', () => {
  beforeEach(() => vi.clearAllMocks())

  it('показывает InstallationId, список ID, число лицензированных и настроенных, ТПА вне списка', async () => {
    licensingApi.get.mockResolvedValue({ data: state() })
    const w = mount(ConnectorLicenseSection, { global: { plugins: [ElementPlus] } })
    await flushPromises()
    const t = w.text()
    expect(t).toContain('11111111-1111-1111-1111-111111111111')
    expect(t).toContain('a1')
    expect(t).toContain('ТПА-02')
    expect(w.find('[data-test="licensed-count"]').text()).toContain('1')
    expect(w.find('[data-test="configured-count"]').text()).toContain('2')
  })

  it('дата — в зоне лицензии, exp — отдельно; при expiringSoon пометка без счётчика дней', async () => {
    licensingApi.get.mockResolvedValue({ data: state({ expiringSoon: true, daysRemaining: 5 }) })
    const w = mount(ConnectorLicenseSection, { global: { plugins: [ElementPlus] } })
    await flushPromises()
    expect(w.find('[data-test="expires-on"]').text()).toContain('31.12.2026')
    expect(w.find('[data-test="expires-on"]').text()).toContain('Europe/Moscow')
    expect(w.find('[data-test="expiring-soon-mark"]').exists()).toBe(true)
    expect(w.text()).not.toMatch(/5\s*(дн|сут)/)
  })

  it('предпросмотр: отличия, добавленные/удалённые ID, ожидающие конфигурации, индикатор сокращения', async () => {
    const w = await mountWithPreview()
    const p = w.find('[data-test="preview"]').text()
    expect(p).toContain('lic-1')
    expect(p).toContain('lic-2')
    expect(p).toContain('c3')
    expect(p).toContain('ТПА-01')
    expect(w.find('[data-test="reduces-imms"]').exists()).toBe(true)
    expect(w.find('[data-test="pending-config"]').text()).toContain('c3')
    expect(w.find('[data-test="short-term-warning"]').exists()).toBe(true)
    expect(p).not.toMatch(/3\s*(дн|сут)/)
  })

  it.each(['Invalid', 'Expired'])('подтверждение недоступно для %s', async (status) => {
    const w = await mountWithPreview(preview({ status, reason: 'x', diff: null }))
    expect(w.find('[data-test="confirm"]').attributes('disabled')).toBeDefined()
  })

  it('подтверждение Valid отправляет хеши и обновляет состояние', async () => {
    const w = await mountWithPreview()
    licensingApi.confirm.mockResolvedValue({ data: state({ claims: { ...claims, jti: 'lic-2' } }) })
    await w.find('[data-test="confirm"]').trigger('click')
    await flushPromises()
    expect(licensingApi.confirm).toHaveBeenCalledWith(expect.any(File), 'cand', 'base')
    expect(w.find('[data-test="preview"]').exists()).toBe(false)
  })

  it('409 — сообщение и требование нового предпросмотра', async () => {
    const w = await mountWithPreview()
    licensingApi.confirm.mockRejectedValue({ response: { status: 409, data: { code: 'licensePreviewMismatch' } } })
    await w.find('[data-test="confirm"]').trigger('click')
    await flushPromises()
    expect(w.text()).toContain('выполните предпросмотр заново')
    expect(w.find('[data-test="confirm"]').exists()).toBe(false)
  })

  it('ошибка повторного предпросмотра убирает старый предпросмотр и кнопку подтверждения', async () => {
    const w = await mountWithPreview()
    expect(w.find('[data-test="confirm"]').exists()).toBe(true)
    licensingApi.preview.mockRejectedValue({ response: { status: 400, data: { message: 'bad' } } })
    await w.vm.onFileSelected(new File(['jwt2'], 'l2.jwt'))
    await flushPromises()
    expect(w.find('[data-test="preview"]').exists()).toBe(false)
    expect(w.find('[data-test="confirm"]').exists()).toBe(false)
  })

  it('предпросмотр показывает имя файла; «Выбрать другой» открывает выбор и обновляет имя', async () => {
    const w = await mountWithPreview(preview({ status: 'Invalid', reason: 'x', diff: null }))
    expect(w.find('[data-test="file-name"]').text()).toBe('l.jwt')
    const click = vi.spyOn(w.find('[data-test="file-input"]').element, 'click').mockImplementation(() => {})
    await w.find('[data-test="choose-another"]').trigger('click')
    expect(click).toHaveBeenCalledTimes(1)
    await w.vm.onFileSelected(new File(['jwt2'], 'l2.jwt'))
    await flushPromises()
    expect(w.find('[data-test="file-name"]').text()).toBe('l2.jwt')
  })

  it('отмена закрывает предпросмотр без запросов', async () => {
    const w = await mountWithPreview()
    await w.find('[data-test="cancel"]').trigger('click')
    expect(w.find('[data-test="preview"]').exists()).toBe(false)
    expect(licensingApi.confirm).not.toHaveBeenCalled()
  })
})
