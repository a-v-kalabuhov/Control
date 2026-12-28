import { describe, it, expect } from 'vitest'
import { conflictKey, nearestOnSide, nextConflict, conflictSide, conflictsOf, worstKind, otherSide, taskRefLabel, conflictLine, resourceLabel, CONFLICT_KIND_COLORS } from '../planConflicts'

const ref = (id, extra = {}) => ({ id, immName: `ТПА-${id}`, moldName: `ПФ-${id}`, productArticle: `A${id}.0`, ...extra })
const conflict = (kind, resource, a, b, overlapSeconds = 4800) => ({ kind, resource, task: ref(a), other: ref(b), overlapSeconds })

describe('planConflicts utils', () => {
  it('conflictsOf — пары с заданием с любой стороны', () => {
    const items = [conflict('Plan', 'Imm', '1', '2'), conflict('Deviation', 'Mold', '3', '1'), conflict('Plan', 'Imm', '4', '5')]
    expect(conflictsOf(items, '1')).toHaveLength(2)
    expect(conflictsOf(items, '9')).toEqual([])
  })

  it('worstKind — конфликт плана важнее отклонения', () => {
    expect(worstKind([conflict('Deviation', 'Imm', '1', '2'), conflict('Plan', 'Imm', '1', '3')])).toBe('Plan')
    expect(worstKind([conflict('Deviation', 'Imm', '1', '2')])).toBe('Deviation')
    expect(worstKind([])).toBeNull()
  })

  it('otherSide — вторая сторона пары', () => {
    const c = conflict('Plan', 'Imm', '1', '2')
    expect(otherSide(c, '1').id).toBe('2')
    expect(otherSide(c, '2').id).toBe('1')
  })

  it('taskRefLabel — артикул · ПФ · ТПА', () => {
    expect(taskRefLabel(ref('1'))).toBe('A1.0 · ПФ-1 · ТПА-1')
  })

  it('conflictLine — вид, ресурс, другое задание, пересечение', () => {
    expect(conflictLine(conflict('Plan', 'Imm', '1', '2'), '1'))
      .toBe('Конфликт плана по ТПА с «A2.0 · ПФ-2 · ТПА-2», пересечение 1ч 20м')
    expect(conflictLine(conflict('Deviation', 'Mold', '1', '2', 1800), '2'))
      .toBe('Конфликт отклонения по ПФ «ПФ-1» с «A1.0 · ПФ-1 · ТПА-1», пересечение 30м')
  })

  it('общие ТПА и ПФ — один конфликт с обоими ресурсами', () => {
    const c = conflict('Deviation', 'ImmAndMold', '1', '2', 1800)
    expect(resourceLabel(c)).toBe('ТПА-1, ПФ-1')
    expect(conflictLine(c, '1'))
      .toBe('Конфликт отклонения по ТПА и ПФ «ПФ-1» с «A2.0 · ПФ-2 · ТПА-2», пересечение 30м')
  })

  it('цвета видов', () => {
    expect(CONFLICT_KIND_COLORS).toEqual({ Plan: '#dc2626', Deviation: '#ea580c' })
  })
})

describe('перемещение к конфликту', () => {
  const at = (h) => new Date(2026, 9, 15, h)
  const c = (id, a, b) => ({ resource: 'Imm', task: { id }, other: { id: 'x' }, overlapStart: at(a).toISOString(), overlapEnd: at(b).toISOString() })
  const c1 = c('1', 1, 2), c2 = c('2', 5, 7), c3 = c('3', 12, 13), c4 = c('4', 20, 21)
  const all = [c4, c2, c1, c3]

  it('conflictKey не зависит от порядка сторон', () => {
    expect(conflictKey(c1)).toBe(conflictKey({ ...c1, task: c1.other, other: c1.task }))
  })
  it('conflictKey не зависит от ресурса: он может смениться при обновлении', () => {
    expect(conflictKey(c1)).toBe(conflictKey({ ...c1, resource: 'ImmAndMold' }))
  })
  it('conflictSide — раньше, виден (в том числе частично), позже', () => {
    expect([c1, c2, c3].map(x => conflictSide(x, at(6), at(10)))).toEqual([-1, 0, 1])
  })
  it('nearestOnSide — ближайший к периоду', () => {
    expect(nearestOnSide(all, at(8), at(10), -1)).toBe(c2)
    expect(nearestOnSide(all, at(8), at(10), 1)).toBe(c3)
    expect(nearestOnSide([c1], at(8), at(10), 1)).toBeNull()
  })
  it('nextConflict — видимый, иначе ближайший; повторно — следующий по кругу', () => {
    expect(nextConflict(all, null, at(6), at(10))).toBe(c2)
    expect(nextConflict(all, null, at(8), at(10))).toBe(c2)
    expect(nextConflict(all, null, at(10), at(11))).toBe(c3)
    expect(nextConflict(all, conflictKey(c3), at(10), at(11))).toBe(c4)
    expect(nextConflict(all, conflictKey(c4), at(10), at(11))).toBe(c1)
  })
})
