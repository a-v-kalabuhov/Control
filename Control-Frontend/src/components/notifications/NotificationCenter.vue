<template>
  <div class="notification-cards">
    <div
      v-for="card in views"
      :key="card.key"
      data-test="notification-card"
      class="pointer-events-auto flex items-start bg-white rounded-lg shadow-lg border border-gray-200 border-l-4 border-l-primary-600"
    >
      <button
        type="button"
        data-test="notification-open"
        class="flex-1 min-w-0 min-h-[64px] px-4 py-3 text-left"
        @click="openCard(card)"
      >
        <template v-if="card.view.kind === 'single'">
          <span class="block text-sm font-semibold text-gray-900">{{ NOTIFICATION_TITLES[card.view.item.type] }}</span>
          <span class="block text-sm text-gray-600 break-words">{{ card.view.item.text }}</span>
        </template>
        <span v-else class="block text-sm font-semibold text-gray-900">
          Новых уведомлений: {{ card.view.count }}
        </span>
      </button>
      <button
        type="button"
        data-test="notification-close"
        class="w-12 h-12 flex-shrink-0 text-2xl text-gray-400 hover:text-gray-700"
        aria-label="Закрыть"
        @click="store.dismiss(card.key)"
      >
        &times;
      </button>
    </div>
  </div>

  <!-- Касание в любом месте включает звук: слушатель стоит на документе -->
  <button
    v-if="sound?.needsUnlock.value"
    type="button"
    class="fixed bottom-0 inset-x-0 h-14 bg-amber-400 text-gray-900 text-base font-semibold z-[2100]"
  >
    Коснитесь, чтобы включить звук
  </button>
</template>

<script setup>
import { computed, onMounted, onUnmounted, watch } from 'vue'
import { useRouter } from 'vue-router'
import { useOpenNotification } from '@/composables/useOpenNotification'
import { NOTIFICATION_TITLES, SOUND_ROLES, notificationsPath } from '@/constants/notifications'
import { useAuthStore } from '@/stores/auth'
import { useNotificationsStore } from '@/stores/notifications'
import { cardView } from '@/utils/notificationCards'
import { createNotificationSound } from '@/utils/notificationSound'

const router = useRouter()
const authStore = useAuthStore()
const store = useNotificationsStore()
const { open } = useOpenNotification()

// App пересоздаёт центр при смене роли или пользователя, поэтому роль здесь постоянна
const role = authStore.user?.role ?? authStore.userRole
const sound = SOUND_ROLES.includes(role) ? createNotificationSound() : null

const views = computed(() => store.cards
  .map(card => ({ ...card, view: cardView(card, store.items) }))
  .filter(card => card.view))

// Сигнал — только когда в карточках появилась более новая строка; закрытие карточки не звучит
watch(
  () => Math.max(0, ...store.cards.flatMap(card => card.rowIds)),
  (latest, previous) => { if (latest > previous) sound?.play(latest) }
)

function openCard({ key, view }) {
  store.dismiss(key)
  if (view.kind === 'single') open(view.item)
  else router.push(notificationsPath(role))
}

onMounted(() => store.start())
onUnmounted(() => {
  store.stop()
  sound?.dispose()
})
</script>

<style scoped>
.notification-cards {
  @apply fixed right-4 bottom-16 flex flex-col gap-2 overflow-y-auto pointer-events-none;
  width: min(24rem, calc(100vw - 2rem));
  max-height: 60vh;
  z-index: 2100;
}

.notification-cards > * {
  flex-shrink: 0;
}
</style>
