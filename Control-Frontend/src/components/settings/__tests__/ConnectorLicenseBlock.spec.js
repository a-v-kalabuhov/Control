// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus, { ElTag } from 'element-plus'

vi.mock('@/api/licensing', () => ({
  licensingApi: { get: vi.fn(), preview: vi.fn(), confirm: vi.fn() }
}))
import { licensingApi } from '@/api/licensing'
import ConnectorLicenseBlock from '../ConnectorLicenseBlock.vue'

const claims = {
  kid: 'k', jti: 'lic-1', customerName: 'ООО Тест', expiresOn: '2026-12-31', timeZone: 'Europe/Moscow',
  expiresAtUtc: '2026-12-31T21:00:00Z', issuedAtUtc: '2026-12-01T00:00:00Z',
  licensedImmIds: ['a1'], maxImms: 1
}
const state = (o = {}) => ({
  connectorType: 'usr-modbus', state: 'Valid', reason: null, claims,
  configuredImmCount: 2, unlicensedImms: [{ id: 'b2', name: 'ТПА-02' }], unlicensedImmCount: 1,
  inactiveLicensedImmIds: [], expiringSoon: false, daysRemaining: 40, uploadedAtUtc: null, ...o
})
const unused = (o = {}) => state({
  connectorType: 'opc-ua', state: 'Blocked', reason: 'Missing', claims: null, configuredImmCount: 0,
  unlicensedImms: [], unlicensedImmCount: null, daysRemaining: null, ...o
})
const preview = (o = {}) => ({
  status: 'Valid', reason: null, claims: { ...claims, jti: 'lic-2' }, expiringSoon: true, daysRemaining: 3,
  diff: { oldJti: 'lic-1', newJti: 'lic-2', oldCustomerName: 'ООО Тест', newCustomerName: 'ООО Тест',
    oldExpiresOn: '2026-12-31', newExpiresOn: '2027-12-31', oldTimeZone: 'Europe/Moscow', newTimeZone: 'Europe/Moscow',
    addedImms: [{ id: 'c3', name: '' }], removedImms: [{ id: 'a1', name: 'ТПА-01' }], shortensTerm: false, reducesImms: true },
  candidateTokenSha256: 'cand', baseTokenSha256: 'base', configuredImmCount: 2,
  unlicensedImms: [], unlicensedImmCount: 0, inactiveLicensedImmIds: ['c3'], ...o
})

const mountBlock = (connector = state()) =>
  mount(ConnectorLicenseBlock, { props: { connector }, global: { plugins: [ElementPlus] } })

async function select(w, name = 'l.jwt') {
  await w.vm.onFileSelected(new File(['jwt'], name))
  await flushPromises()
}

async function mountWithPreview(p = preview()) {
  licensingApi.preview.mockResolvedValue({ data: p })
  const w = mountBlock()
  await select(w)
  return w
}

describe('ConnectorLicenseBlock', () => {
  beforeEach(() => vi.clearAllMocks())

  it('показывает название типа, список ID, число лицензированных и активных, ТПА вне списка', () => {
    const w = mountBlock()
    const t = w.text()
    expect(w.attributes('data-test')).toBe('license-block-usr-modbus')
    expect(t).toContain('USR-Modbus')
    expect(t).toContain('a1')
    expect(t).toContain('ТПА-02')
    expect(w.find('[data-test="licensed-count"]').text()).toContain('1')
    expect(w.find('[data-test="configured-count"]').text()).toBe('Активных ТПА в Control: 2')
  })

  it('дата — в зоне лицензии, exp — отдельно; при expiringSoon пометка без счётчика дней', () => {
    const w = mountBlock(state({ expiringSoon: true, daysRemaining: 5 }))
    const d = w.find('[data-test="expires-on"]').text()
    expect(d).toContain('Действует по 31.12.2026 включительно (Europe/Moscow)')
    expect(w.find('[data-test="expiring-soon-mark"]').exists()).toBe(true)
    expect(w.text()).not.toMatch(/5\s*(дн|сут)/)
  })

  it('без лицензии и без ТПА — «не используется», загрузка доступна', () => {
    const w = mountBlock(unused())
    expect(w.text()).toContain('OPC UA')
    expect(w.text()).toContain('не используется')
    expect(w.findComponent(ElTag).props('type')).toBe('info')
    expect(w.find('[data-test="configured-count"]').exists()).toBe(false)
    expect(w.find('[data-test="choose-file"]').exists()).toBe(true)
  })

  it('нет лицензии, но есть ТПА — «Нет лицензии» и число ТПА', () => {
    const w = mountBlock(unused({ configuredImmCount: 3 }))
    expect(w.text()).toContain('Нет лицензии')
    expect(w.findComponent(ElTag).props('type')).toBe('danger')
    expect(w.find('[data-test="configured-count"]').text()).toContain('3')
  })

  it('истекла — «Действовала по»', () => {
    const w = mountBlock(state({ state: 'Blocked', reason: 'Expired', claims: { ...claims, expiresOn: '2026-12-01' } }))
    expect(w.text()).toContain('Истекла')
    const d = w.find('[data-test="expires-on"]').text()
    expect(d).toContain('Действовала по 01.12.2026')
    expect(d).not.toContain('включительно')
  })

  it('предпросмотр: отличия, добавленные/удалённые ID, ожидающие конфигурации, индикатор сокращения', async () => {
    const w = await mountWithPreview()
    expect(licensingApi.preview).toHaveBeenCalledWith('usr-modbus', expect.any(File))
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

  it('чужой файл: причина видна, подтвердить нельзя, наборов ТПА нет', async () => {
    const reason = 'Лицензия для коннектора «KEBA», ожидается «USR-Modbus».'
    const w = await mountWithPreview(preview({ status: 'Invalid', reason, diff: null, unlicensedImms: [], inactiveLicensedImmIds: [] }))
    const p = w.find('[data-test="preview"]').text()
    expect(p).toContain(reason)
    expect(p).not.toContain('Останутся без лицензии')
    expect(w.find('[data-test="pending-config"]').exists()).toBe(false)
    expect(w.find('[data-test="confirm"]').attributes('disabled')).toBeDefined()
  })

  it('подтверждение Valid отправляет тип и хеши и отдаёт новое состояние наверх', async () => {
    const w = await mountWithPreview()
    const saved = state({ claims: { ...claims, jti: 'lic-2' } })
    licensingApi.confirm.mockResolvedValue({ data: saved })
    await w.find('[data-test="confirm"]').trigger('click')
    await flushPromises()
    expect(licensingApi.confirm).toHaveBeenCalledWith('usr-modbus', expect.any(File), 'cand', 'base')
    expect(w.emitted().updated[0][0]).toEqual(saved)
    expect(w.find('[data-test="preview"]').exists()).toBe(false)
  })

  it('409 — сообщение и требование нового предпросмотра', async () => {
    const w = await mountWithPreview()
    licensingApi.confirm.mockRejectedValue({ response: { status: 409, data: { code: 'licensePreviewMismatch' } } })
    await w.find('[data-test="confirm"]').trigger('click')
    await flushPromises()
    expect(w.text()).toContain('выполните предпросмотр заново')
    expect(w.find('[data-test="confirm"]').exists()).toBe(false)
    expect(w.emitted().updated).toBeUndefined()
  })

  it('ошибка повторного предпросмотра убирает старый предпросмотр и кнопку подтверждения', async () => {
    const w = await mountWithPreview()
    expect(w.find('[data-test="confirm"]').exists()).toBe(true)
    licensingApi.preview.mockRejectedValue({ response: { status: 400, data: { message: 'bad' } } })
    await select(w, 'l2.jwt')
    expect(w.find('[data-test="preview"]').exists()).toBe(false)
    expect(w.find('[data-test="confirm"]').exists()).toBe(false)
  })

  it('предпросмотр показывает имя файла; «Выбрать другой» открывает выбор и обновляет имя', async () => {
    const w = await mountWithPreview(preview({ status: 'Invalid', reason: 'x', diff: null }))
    expect(w.find('[data-test="file-name"]').text()).toBe('l.jwt')
    const click = vi.spyOn(w.find('[data-test="file-input"]').element, 'click').mockImplementation(() => {})
    await w.find('[data-test="choose-another"]').trigger('click')
    expect(click).toHaveBeenCalledTimes(1)
    await select(w, 'l2.jwt')
    expect(w.find('[data-test="file-name"]').text()).toBe('l2.jwt')
  })

  it('отмена закрывает предпросмотр без запросов', async () => {
    const w = await mountWithPreview()
    await w.find('[data-test="cancel"]').trigger('click')
    expect(w.find('[data-test="preview"]').exists()).toBe(false)
    expect(licensingApi.confirm).not.toHaveBeenCalled()
  })
})
