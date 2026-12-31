import apiClient from './client'

export const mobileDevicesApi = {
  getList: () => apiClient.get('/mobile-devices'),
  getPendingCount: () => apiClient.get('/mobile-devices/pending-count'),
  approve: id => apiClient.post(`/mobile-devices/${id}/approve`),
  block: id => apiClient.post(`/mobile-devices/${id}/block`),
  setNote: (id, note) => apiClient.put(`/mobile-devices/${id}/note`, { note }),
  remove: id => apiClient.delete(`/mobile-devices/${id}`)
}
