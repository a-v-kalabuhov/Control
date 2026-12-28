import apiClient from './client'

export const mobileApi = {
  // Получить мои задания (для текущего наладчика)
  getMyTasks(params) {
    return apiClient.get('/tasks/my', { params })
  },

  // Получить детали задания
  getTaskById(id) {
    return apiClient.get(`/tasks/${id}`)
  },

  // Начать наладку (Issued → Setup)
  // confirmMoldBusy — наладчик подтвердил, что ПФ занята на другом ТПА (PZP-07b)
  startSetup(id, confirmMoldBusy = false) {
    return confirmMoldBusy
      ? apiClient.post(`/tasks/${id}/start`, { confirmMoldBusy: true })
      : apiClient.post(`/tasks/${id}/start`)
  },

  // Завершить наладку (Setup → InProgress)
  // body: { completedAt?, goodQuantity? } — без полей: «сейчас» и все детали годные
  completeSetup(id, body) {
    return apiClient.post(`/tasks/${id}/complete-setup`, body)
  },

  // Циклы и детали наладки; completedAt — только в статусе «Наладка»
  getSetupSummary(id, completedAt) {
    return apiClient.get(`/tasks/${id}/setup-summary`, { params: { completedAt } })
  },

  // Исправить число годных завершённой наладки
  setSetupGood(id, goodQuantity) {
    return apiClient.put(`/tasks/${id}/setup-good`, { goodQuantity })
  },

  // Отменить наладку (Setup → Issued)
  cancelSetup(id) {
    return apiClient.post(`/tasks/${id}/cancel-setup`)
  },

  // Верифицировать пресс-форму по QR
  verifyMold(id) {
    return apiClient.post(`/tasks/${id}/verify-mold`)
  },

  // Завершить задание
  completeTask(id, data) {
    return apiClient.post(`/tasks/${id}/complete`, data)
  },

  // PZP-08: увеличить план задания в работе (компенсация брака / допвыпуск)
  addQuantity(id, data) {
    return apiClient.post(`/tasks/${id}/add-quantity`, data)
  },

  // Закрыть задание
  closeTask(id, data) {
    return apiClient.post(`/tasks/${id}/close`, data)
  },

  // Начать простой
  startDowntime(data) {
    return apiClient.post('/downtime/events/downtime/start', data)
  },

  // Завершить простой
  stopDowntime(data) {
    return apiClient.post('/downtime/events/downtime/stop', data)
  },

  // Получить причины простоев
  getDowntimeReasons(params) {
    return apiClient.get('/downtime/reasons', { params })
  },

  // Проверить QR-код (валидация)
  validateQr(code) {
    return apiClient.post('/mobile/validate-qr', { code })
  }
}