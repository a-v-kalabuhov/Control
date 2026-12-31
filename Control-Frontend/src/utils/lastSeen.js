import dayjs from 'dayjs'
import { plural } from './plural'

// «Когда устройство было на связи» в поясе браузера
export function formatLastSeen(iso, now = dayjs()) {
  if (!iso) return '—'
  const seen = dayjs(iso)
  const minutes = now.diff(seen, 'minute')
  // Будущее время — расхождение часов браузера и сервера
  if (minutes < 1) return 'только что'
  if (minutes === 1) return 'минуту назад'
  if (minutes < 60) return `${minutes} ${plural(minutes, 'минуту', 'минуты', 'минут')} назад`
  if (seen.isSame(now, 'day')) return `сегодня ${seen.format('HH:mm')}`
  if (seen.isSame(now.subtract(1, 'day'), 'day')) return `вчера ${seen.format('HH:mm')}`
  return seen.format(seen.isSame(now, 'year') ? 'DD.MM HH:mm' : 'DD.MM.YYYY HH:mm')
}
