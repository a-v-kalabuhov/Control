import dayjs from 'dayjs'

// Переход к записи в журнале простоев. Журнал показывает сутки начала простоя в поясе браузера.
function journalDay(immId, start, target) {
  const day = dayjs(start).format('YYYY-MM-DD')
  return { path: '/downtimes', query: { dateFrom: day, dateTo: day, immId, ...target } }
}

// К известной записи журнала
export const journalEventLink = (immId, event) => journalDay(immId, event.startTime, { eventId: event.id })

// К записям, пересекающимся с отрезком: у строки «Таблицы статусов» id записи нет
export const journalSpanLink = (immId, start, end) =>
  journalDay(immId, start, { spanFrom: dayjs(start).toISOString(), spanTo: dayjs(end).toISOString() })

const time = (value) => {
  const ms = typeof value === 'string' ? Date.parse(value) : NaN
  return Number.isNaN(ms) ? null : ms
}

// Условие отбора записей из адреса или null, если переход не к записи
export function journalTarget({ eventId, spanFrom, spanTo }) {
  if (typeof eventId === 'string' && eventId) return (e) => e.id === eventId
  const from = time(spanFrom)
  const to = time(spanTo)
  if (from === null || to === null || from >= to) return null
  return (e) => Date.parse(e.startTime) < to && (!e.endTime || Date.parse(e.endTime) > from)
}
