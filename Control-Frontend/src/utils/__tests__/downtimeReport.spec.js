import { describe, it, expect } from 'vitest'
import { plural } from '../plural'
import { formatHours, formatPeriodPart, formatDowntimeCount, reasonKey, reasonLabel } from '../downtimeReport'

describe('plural', () => {
  it('выбирает форму по числу', () => {
    expect([1, 2, 5, 11, 12, 21, 104, 111].map(n => plural(n, 'а', 'б', 'в')))
      .toEqual(['а', 'б', 'в', 'в', 'в', 'а', 'б', 'в'])
  })
})

describe('формат отчёта по причинам простоев', () => {
  it('часы с запятой, ненулевой малый простой не показывается нулём', () => {
    expect(formatHours(51120)).toBe('14,2 ч')
    expect(formatHours(0)).toBe('0,0 ч')
    expect(formatHours(60)).toBe('< 0,1 ч')
    expect(formatHours(179)).toBe('< 0,1 ч')
    expect(formatHours(180)).toBe('0,1 ч')
  })

  it('часть простоя в периоде — часы и минуты', () => {
    expect(formatPeriodPart(13200)).toBe('3 ч 40 мин')
    expect(formatPeriodPart(3900)).toBe('1 ч 05 мин')
    expect(formatPeriodPart(300)).toBe('5 мин')
    expect(formatPeriodPart(59)).toBe('< 1 мин')
  })

  it('число простоев со склонением', () => {
    expect([1, 4, 11, 38, 53].map(formatDowntimeCount))
      .toEqual(['1 простой', '4 простоя', '11 простоев', '38 простоев', '53 простоя'])
  })

  it('ключ и подпись причины', () => {
    expect(reasonKey({ reasonId: 'r1' })).toBe('r1')
    expect(reasonKey({ reasonId: null })).toBe('none')
    expect(reasonLabel({ reasonId: 'r1', reasonName: 'Нет материала' })).toBe('Нет материала')
    expect(reasonLabel({ reasonId: null, reasonName: null })).toBe('Причина не указана')
  })
})
