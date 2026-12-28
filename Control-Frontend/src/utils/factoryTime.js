import dayjs from 'dayjs'
import utc from 'dayjs/plugin/utc'
import timezone from 'dayjs/plugin/timezone'

dayjs.extend(utc)
dayjs.extend(timezone)

// Время завода — только для «Картины рабочего дня»: сутки и смены там считаются в поясе смен.
// Остальные экраны показывают время в поясе браузера.

// Тот же пояс по умолчанию, что на сервере (FactoryCalendar.DefaultTimeZoneId).
const DEFAULT_TIME_ZONE = 'Europe/Moscow'

// Как на сервере: пояс самой ранней смены.
export function factoryTimeZone(shifts) {
  const first = [...(shifts ?? [])].sort((a, b) => a.startMinutes - b.startMinutes)[0]
  return first?.timeZoneId || DEFAULT_TIME_ZONE
}

export const utcOffsetMinutes = (value, timeZone) => dayjs(value).tz(timeZone).utcOffset()

// «Время завода (UTC+3)», если за период часы завода и ПК расходятся; иначе — пустая строка.
// Сравниваем смещения, а не названия поясов: Москва и Минск показывают одно время.
export function factoryTimeNote(timeZone, periodStart, periodEnd) {
  const differs = [periodStart, periodEnd].some(v => utcOffsetMinutes(v, timeZone) !== dayjs(v).utcOffset())
  if (!differs) return ''
  const offset = utcOffsetMinutes(periodStart, timeZone)
  const abs = Math.abs(offset)
  const minutes = abs % 60 ? `:${String(abs % 60).padStart(2, '0')}` : ''
  return `Время завода (UTC${offset < 0 ? '−' : '+'}${Math.floor(abs / 60)}${minutes})`
}
