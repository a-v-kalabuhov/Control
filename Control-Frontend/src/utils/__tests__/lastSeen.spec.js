import { describe, it, expect } from 'vitest'
import dayjs from 'dayjs'
import { formatLastSeen } from '@/utils/lastSeen'

// Строки строятся из локального времени: проверки не зависят от пояса машины
const iso = local => dayjs(local).toISOString()

describe('formatLastSeen', () => {
  const now = dayjs('2026-12-31T14:10:00')

  it.each([
    ['2026-12-31T14:09:30', 'только что'],
    ['2026-12-31T14:12:00', 'только что'],
    ['2026-12-31T14:08:50', 'минуту назад'],
    ['2026-12-31T14:08:00', '2 минуты назад'],
    ['2026-12-31T13:49:00', '21 минуту назад'],
    ['2026-12-31T13:45:00', '25 минут назад'],
    ['2026-12-31T13:10:00', 'сегодня 13:10'],
    ['2026-12-30T20:01:00', 'вчера 20:01'],
    ['2026-12-29T14:10:00', '29.12 14:10'],
    ['2025-12-30T14:10:00', '30.12.2025 14:10']
  ])('%s → %s', (local, expected) => {
    expect(formatLastSeen(iso(local), now)).toBe(expected)
  })

  it.each([
    ['2026-12-31T23:50:00', '30 минут назад'],
    ['2026-12-31T20:00:00', 'вчера 20:00']
  ])('после смены года: %s → %s', (local, expected) => {
    expect(formatLastSeen(iso(local), dayjs('2027-01-01T00:20:00'))).toBe(expected)
  })

  it('без даты — прочерк', () => {
    expect(formatLastSeen(null, now)).toBe('—')
  })
})
