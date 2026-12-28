import { describe, it, expect } from 'vitest'
import {
  formatKg, formatPercent, formatGramsPerPart, formatPieces,
  materialLabel, deviationRows, warningText, warningsTitle, taskLabel
} from '../materialReport'

// toLocaleString разделяет разряды неразрывным пробелом
const plain = (s) => s.replace(/[\u00a0\u202f]/g, ' ')

describe('форматы чисел', () => {
  it('кг — из граммов, один знак, минус U+2212', () => {
    expect(plain(formatKg(760200))).toBe('760,2')
    expect(plain(formatKg(1000000))).toBe('1 000,0')
    expect(formatKg(-239800, { signed: true })).toBe('\u2212239,8')
    expect(formatKg(60200, { signed: true })).toBe('+60,2')
  })

  it('ноль после округления — без знака', () => {
    expect(formatKg(-40, { signed: true })).toBe('0,0')
    expect(formatKg(-40)).toBe('0,0')
    expect(plain(formatPercent(0.04))).toBe('0,0 %')
  })

  it('проценты со знаком, г/дет. и штуки', () => {
    expect(plain(formatPercent(8.6))).toBe('+8,6 %')
    expect(plain(formatPercent(-24))).toBe('\u221224,0 %')
    expect(plain(formatGramsPerPart(108.6))).toBe('108,6')
    expect(plain(formatPieces(10000))).toBe('10 000')
  })

  it('нет значения — прочерк', () => {
    for (const format of [formatKg, formatPercent, formatGramsPerPart, formatPieces]) {
      expect(format(null)).toBe('—')
      expect(format(undefined)).toBe('—')
    }
  })
})

describe('подписи', () => {
  it('задание: ТПА и даты выпуска', () => {
    expect(taskLabel({ immName: 'ТПА-3', releaseFrom: '2026-12-01', releaseTo: '2026-12-03' }))
      .toBe('Задание, ТПА-3, 01.12–03.12')
    expect(taskLabel({ immName: 'ТПА-3', releaseFrom: '2026-12-01', releaseTo: '2026-12-01' }))
      .toBe('Задание, ТПА-3, 01.12')
  })

  it('архивный материал помечен', () => {
    expect(materialLabel({ name: 'ПП', isActive: false })).toBe('ПП (архив)')
    expect(materialLabel({ name: 'ПП', isActive: true })).toBe('ПП')
  })
})

const numbers = {
  planQuantity: 10000, factQuantity: 7000, normGramsPerPart: 100, factGramsPerPart: 108.6,
  overrunGrams: 60200, overrunPercent: 8.6
}
const material = (materialId, name) => ({
  materialId, name, article: `A-${materialId}`, isActive: true, overrunGrams: 60200, overrunPercent: 8.6,
  products: [{
    productId: 'p1', productFullArticle: 'Крышка 12.0', ...numbers,
    tasks: [{
      taskId: 't1', immName: 'ТПА-3', releaseFrom: '2026-12-01', releaseTo: '2026-12-03',
      hasManualOutput: false, automaticQuantity: 7000, ...numbers
    }]
  }]
})

describe('deviationRows', () => {
  it('дерево «материал → изделие → задание»', () => {
    const [row] = deviationRows([material('m1', 'ПП Бален')])

    expect(row).toMatchObject({ level: 'material', label: 'ПП Бален', article: 'A-m1', overrunGrams: 60200 })
    expect(row.planQuantity).toBeUndefined()
    const product = row.children[0]
    expect(product).toMatchObject({ level: 'product', label: 'Крышка 12.0', planQuantity: 10000 })
    expect(product.children[0]).toMatchObject({
      level: 'task', label: 'Задание, ТПА-3, 01.12–03.12', taskId: 't1', factQuantity: 7000
    })
  })

  it('ключи уникальны, когда задание стоит под пластиком и красителем', () => {
    const rows = deviationRows([material('m1', 'ПП'), material('m2', 'Краситель'), material(null, 'Материал не указан')])
    const keys = []
    const walk = (list) => list.forEach(r => { keys.push(r.key); walk(r.children ?? []) })
    walk(rows)

    expect(keys).toHaveLength(9)
    expect(new Set(keys).size).toBe(9)
  })

  it('пустой список — одна строка empty', () => {
    const rows = deviationRows([])
    expect(rows).toHaveLength(1)
    expect(rows[0].level).toBe('empty')
  })
})

describe('warningsTitle', () => {
  it('считает предупреждения по видам', () => {
    expect(warningsTitle([{ kind: 'noRecipe' }, { kind: 'overdueNotIssued' }, { kind: 'noRecipe' }]))
      .toBe('Предупреждения (3): нет рецепта — 2, задание не выдано — 1')
  })
})

describe('warningText', () => {
  it('те же тексты, что в Excel', () => {
    expect(warningText({ kind: 'noRecipe' }))
      .toBe('Нет рецепта: масса отнесена к строке «Материал не указан»')
    expect(warningText({ kind: 'plasticSumBelow100' }))
      .toBe('Сумма пластиков меньше 100 %: остаток отнесён к строке «Материал не указан»')
    expect(warningText({ kind: 'plasticSumAbove100' }))
      .toBe('Сумма пластиков больше 100 %: доли уменьшены до 100 %')
    expect(plain(warningText({
      kind: 'closedOutputMismatch', shiftDate: '2026-12-02', shiftNumber: 2, reportQuantity: 7000, cyclesQuantity: 6500
    }))).toBe('Смена 02.12.2026 № 2: привязка циклов изменилась после закрытия. '
      + 'В рапорте 7 000 шт, по циклам 6 500 шт. В отчёте число из рапорта')
  })
})
