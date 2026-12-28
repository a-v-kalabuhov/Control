import { plural } from '@/utils/plural'
import { NO_REASON_LABEL } from '@/utils/statusRows'

// Формат и подписи отчёта «Анализ простоев».

// Ненулевой простой меньше 0,05 ч не показывается нулём — это сбивает с толку.
export function formatHours(seconds) {
  if (seconds > 0 && seconds < 180) return '< 0,1 ч'
  return `${(seconds / 3600).toFixed(1).replace('.', ',')} ч`
}

// Доля причины от общего времени простоев отчёта
export function formatShare(seconds, total) {
  const percent = total > 0 ? seconds / total * 100 : 0
  if (percent > 0 && percent < 0.05) return '< 0,1%'
  return `${percent.toFixed(1).replace('.', ',')}%`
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
