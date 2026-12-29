// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus from 'element-plus'

vi.mock('@/api/licensing', () => ({
  licensingApi: { get: vi.fn(), preview: vi.fn(), confirm: vi.fn() }
}))
import { licensingApi } from '@/api/licensing'
import ConnectorLicenseSection from '../ConnectorLicenseSection.vue'
import ConnectorLicenseBlock from '../ConnectorLicenseBlock.vue'

const installationId = '11111111-1111-1111-1111-111111111111'
const state = (connectorType, o = {}) => ({
  connectorType, state: 'Blocked', reason: 'Missing', claims: null, configuredImmCount: 0,
  unlicensedImms: [], unlicensedImmCount: null, inactiveLicensedImmIds: [],
  expiringSoon: false, daysRemaining: null, uploadedAtUtc: null, ...o
})
const preview = (jti) => ({
  status: 'Valid', reason: null, claims: null, expiringSoon: false, daysRemaining: 100,
  diff: { oldJti: null, newJti: jti, oldCustomerName: null, newCustomerName: 'ООО Тест',
    oldExpiresOn: null, newExpiresOn: '2027-12-31', oldTimeZone: null, newTimeZone: 'Europe/Moscow',
    addedImms: [], removedImms: [], shortensTerm: false, reducesImms: false },
  candidateTokenSha256: 'cand-' + jti, baseTokenSha256: null, configuredImmCount: 0,
  unlicensedImms: [], unlicensedImmCount: 0, inactiveLicensedImmIds: []
})

async function mountSection() {
  licensingApi.get.mockResolvedValue({ data: {
    installationId, connectors: [state('usr-modbus'), state('kemro-opc'), state('opc-ua')]
  } })
  const w = mount(ConnectorLicenseSection, { global: { plugins: [ElementPlus] } })
  await flushPromises()
  return w
}

describe('ConnectorLicenseSection', () => {
  beforeEach(() => vi.clearAllMocks())

  it('ID установки один раз, три блока в порядке ответа', async () => {
    const w = await mountSection()
    expect(w.text().split(installationId)).toHaveLength(2)
    expect(w.findAll('[data-test^="license-block-"]').map(b => b.attributes('data-test')))
      .toEqual(['license-block-usr-modbus', 'license-block-kemro-opc', 'license-block-opc-ua'])
  })

  it('предпросмотр одного типа не мешает другому', async () => {
    const w = await mountSection()
    const [, keba, opc] = w.findAllComponents(ConnectorLicenseBlock)
    licensingApi.preview.mockImplementation(type => Promise.resolve({ data: preview(type) }))
    await keba.vm.onFileSelected(new File(['k'], 'keba.jwt'))
    await opc.vm.onFileSelected(new File(['o'], 'opc.jwt'))
    await flushPromises()
    licensingApi.confirm.mockResolvedValue({ data: state('opc-ua', { state: 'Valid', reason: null, configuredImmCount: 7 }) })

    await opc.find('[data-test="confirm"]').trigger('click')
    await flushPromises()

    expect(opc.text()).toContain('Действует')
    expect(opc.find('[data-test="configured-count"]').text()).toContain('7')
    expect(opc.find('[data-test="preview"]').exists()).toBe(false)
    expect(keba.find('[data-test="file-name"]').text()).toBe('keba.jwt')
    expect(keba.find('[data-test="confirm"]').exists()).toBe(true)
    expect(licensingApi.get).toHaveBeenCalledTimes(1)
  })
})
