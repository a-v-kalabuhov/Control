import dayjs from 'dayjs'
import { useRouter } from 'vue-router'
import { shiftStaffingApi } from '@/api/shiftStaffing'
import { notificationsPath } from '@/constants/notifications'
import { ROLES } from '@/constants/roles'
import { useAuthStore } from '@/stores/auth'
import { useNotificationsStore } from '@/stores/notifications'
import { journalEventLink } from '@/utils/journalLink'

// Куда ведёт уведомление; null — остаться на списке.
// Старшему смены маршрут зависит от ближайшей смены и подбирается в useOpenNotification.
export function notificationRoute(item, role) {
  const manager = role === ROLES.ADMIN || role === ROLES.MANAGER
  const adjuster = role === ROLES.ADJUSTER
  if (!manager && !adjuster) return null
  // Сводная — только по обрывам связи
  if (item.rows?.length) return manager ? { path: '/' } : null

  const task = { path: manager ? '/tasks' : '/mobile/tasks', query: { task: item.taskId } }
  switch (item.type) {
    case 'TaskIssued':
    case 'PlanReached':
    case 'SetupOutput':
      return task
    case 'Downtime':
      return manager
        ? journalEventLink(item.immId, { id: item.sourceId, startTime: item.occurredAt })
        : { path: '/mobile/downtimes', query: { eventId: item.sourceId, immId: item.immId, start: item.occurredAt } }
    case 'ConnectionLost':
      return manager ? { path: '/', query: { imm: item.immId } } : task
    case 'UnplannedRun': {
      if (!manager) return null
      const day = dayjs(item.occurredAt).format('YYYY-MM-DD')
      return { path: '/unplanned-runs', query: { dateFrom: day, dateTo: day, immId: item.immId } }
    }
    default:
      return null
  }
}

async function shiftTaskRoute(item) {
  if (item.rows?.length || !item.taskId || !['Downtime', 'ConnectionLost'].includes(item.type)) return null
  try {
    const itemId = (await shiftStaffingApi.nearest()).data.item?.itemId
    if (!itemId) return null
    const { data } = await shiftStaffingApi.item(itemId)
    const inShift = data.imms.some(imm => imm.tasks.some(task => task.id === item.taskId))
    return inShift ? `/shift-lead/items/${itemId}/tasks/${item.taskId}` : null
  } catch {
    return null
  }
}

export function useOpenNotification() {
  const router = useRouter()
  const authStore = useAuthStore()
  const store = useNotificationsStore()

  // row — строка внутри сводной: читается и открывается она
  async function open(item, row) {
    const role = authStore.user?.role ?? authStore.userRole
    const target = row ? { ...item, immId: row.immId, taskId: row.taskId, rows: null } : item

    await store.read(row?.id ?? item.id)

    const route = role === ROLES.SHIFT_LEAD ? await shiftTaskRoute(target) : notificationRoute(target, role)
    await router.push(route ?? notificationsPath(role))
  }

  return { open }
}
