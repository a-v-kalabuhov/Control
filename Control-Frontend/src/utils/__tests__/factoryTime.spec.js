import { describe, it, expect } from 'vitest'
import dayjs from 'dayjs'
import { factoryTimeZone, factoryTimeNote } from '../factoryTime'

describe('factoryTimeZone', () => {
  it('пояс самой ранней смены; смен нет — как на сервере', () => {
    expect(factoryTimeZone([
      { startMinutes: 1200, timeZoneId: 'Asia/Omsk' }, { startMinutes: 480, timeZoneId: 'Asia/Yekaterinburg' }
    ])).toBe('Asia/Yekaterinburg')
    expect(factoryTimeZone([])).toBe('Europe/Moscow')
  })
})

describe('factoryTimeNote', () => {
  const note = (tz) => factoryTimeNote(tz, '2026-10-01T00:00:00Z', '2026-10-02T00:00:00Z')

  it('пояс ПК — без пометки', () => {
    expect(note(dayjs.tz.guess())).toBe('')
  })
  it('другой пояс — смещение, в том числе с минутами и отрицательное', () => {
    expect(note('Pacific/Kiritimati')).toBe('Время завода (UTC+14)')
    expect(note('Asia/Kathmandu')).toBe('Время завода (UTC+5:45)')
    expect(note('Pacific/Pago_Pago')).toBe('Время завода (UTC−11)')
  })
})
