import { plural } from '@/utils/plural'
import { NO_REASON_LABEL } from '@/utils/statusRows'

// Формат и подписи отчёта «Простои по причинам».

// Ненулевой простой меньше 0,05 ч не показывается нулём — это сбивает с толку.
export function formatHours(seconds) {
  if (seconds > 0 && seconds < 180) return '< 0,1 ч'
  return `${(seconds / 3600).toFixed(1).replace('.', ',')} ч`
}

export function formatPeriodPart(seconds) {
  const minutes = Math.floor(seconds / 60)
  if (minutes < 1) return '< 1 мин'
  const hours = Math.floor(minutes / 60)
  if (!hours) return `${minutes} мин`
  return `${hours} ч ${String(minutes % 60).padStart(2, '0')} мин`
}

export function formatDowntimeCount(n) {
  return `${n} ${plural(n, 'простой', 'простоя', 'простоев')}`
}

export function reasonKey(reason) {
  return reason.reasonId ?? 'none'
}

export function reasonLabel(reason) {
  return reason.reasonName ?? NO_REASON_LABEL
}
