import { describe, it, expect } from 'vitest'
import { coverageLabel, filterGroups, orderGroups, orderMarks, orderTitle, orderWarnings, percentLabel, placeLabels } from '../ordersBoard'

const from = new Date('2026-12-20T00:00:00Z')
const to = new Date('2026-12-30T00:00:00Z')
const order = (over = {}) => ({
  id: 'o1', number: 'З-1', orderDate: '2026-12-01', dueDate: '2026-12-25', dueAt: '2026-12-25T00:00:00Z',
  quantity: 1000, coveredQuantity: 1000, shortageQuantity: 0, lateSeconds: null, tasks: [], ...over
})
const end = (taskId, endAt, over = {}) =>
  ({ taskId, endAt, planPercent: 30, factPercent: null, totalPercent: 70, isLate: false, ...over })

describe('ordersBoard', () => {
  it('процент округляется вниз, малая доля видна', () => {
    expect([0, 0.4, 28.9, 99.7, 100].map(percentLabel)).toEqual(['0 %', '<1 %', '28 %', '99 %', '100 %'])
  })

  it('пучки: строки ТПА заказа, повтор ТПА, заказ без заданий, «без заказа» последним', () => {
    const t = (id, orderId) => ({ task: { id, orderId } })
    const board = { rows: [
      { imm: { id: 'i1' }, tasks: [t('a', 'o1'), t('b', 'o2')] },
      { imm: { id: 'i2' }, tasks: [t('c', null)] },
      { imm: { id: 'i3' }, tasks: [] }
    ] }
    const groups = orderGroups(board, [order(), order({ id: 'o2' }), order({ id: 'o3' })])
    expect(groups.map(g => [g.orderId, g.rows.map(r => r.imm.id)]))
      .toEqual([['o1', ['i1']], ['o2', ['i1']], ['o3', []], [null, ['i2']]])
  })

  it('фильтр: по статусу заказа; отменённые и «без заказа» — только во «Все»', () => {
    const groups = [...['Active', 'Completed', 'Cancelled'].map(status => ({ key: status, order: { status } })), { key: 'none', order: null }]
    const keys = (f) => filterGroups(groups, f).map(g => g.key)
    expect(keys('active')).toEqual(['Active'])
    expect(keys('completed')).toEqual(['Completed'])
    expect(keys('all')).toEqual(['Active', 'Completed', 'Cancelled', 'none'])
  })

  it('отметки: доля и итог, у завершённого — план и факт; вне окна не рисуются', () => {
    const marks = orderMarks(order({ tasks: [
      end('old', '2026-12-19T00:00:00Z'),
      end('done', '2026-12-21T00:00:00Z', { factPercent: 28 }),
      end('next', '2026-12-26T00:00:00Z', { totalPercent: 100, isLate: true })
    ] }), from, to)
    expect(marks.map(m => [m.key, m.text, m.late])).toEqual([
      ['done', 'план 30 %, факт 28 % · всего 70 %', false],
      ['next', '30 % · всего 100 %', true],
      ['due', 'срок 25.12.2026', false]
    ])
    expect(marks[0].pct).toBeCloseTo(10)
    expect(orderMarks(null, from, to)).toEqual([])
  })

  it('близкие подписи — на разных уровнях, у правого края — слева от линии', () => {
    const m = (pct) => ({ pct, text: '30 % · всего 70 %' })
    const [a, b, c, d] = placeLabels([m(10), m(11), m(60), m(99)], 1000)
    expect([a.level, b.level, c.level]).toEqual([0, 1, 0])
    expect([a.flipped, d.flipped]).toEqual([false, true])
  })

  it('предупреждения: нехватка и выход за срок отдельными строками', () => {
    const list = orderWarnings([
      order(),
      order({ id: 'o2', shortageQuantity: 300, lateSeconds: 60, tasks: [end('t', '2026-12-26T00:00:00Z')] }),
      order({ id: 'o3', shortageQuantity: 1000 })
    ])
    expect(list.map(w => [w.order.id, w.kind])).toEqual([
      ['o2', 'Не хватает заданий'], ['o2', 'Выход за срок'], ['o3', 'Не хватает заданий']])
    expect(list[0].details).toContain('300')
    expect(list[2].details).toBe('Нет заданий')
  })

  it('заголовок и покрытие заказа', () => {
    expect(orderTitle(order())).toBe('№ З-1 от 01.12.2026')
    expect(orderTitle(order({ orderDate: null }))).toBe('№ З-1')
    expect(coverageLabel(order({ coveredQuantity: 700, quantity: 1000 }))).toMatch(/^Покрыто 70 % из/)
  })
})
