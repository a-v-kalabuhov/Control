// @vitest-environment jsdom
import { describe, it, expect, beforeEach, afterEach } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import apiClient from '../client'
import { licensingApi } from '../licensing'

// Клиент настоящий, подменён только транспорт: проверяем то, что реально уходит на сервер.
// Общий Content-Type: application/json заставляет axios превратить форму в JSON → 415.
describe('licensingApi: файл уходит формой, а не JSON', () => {
  const originalAdapter = apiClient.defaults.adapter
  let sent
  const file = new File(['a.b.c'], 'one.jwt')

  beforeEach(() => {
    setActivePinia(createPinia())
    sent = null
    apiClient.defaults.adapter = async config => {
      sent = config
      return { data: {}, status: 200, statusText: 'OK', headers: {}, config }
    }
  })
  afterEach(() => { apiClient.defaults.adapter = originalAdapter })

  const expectForm = () => {
    expect(sent.data).toBeInstanceOf(FormData)
    expect(sent.data.get('file').name).toBe('one.jwt')
    expect(String(sent.headers.getContentType() ?? '')).not.toContain('json')
  }

  it('preview', async () => {
    await licensingApi.preview('kemro-opc', file)
    expect(sent.url).toBe('/settings/licensing/kemro-opc/preview')
    expectForm()
  })

  it('confirm', async () => {
    await licensingApi.confirm('opc-ua', file, 'cand', null)
    expect(sent.method).toBe('put')
    expect(sent.url).toBe('/settings/licensing/opc-ua')
    expectForm()
    expect(sent.data.get('candidateTokenSha256')).toBe('cand')
    expect(sent.data.get('baseTokenSha256')).toBe('')
  })
})
