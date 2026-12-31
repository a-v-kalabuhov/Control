// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import ElementPlus from 'element-plus'

vi.mock('@/api/mobileDevices', () => ({
  mobileDevicesApi: {
    getList: vi.fn(), approve: vi.fn(), block: vi.fn(), setNote: vi.fn(), remove: vi.fn()
  }
}))
const store = vi.hoisted(() => ({ load: vi.fn() }))
vi.mock('@/stores/mobileDevices', () => ({ useMobileDevicesStore: () => store }))
vi.mock('element-plus', async (importOriginal) => ({
  ...(await importOriginal()),
  ElMessage: { success: vi.fn(), error: vi.fn(), warning: vi.fn() }
}))

import { ElMessage, ElMessageBox } from 'element-plus'
import { mobileDevicesApi } from '@/api/mobileDevices'
import MobileDevicesView from '../MobileDevicesView.vue'

const device = (id, status, extra = {}) => ({
  id, status, name: 'Планшет 1', model: 'Galaxy Tab A8', osVersion: '14', appVersion: '1.0.0', note: '',
  requestedBy: 'Иванов И.', createdAt: '2026-12-31T05:05:00Z', statusChangedBy: 'Сидоров С.',
  statusChangedAt: '2026-12-31T06:00:00Z', lastUser: 'Петров П.', signedInAt: '2026-12-31T06:00:00Z',
  isSignedIn: true, lastSeenAt: new Date().toISOString(), ...extra
})
const sample = () => [device('p', 'Pending'), device('a', 'Approved'), device('b', 'Blocked')]

function deferred() {
  let resolve
  let reject
  const promise = new Promise((res, rej) => { resolve = res; reject = rej })
  return { promise, resolve, reject }
}

describe('MobileDevicesView', () => {
  let wrapper

  beforeEach(() => {
    vi.clearAllMocks()
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] })
    mobileDevicesApi.getList.mockResolvedValue({ data: sample() })
    for (const name of ['approve', 'block', 'setNote', 'remove']) mobileDevicesApi[name].mockResolvedValue({})
  })

  afterEach(() => {
    wrapper?.unmount()
    wrapper = null
    ElMessageBox.close()
    document.body.innerHTML = ''
    vi.useRealTimers()
    vi.restoreAllMocks()
  })

  async function mountView(data) {
    if (data) mobileDevicesApi.getList.mockResolvedValue({ data })
    wrapper = mount(MobileDevicesView, { global: { plugins: [ElementPlus] }, attachTo: document.body })
    await flushPromises()
    return wrapper
  }

  const section = key => wrapper.find(`[data-test="section-${key}"]`)
  const cell = (key, name) => section(key).find(`.el-table__body [data-test="${name}"]`)
  const cells = (key, name) => section(key).findAll(`.el-table__body [data-test="${name}"]`)
  const click = async (key, name) => {
    await cell(key, name).trigger('click')
    await flushPromises()
  }
  const confirmed = () => vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm')

  it('раскладывает устройства по трём разделам со счётчиками', async () => {
    await mountView()

    expect(section('pending').find('h3').text()).toBe('Ожидают подтверждения (1)')
    expect(section('approved').find('h3').text()).toBe('Подтверждённые (1)')
    expect(section('blocked').find('h3').text()).toBe('Заблокированные (1)')
    expect(section('pending').text()).toContain('Иванов И.')
    expect(section('approved').text()).toContain('Планшет 1 · Android 14 · приложение 1.0.0')
    expect(section('approved').text()).toContain('только что')
    expect(cell('pending', 'remove').exists()).toBe(false)
    expect(cell('approved', 'remove').exists()).toBe(true)
    expect(cell('blocked', 'remove').exists()).toBe(true)
  })

  it('пропускает пустые части и подставляет имя вместо модели', async () => {
    await mountView([
      device('1', 'Approved', { model: '', osVersion: '' }),
      device('2', 'Blocked', { model: '', name: '', osVersion: '', appVersion: '' })
    ])

    expect(cell('approved', 'device-title').text()).toBe('Планшет 1')
    expect(cell('approved', 'device-info').text()).toBe('приложение 1.0.0')
    expect(cell('blocked', 'device-title').text()).toBe('Неизвестное устройство')
    expect(cell('blocked', 'device-info').exists()).toBe(false)
  })

  it('отмечает вышедшего только среди подтверждённых', async () => {
    await mountView([
      device('a', 'Approved', { isSignedIn: false }),
      device('b', 'Blocked', { isSignedIn: false })
    ])

    expect(section('approved').text()).toContain('Петров П. (вышел)')
    expect(section('blocked').text()).not.toContain('(вышел)')
  })

  it('ожидающие — от старых к новым, остальные — в порядке сервера', async () => {
    await mountView([
      device('1', 'Pending', { model: 'Новый', createdAt: '2026-12-31T08:00:00Z' }),
      device('2', 'Pending', { model: 'Старый', createdAt: '2026-12-30T08:00:00Z' }),
      device('3', 'Approved', { model: 'Первый', createdAt: '2026-12-31T08:00:00Z' }),
      device('4', 'Approved', { model: 'Второй', createdAt: '2026-12-30T08:00:00Z' })
    ])
    const titles = key => cells(key, 'device-title').map(t => t.text())

    expect(titles('pending')).toEqual(['Старый', 'Новый'])
    expect(titles('approved')).toEqual(['Первый', 'Второй'])
  })

  it('пустые разделы скрыты, без устройств — подсказка', async () => {
    await mountView([device('a', 'Approved')])
    expect(section('pending').exists()).toBe(false)
    expect(section('blocked').exists()).toBe(false)
    expect(wrapper.text()).not.toContain('Устройств пока нет')

    wrapper.unmount()
    await mountView([])
    expect(wrapper.text()).toContain('Устройств пока нет')
  })

  it.each([
    ['pending', 'approve'],
    ['blocked', 'unblock']
  ])('%s: %s подтверждает без диалога и обновляет список и счётчик', async (key, name) => {
    const confirm = confirmed()
    await mountView()

    await click(key, name)

    expect(confirm).not.toHaveBeenCalled()
    expect(mobileDevicesApi.approve).toHaveBeenCalledWith(key === 'pending' ? 'p' : 'b')
    expect(mobileDevicesApi.getList).toHaveBeenCalledTimes(2)
    expect(store.load).toHaveBeenCalledTimes(1)
  })

  it.each([
    ['pending', 'reject', 'block', 'p', 'Отклонить',
      'Отклонить запрос: Galaxy Tab A8 (Петров П.)? Устройство попадёт в заблокированные и не сможет запросить доступ снова.'],
    ['approved', 'block', 'block', 'a', 'Заблокировать',
      'Заблокировать Galaxy Tab A8 (Петров П.)? Доступ с устройства прекратится сразу.'],
    ['approved', 'remove', 'remove', 'a', 'Удалить',
      'Удалить Galaxy Tab A8 (Петров П.)? При новом входе устройство снова запросит доступ. Потерянный телефон следует блокировать, а не удалять.']
  ])('%s: %s спрашивает подтверждение', async (key, name, method, id, confirmButtonText, text) => {
    const confirm = confirmed()
    await mountView()

    await click(key, name)

    expect(confirm).toHaveBeenCalledWith(text, expect.any(String), expect.objectContaining({ confirmButtonText }))
    expect(mobileDevicesApi[method]).toHaveBeenCalledWith(id)
    expect(mobileDevicesApi.getList).toHaveBeenCalledTimes(2)
  })

  it('отмена диалога не делает запроса и не показывает ошибку', async () => {
    vi.spyOn(ElMessageBox, 'confirm').mockRejectedValue('cancel')
    vi.spyOn(ElMessageBox, 'prompt').mockRejectedValue('cancel')
    await mountView()

    await click('approved', 'block')
    await click('approved', 'remove')
    await click('approved', 'edit-note')

    expect(mobileDevicesApi.block).not.toHaveBeenCalled()
    expect(mobileDevicesApi.remove).not.toHaveBeenCalled()
    expect(mobileDevicesApi.setNote).not.toHaveBeenCalled()
    expect(ElMessage.error).not.toHaveBeenCalled()
    expect(cell('approved', 'block').attributes('disabled')).toBeUndefined()
  })

  it('показывает примечание во всех разделах и называет его в диалоге', async () => {
    const confirm = confirmed()
    await mountView(sample().map(d => ({ ...d, note: 'инв. 1042' })))

    for (const key of ['pending', 'approved', 'blocked']) {
      expect(cell(key, 'device-note').text()).toBe('инв. 1042')
      expect(cell(key, 'edit-note').exists()).toBe(true)
    }

    await click('approved', 'block')
    expect(confirm.mock.calls[0][0]).toContain('Заблокировать Galaxy Tab A8, инв. 1042 (Петров П.)?')
  })

  it('пустое примечание не выводится', async () => {
    await mountView()

    expect(wrapper.find('.el-table__body [data-test="device-note"]').exists()).toBe(false)
  })

  it('правит примечание с текущим значением и обновляет список', async () => {
    const prompt = vi.spyOn(ElMessageBox, 'prompt').mockResolvedValue({ value: 'инв. 7', action: 'confirm' })
    await mountView([device('a', 'Approved', { note: 'инв. 1' })])

    await click('approved', 'edit-note')

    expect(prompt.mock.calls[0][2].inputValue).toBe('инв. 1')
    expect(mobileDevicesApi.setNote).toHaveBeenCalledWith('a', 'инв. 7')
    expect(mobileDevicesApi.getList).toHaveBeenCalledTimes(2)
  })

  it('не принимает примечание длиннее 200 символов, пустое принимает', async () => {
    await mountView([device('a', 'Approved', { note: 'инв. 1' })])
    await click('approved', 'edit-note')

    const type = async (value) => {
      const input = document.querySelector('.el-message-box input')
      input.value = value
      input.dispatchEvent(new Event('input'))
      await flushPromises()
      document.querySelector('.el-message-box__btns .el-button--primary').click()
      await flushPromises()
    }

    await type('я'.repeat(201))
    expect(document.querySelector('.el-message-box__errormsg').textContent).toBe('Не длиннее 200 символов')
    expect(mobileDevicesApi.setNote).not.toHaveBeenCalled()

    await type('')
    await vi.waitFor(() => expect(mobileDevicesApi.setNote).toHaveBeenCalledWith('a', ''))
  })

  it('404 — предупреждение и обновление списка', async () => {
    await mountView()
    mobileDevicesApi.approve.mockRejectedValueOnce({ response: { status: 404 } })

    await click('pending', 'approve')

    expect(ElMessage.warning).toHaveBeenCalledWith('Устройство уже удалено')
    expect(ElMessage.error).not.toHaveBeenCalled()
    expect(mobileDevicesApi.getList).toHaveBeenCalledTimes(2)
    expect(store.load).toHaveBeenCalled()
  })

  it('другая ошибка действия — сообщение, строка на месте', async () => {
    await mountView()
    mobileDevicesApi.approve.mockRejectedValueOnce({ response: { status: 500 } })

    await click('pending', 'approve')

    expect(ElMessage.error).toHaveBeenCalledWith('Не удалось выполнить действие')
    expect(cells('pending', 'device-title')).toHaveLength(1)
    expect(cell('pending', 'approve').attributes('disabled')).toBeUndefined()
  })

  it('пока действие выполняется, кнопки строки недоступны', async () => {
    await mountView()
    const request = deferred()
    mobileDevicesApi.approve.mockReturnValueOnce(request.promise)

    await click('pending', 'approve')
    for (const name of ['approve', 'reject', 'edit-note']) {
      expect(cell('pending', name).attributes('disabled')).toBeDefined()
    }
    expect(cell('approved', 'block').attributes('disabled')).toBeUndefined()
    await click('pending', 'approve')

    expect(mobileDevicesApi.approve).toHaveBeenCalledTimes(1)
    request.resolve({})
    await flushPromises()
  })

  it('опрашивает раз в 30 с, фоновая ошибка молчит, unmount останавливает', async () => {
    await mountView()
    mobileDevicesApi.getList.mockRejectedValueOnce(new Error('network'))

    vi.advanceTimersByTime(29_999)
    expect(mobileDevicesApi.getList).toHaveBeenCalledTimes(1)
    vi.advanceTimersByTime(1)
    await flushPromises()

    expect(mobileDevicesApi.getList).toHaveBeenCalledTimes(2)
    expect(ElMessage.error).not.toHaveBeenCalled()
    expect(section('approved').exists()).toBe(true)

    wrapper.unmount()
    wrapper = null
    vi.advanceTimersByTime(60_000)
    expect(mobileDevicesApi.getList).toHaveBeenCalledTimes(2)
  })

  it('ошибка первой загрузки показывается', async () => {
    mobileDevicesApi.getList.mockRejectedValueOnce(new Error('network'))

    await mountView()

    expect(ElMessage.error).toHaveBeenCalledWith('Не удалось загрузить список устройств')
    expect(wrapper.text()).not.toContain('Устройств пока нет')
  })

  it('поздний ответ фонового обновления не возвращает строку в прежний раздел', async () => {
    await mountView([device('p', 'Pending')])
    const background = deferred()
    mobileDevicesApi.getList.mockReturnValueOnce(background.promise)
    vi.advanceTimersByTime(30_000)
    mobileDevicesApi.getList.mockResolvedValue({ data: [device('p', 'Approved')] })

    await click('pending', 'approve')
    background.resolve({ data: [device('p', 'Pending')] })
    await flushPromises()

    expect(section('pending').exists()).toBe(false)
    expect(section('approved').exists()).toBe(true)
  })
})
