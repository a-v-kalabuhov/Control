import { defineStore, getActivePinia } from 'pinia'
import { notificationsApi } from '@/api/notifications'
import { useAuthStore } from '@/stores/auth'
import { registerAuthScopedReset } from '@/stores/authScopedStores'
import { applyPoll } from '@/utils/notificationCards'

export const NOTIFICATIONS_POLL_MS = 10_000

// Личные уведомления (MUN-09): один опрос на всё приложение — счётчик и карточки.
export const useNotificationsStore = defineStore('notifications', {
  state: () => ({
    ownerUserId: null,
    unreadCount: 0,
    items: [],
    cards: [],
    seen: new Set(),
    // Запоминается первым опросом и дальше не меняется: сервер отдаёт всё непрочитанное за сеанс
    lastId: null,
    generation: 0,
    pending: null,
    timer: null
  }),

  actions: {
    start() {
      if (this.timer) return
      this.ownerUserId = useAuthStore().user?.id ?? null
      this.poll()
      this.timer = setInterval(() => this.poll(), NOTIFICATIONS_POLL_MS)
    },

    stop() {
      clearInterval(this.timer)
      this.timer = null
    },

    poll() {
      if (this.pending) return this.pending

      const generation = this.generation
      this.pending = notificationsApi.poll(this.lastId ?? undefined)
        .then(({ data }) => {
          // Ответ прежнего пользователя отбрасывается
          if (generation !== this.generation) return
          this.lastId ??= data.lastId
          this.unreadCount = data.unreadCount
          this.items = data.items
          const { seen, cards } = applyPoll({ seen: this.seen, cards: this.cards }, data.items)
          this.seen = seen
          this.cards = cards
        })
        // Ошибка — остаётся показанное; опрос продолжается
        .catch(() => {})
        .finally(() => {
          if (generation === this.generation) this.pending = null
        })
      return this.pending
    },

    dismiss(key) {
      this.cards = this.cards.filter(card => card.key !== key)
    },

    async read(id) {
      const generation = this.generation
      try {
        await notificationsApi.read(id)
      } catch {
        // Уведомление останется непрочитанным; переходу это не мешает
      }
      // Идущий опрос мог уйти до прочтения, поэтому после него нужен ещё один. Переход его не ждёт.
      Promise.resolve(this.pending).then(() => {
        if (generation === this.generation) this.poll()
      })
    },

    resetForAuthChange(userId) {
      this.generation += 1
      this.ownerUserId = userId
      this.unreadCount = 0
      this.items = []
      this.cards = []
      this.seen = new Set()
      this.lastId = null
      this.pending = null
    }
  }
})

registerAuthScopedReset((userId, force) => {
  const pinia = getActivePinia()
  if (!pinia) return
  const store = useNotificationsStore(pinia)
  if (force || store.ownerUserId !== userId) store.resetForAuthChange(userId)
})
