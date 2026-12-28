import apiClient from './client'

export const planningApi = {
  // План-график цеха (PZP-07a): from/to — ISO UTC, окно [from, to)
  getBoard(params) {
    return apiClient.get('/planning/board', { params })
  },

  // План-график по заказам (PZP-07e): та же доска + заказы с покрытием и предупреждениями
  getOrdersBoard(params) {
    return apiClient.get('/planning/orders-board', { params })
  },

  // Активные заказы, требующие внимания (PZP-07e): не хватает заданий или выход за срок
  getOrderWarnings() {
    return apiClient.get('/planning/order-warnings')
  },

  // Конфликты плана всех незавершённых заданий (PZP-07b)
  getConflicts() {
    return apiClient.get('/planning/conflicts')
  },

  // Потребность в сырье (BL-54): dateFrom/dateTo — даты смен YYYY-MM-DD; без них — 7 дней от идущей смены
  getMaterialDemand(params) {
    return apiClient.get('/planning/material-demand', { params })
  },

  // format — 'excel' или 'pdf'
  exportMaterialDemand(format, params) {
    return apiClient.get(`/planning/material-demand/${format}`, { params, responseType: 'blob' })
  }
}
