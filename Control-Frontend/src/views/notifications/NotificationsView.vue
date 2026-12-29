<template>
  <div :class="{ 'p-4': role === ROLES.ADJUSTER }">
    <NotificationSubscriptions v-if="isManager" class="mb-4" />

    <el-card class="mb-4">
      <div class="flex flex-wrap gap-3">
        <el-select v-model="filters.type" placeholder="Все типы" clearable size="large" style="width: 16rem">
          <el-option v-for="option in typeOptions" :key="option.value" :label="option.label" :value="option.value" />
        </el-select>
        <el-select v-model="filters.status" placeholder="Любой статус" clearable size="large" style="width: 12rem">
          <el-option label="Новое" value="New" />
          <el-option label="Прочитано" value="Read" />
        </el-select>
        <div>
          <el-date-picker
            v-model="filters.dateRange"
            type="daterange"
            start-placeholder="С"
            end-placeholder="По"
            value-format="YYYY-MM-DD"
            size="large"
            style="width: 18rem"
          />
        </div>
      </div>
    </el-card>

    <div v-if="hasNew" class="mb-3 text-center">
      <el-button type="primary" size="large" data-test="show-new" @click="reload">Показать новые</el-button>
    </div>

    <div v-loading="loading" class="space-y-3 min-h-[80px]">
      <div v-if="!loading && items.length === 0" class="text-center py-12 text-gray-400">
        Уведомлений нет
      </div>

      <div
        v-for="item in items"
        :key="item.id"
        data-test="notification-item"
        class="bg-white rounded-lg border border-gray-200 border-l-4"
        :class="item.status === 'New' ? 'border-l-primary-600' : 'border-l-gray-200'"
      >
        <button
          type="button"
          data-test="notification-open-item"
          class="block w-full min-h-[64px] px-4 py-3 text-left"
          @click="openItem(item)"
        >
          <span class="flex items-start justify-between gap-3">
            <span class="text-base font-semibold text-gray-900">{{ NOTIFICATION_TITLES[item.type] }}</span>
            <el-tag :type="item.status === 'New' ? 'primary' : 'info'" class="flex-shrink-0">
              {{ STATUS_LABELS[item.status] }}
            </el-tag>
          </span>
          <span class="block text-sm text-gray-600 break-words">{{ item.text }}</span>
          <span class="block text-xs text-gray-400 mt-1">{{ formatTime(item.occurredAt) }}</span>
        </button>

        <template v-if="item.rows?.length">
          <button
            type="button"
            data-test="notification-expand"
            class="block w-full min-h-[44px] px-4 text-left text-sm text-primary-600 border-t border-gray-100"
            :aria-expanded="expanded.has(item.id)"
            @click="toggle(item.id)"
          >
            {{ expanded.has(item.id) ? 'Свернуть' : 'Показать список' }}
          </button>
          <div v-if="expanded.has(item.id)">
            <button
              v-for="row in item.rows"
              :key="row.id"
              type="button"
              data-test="notification-row"
              class="flex w-full min-h-[48px] items-center justify-between gap-3 px-6 py-2 text-left text-sm border-t border-gray-100"
              @click="openItem(item, row)"
            >
              <span class="break-words">{{ row.text }}</span>
              <span class="flex-shrink-0 text-xs text-gray-500">{{ STATUS_LABELS[row.status] }}</span>
            </button>
          </div>
        </template>
      </div>
    </div>

    <div v-if="nextCursor !== null" class="mt-4 text-center">
      <el-button size="large" data-test="load-more" :loading="loading" @click="loadMore">Показать ещё</el-button>
    </div>
  </div>
</template>

<script setup>
import { computed, onMounted, reactive, ref, watch } from 'vue'
import dayjs from 'dayjs'
import { ElMessage } from 'element-plus'
import { notificationsApi } from '@/api/notifications'
import NotificationSubscriptions from '@/components/notifications/NotificationSubscriptions.vue'
import { useOpenNotification } from '@/composables/useOpenNotification'
import { NOTIFICATION_TITLES, NOTIFICATION_TYPE_LABELS } from '@/constants/notifications'
import { ROLES } from '@/constants/roles'
import { useAuthStore } from '@/stores/auth'
import { useNotificationsStore } from '@/stores/notifications'
import { apiErrorMessage } from '@/utils/apiError'

const STATUS_LABELS = { New: 'Новое', Read: 'Прочитано' }
const MANAGER_TYPES = ['Downtime', 'ConnectionLost', 'SetupOutput', 'UnplannedRun']
const TYPES_BY_ROLE = {
  [ROLES.ADMIN]: MANAGER_TYPES,
  [ROLES.MANAGER]: MANAGER_TYPES,
  [ROLES.ADJUSTER]: ['TaskIssued', 'PlanReached', 'Downtime', 'ConnectionLost', 'SetupOutput'],
  [ROLES.SHIFT_LEAD]: ['Downtime', 'ConnectionLost', 'UnplannedRun']
}

const authStore = useAuthStore()
const store = useNotificationsStore()
const { open } = useOpenNotification()

const role = computed(() => authStore.user?.role ?? authStore.userRole).value
const isManager = role === ROLES.ADMIN || role === ROLES.MANAGER
const typeOptions = (TYPES_BY_ROLE[role] ?? []).map(value => ({ value, label: NOTIFICATION_TYPE_LABELS[value] }))

const filters = reactive({ type: null, status: null, dateRange: null })
const items = ref([])
const nextCursor = ref(null)
const loading = ref(false)
const expanded = ref(new Set())
const hasNew = ref(false)

const params = () => {
  const result = {}
  if (filters.type) result.type = filters.type
  if (filters.status) result.status = filters.status
  if (filters.dateRange?.length === 2) {
    // Сутки — в поясе браузера: конец периода — начало дня после последнего
    const [from, to] = filters.dateRange
    result.from = dayjs(from).startOf('day').toISOString()
    result.to = dayjs(to).add(1, 'day').startOf('day').toISOString()
  }
  return result
}

// Показывается только ответ на последний запрос: прежний фильтр мог ответить позже
let request = 0

const load = async (cursor) => {
  const current = ++request
  loading.value = true
  try {
    const { data } = await notificationsApi.list(cursor === undefined ? params() : { ...params(), cursor })
    if (current !== request) return
    items.value = cursor === undefined ? data.items : [...items.value, ...data.items]
    nextCursor.value = data.nextCursor
  } catch (error) {
    if (current === request) ElMessage.error(apiErrorMessage(error, 'Ошибка загрузки уведомлений'))
  } finally {
    if (current === request) loading.value = false
  }
}

const reload = () => {
  items.value = []
  nextCursor.value = null
  hasNew.value = false
  return load()
}

const loadMore = () => load(nextCursor.value)

watch(filters, reload)

// Список сам не перечитывается. Рост счётчика после первого опроса — повод предложить обновление.
watch(
  () => [store.lastId, store.unreadCount],
  ([, count], [previousLastId, previousCount]) => {
    if (previousLastId !== null && count > previousCount) hasNew.value = true
  }
)

const toggle = (id) => {
  const next = new Set(expanded.value)
  if (!next.delete(id)) next.add(id)
  expanded.value = next
}

// Прочтение сводной (в том числе через её строку) читает всю группу
const openItem = async (item, row) => {
  await open(item, row)
  item.status = 'Read'
  item.rows?.forEach(r => { r.status = 'Read' })
}

const formatTime = value => dayjs(value).format('DD.MM.YYYY HH:mm')

onMounted(() => load())
</script>
