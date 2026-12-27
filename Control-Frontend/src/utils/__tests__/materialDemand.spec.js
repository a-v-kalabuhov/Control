import { describe, expect, it } from 'vitest'
import { demandCell, demandDates, demandRows } from '../materialDemand'

const column = (shiftDate, shiftNumber, isCurrent = false) => ({
  shiftDate, shiftNumber, isCurrent, startAt: `${shiftDate}T08:00:00`, endAt: `${shiftDate}T20:00:00`
})
const columns = [column('2026-12-28', 2, true), column('2026-12-29', 1), column('2026-12-29', 2)]

const row = (materialId, name, grams) => ({
  materialId, name, article: `A-${name}`, isActive: true, grams, totalGrams: grams.reduce((a, b) => a + b, 0)
})
const group = (type, material) => ({
  type, total: { grams: material.grams, totalGrams: material.totalGrams }, materials: [material]
})
const groups = [
  group('plastic', row('m1', 'ПП', [1000, 2000, 500])),
  group('unspecified', row(null, 'Материал не указан', [0, 100, 0]))
]
const demand = { columns, groups, imms: [{ immId: 'i1', immName: 'ТПА-1', groups }] }

describe('demandDates', () => {
  it('складывает смены в даты и помечает дату идущей смены', () => {
    const dates = demandDates(columns)

    expect(dates.map(d => [d.label, d.indexes, d.isCurrent])).toEqual([
      ['28.12.2026', [0], true], ['29.12.2026', [1, 2], false]
    ])
    expect(dates[1].shifts.map(s => s.label)).toEqual(['Смена 1, 08:00–20:00', 'Смена 2, 08:00–20:00'])
  })

  it('без графика смен столбец — сутки', () => {
    expect(demandDates([column('2026-12-28', null)])[0].shifts[0].label).toBe('Сутки')
  })
})

describe('demandRows', () => {
  it('все материалы: итог по типу, у «Материал не указан» его нет', () => {
    expect(demandRows(demand, false).map(r => r.label)).toEqual(['ПП', 'Итого: Пластики', 'Материал не указан'])
  })

  it('по ТПА: материалы станка, затем общий итог; ключи строк не повторяются', () => {
    const rows = demandRows(demand, true)

    expect(rows.map(r => r.label)).toEqual(['ТПА-1', 'ПП', 'Материал не указан',
      'Все ТПА', 'ПП', 'Итого: Пластики', 'Материал не указан'])
    expect(new Set(rows.map(r => r.key)).size).toBe(rows.length)
  })

  it('без потребности строк нет', () => {
    expect(demandRows({ ...demand, groups: [], imms: [] }, true)).toEqual([])
  })
})

describe('demandCell', () => {
  const [plastic, , unspecified] = demandRows(demand, false)

  it('дата — сумма смен, смена — своё значение, ноль — пусто', () => {
    const [first, second] = demandDates(columns)
    expect(demandCell(plastic, second)).toBe('2,5')
    expect(demandCell(plastic, second.shifts[1])).toBe('0,5')
    expect(demandCell(unspecified, first)).toBe('')
    expect(demandCell({ isHeader: true }, first)).toBe('')
  })
})
