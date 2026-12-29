import apiClient from './client'

export const notificationsApi = {
  list: params => apiClient.get('/notifications', { params }),
  poll: afterId => apiClient.get('/notifications/poll', { params: { afterId } }),
  read: id => apiClient.post(`/notifications/${id}/read`),
  getSubscriptions: () => apiClient.get('/notifications/subscriptions'),
  setSubscription: (type, isEnabled) => apiClient.put(`/notifications/subscriptions/${type}`, { isEnabled })
}
