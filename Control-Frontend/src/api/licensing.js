import apiClient from './client'

// Лицензии коннекторов (CONN-04). Файл держит браузер и отправляет повторно при подтверждении.
function form(file, extra = {}) {
  const fd = new FormData()
  fd.append('file', file)
  for (const [k, v] of Object.entries(extra)) fd.append(k, v ?? '')
  return fd
}

// Сброс общего application/json: иначе axios отправит форму как JSON и сервер ответит 415
const multipart = { headers: { 'Content-Type': undefined } }

export const licensingApi = {
  // Предупреждения о лицензиях коннекторов по конфигурации Control: массив по типам, пустой — проблем нет
  getWarning() {
    return apiClient.get('/dashboard/license-warning')
  },
  get() {
    return apiClient.get('/settings/licensing')
  },
  preview(connectorType, file) {
    return apiClient.post(`/settings/licensing/${connectorType}/preview`, form(file), multipart)
  },
  confirm(connectorType, file, candidateTokenSha256, baseTokenSha256) {
    return apiClient.put(`/settings/licensing/${connectorType}`, form(file, { candidateTokenSha256, baseTokenSha256 }), multipart)
  }
}
