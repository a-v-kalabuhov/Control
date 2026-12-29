import { ROLES } from '@/constants/roles'

export const NOTIFICATION_ROLES = [ROLES.ADMIN, ROLES.MANAGER, ROLES.ADJUSTER, ROLES.SHIFT_LEAD]
export const SOUND_ROLES = [ROLES.ADJUSTER, ROLES.SHIFT_LEAD]

export const NOTIFICATION_TITLES = {
  TaskIssued: 'Выдано задание',
  PlanReached: 'Выпуск выполнен, завершите задание',
  Downtime: 'Простой: укажите причину',
  ConnectionLost: 'Нет связи',
  SetupOutput: 'В наладке идёт выпуск: завершите наладку',
  UnplannedRun: 'Работа без задания'
}

export const NOTIFICATION_TYPE_LABELS = {
  TaskIssued: 'Выдано задание',
  PlanReached: 'Выпуск выполнен',
  Downtime: 'Простой',
  ConnectionLost: 'Потеря связи',
  SetupOutput: 'В наладке идёт выпуск',
  UnplannedRun: 'Работа без задания'
}

export function notificationsPath(role) {
  if (role === ROLES.ADJUSTER) return '/mobile/notifications'
  if (role === ROLES.SHIFT_LEAD) return '/shift-lead/notifications'
  return '/notifications'
}
