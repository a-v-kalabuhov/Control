import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { immOptionsFor, parseReportFilters, reportFiltersQuery } from '../reportFilters'

const imms = [
  { id: '1', isActive: true },
  { id: '2', isActive: true },
  { id: '3', isActive: false }
]
const activeOnly = imms.slice(0, 2)
const defaultRange = ['2026-12-21', '2026-12-27']
const defaults = { dateRange: defaultRange, archive: 'exclude', immIds: ['1', '2'] }

beforeEach(() => {
  vi.useFakeTimers()
  vi.setSystemTime(new Date(2026, 11, 27, 12, 0))
})
afterEach(() => vi.useRealTimers())

describe('immOptionsFor', () => {
  it('отбирает ТПА по режиму архива', () => {
    expect(immOptionsFor(imms, 'exclude').map(i => i.id)).toEqual(['1', '2'])
    expect(immOptionsFor(imms, 'include').map(i => i.id)).toEqual(['1', '2', '3'])
    expect(immOptionsFor(imms, 'only').map(i => i.id)).toEqual(['3'])
  })
})

describe('parseReportFilters', () => {
  it('пустой адрес — значения по умолчанию', () => {
    expect(parseReportFilters({}, imms)).toEqual(defaults)
  })

  it('корректные значения берутся из адреса', () => {
    const query = { dateFrom: '2026-12-01', dateTo: '2026-12-05', archive: 'include', immIds: ['3', '1'] }
    expect(parseReportFilters(query, imms))
      .toEqual({ dateRange: ['2026-12-01', '2026-12-05'], archive: 'include', immIds: ['3', '1'] })
  })

  it('immIds строкой и списком', () => {
    expect(parseReportFilters({ immIds: '1' }, imms).immIds).toEqual(['1'])
    expect(parseReportFilters({ immIds: ['1', '2'] }, imms).immIds).toEqual(['1', '2'])
  })

  it('неизвестные и не подходящие режиму архива ТПА отбрасываются', () => {
    expect(parseReportFilters({ immIds: ['9', '3', '2'] }, imms).immIds).toEqual(['2'])
    expect(parseReportFilters({ immIds: ['9', '3'] }, imms).immIds).toEqual(['1', '2'])
  })

  it.each([
    [{ dateFrom: '2026-02-31', dateTo: '2026-03-05' }],
    [{ dateFrom: 'abc', dateTo: '2026-12-05' }],
    [{ dateFrom: 'Invalid Date', dateTo: 'Invalid Date' }],
    [{ dateFrom: '2026-12-01' }],
    [{ dateTo: '2026-12-05' }],
    [{ dateFrom: '2026-12-10', dateTo: '2026-12-05' }],
    [{ dateFrom: ['2026-12-01', '2026-12-02'], dateTo: '2026-12-05' }]
  ])('неверные даты %o — период по умолчанию целиком', (query) => {
    expect(parseReportFilters(query, imms).dateRange).toEqual(defaultRange)
  })

  it('неверный режим архива — exclude', () => {
    expect(parseReportFilters({ archive: 'xxx' }, imms).archive).toBe('exclude')
  })

  it.each(['only', 'include'])('archive=%s без архивных ТПА — exclude', (archive) => {
    expect(parseReportFilters({ archive }, activeOnly)).toEqual(defaults)
  })
})

describe('reportFiltersQuery', () => {
  it('выбраны все ТПА — immIds в адрес не попадает', () => {
    const query = reportFiltersQuery({ dateFrom: '2026-12-01', dateTo: '2026-12-05', archive: 'exclude', immIds: undefined })
    expect(query).toEqual({ dateFrom: '2026-12-01', dateTo: '2026-12-05', archive: 'exclude' })
    expect('immIds' in query).toBe(false)
  })

  it('чтение записанного возвращает исходные фильтры', () => {
    const query = reportFiltersQuery({ dateFrom: '2026-12-01', dateTo: '2026-12-05', archive: 'only', immIds: ['3'] })
    expect(parseReportFilters(query, imms))
      .toEqual({ dateRange: ['2026-12-01', '2026-12-05'], archive: 'only', immIds: ['3'] })
  })
})
