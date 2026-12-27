import { describe, expect, it } from 'vitest'
import dayjs from 'dayjs'
import {
  assignmentEndLabel,
  canFinishAssignment,
  defaultAssignStart,
  defaultFinishAt,
  deleteConfirmLines
} from '../staffingTimes'

const at = time => `2026-11-08T${time}:00Z`
const ms = time => Date.parse(at(time))
const shift = { startAtUtc: at('08:00'), endAtUtc: at('20:00'), state: 'Current' }
const NOW = ms('12:00')
const nowIso = new Date(NOW).toISOString()
const row = (unassignedAt = null, extra = {}) => ({ unassignedAt, isWorkIntervalEmpty: false, ...extra })

describe('defaultAssignStart', () => {
  it.each([
    ['записей нет', [], NOW, shift.startAtUtc],
    ['одна завершена, доли секунды сохраняются', [row('2026-11-08T10:15:30.123456Z')], NOW,
      '2026-11-08T10:15:30.123456Z'],
    ['берётся самое позднее окончание', [row(at('11:00')), row(at('10:00'))], NOW, at('11:00')],
    ['сравниваются моменты, а не строки', [row('2026-11-08T13:00:00+03:00'), row(at('11:00'))], NOW, at('11:00')],
    ['одна завершена, вторая открыта', [row(at('10:00')), row()], NOW, nowIso],
    ['одна открыта', [row()], NOW, nowIso],
    ['одна открыта в будущей смене', [row()], ms('07:00'), shift.startAtUtc],
    ['заданное окончание в будущей смене', [row(at('15:00'))], ms('07:00'), at('15:00')],
    ['одна открыта в завершённой смене', [row()], ms('21:00'), shift.startAtUtc],
    ['окончание равно концу смены', [row(shift.endAtUtc)], NOW, nowIso],
    ['только нулевой интервал', [row(at('11:00'), { isWorkIntervalEmpty: true })], NOW, shift.startAtUtc],
    ['нулевой интервал не учитывается',
      [row(at('11:00'), { isWorkIntervalEmpty: true }), row(at('10:00'))], NOW, at('10:00')]
  ])('%s', (_, assignments, nowMs, expected) => {
    expect(defaultAssignStart(shift, assignments, nowMs)).toBe(expected)
  })
})

describe('defaultFinishAt', () => {
  it('в идущей смене подставляет текущее время', () => {
    expect(defaultFinishAt(shift, NOW)).toBe('2026-11-08T12:00:00.000Z')
  })

  it.each(['20:00', '21:00'])('в %s при устаревшем state Current подставляет конец смены', time => {
    expect(defaultFinishAt(shift, ms(time))).toBe(shift.endAtUtc)
  })
})

describe('canFinishAssignment', () => {
  it.each([['09:00', true], ['12:00', true], ['13:00', false]])(
    'открытая запись с началом %s: %s', (start, expected) => {
      expect(canFinishAssignment(row(null, { workStart: at(start) }), NOW)).toBe(expected)
    })

  it.each(['10:00', '15:00'])('запись с окончанием %s не завершается', end => {
    expect(canFinishAssignment(row(at(end), { workStart: at('09:00') }), NOW)).toBe(false)
  })
})

describe('assignmentEndLabel', () => {
  it.each([['10:00', 'Завершил работу'], ['12:00', 'Завершил работу'], ['15:00', 'Работает до']])(
    'окончание %s: %s', (end, expected) => {
      expect(assignmentEndLabel(row(at(end)), NOW)).toBe(expected)
    })
})

describe('deleteConfirmLines', () => {
  const format = value => dayjs(value).format('DD.MM.YYYY HH:mm')
  const assignment = { operatorName: 'Петров П.', assignedAt: at('09:00'), unassignedAt: at('12:00') }

  it('называет литейщика и обе границы', () => {
    expect(deleteConfirmLines(assignment)).toEqual([
      'Удалить запись о работе:',
      `Петров П. - с ${format(at('09:00'))} до ${format(at('12:00'))}?`
    ])
  })

  it('без окончания не пишет «до»', () => {
    expect(deleteConfirmLines({ ...assignment, unassignedAt: null })).toEqual([
      'Удалить запись о работе:',
      `Петров П. - с ${format(at('09:00'))}?`
    ])
  })
})
