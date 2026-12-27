// @vitest-environment jsdom
import { describe, expect, it } from 'vitest'
import router from '../index'

// BL-43: Observer смотрит отчёты, журналы и мониторинг, но не инструменты правки
const roles = (path) => router.resolve(path).meta.roles

describe('маршруты наблюдателя', () => {
  it.each([
    '/', '/monitoring', '/orders', '/tasks', '/planning/gantt', '/planning/material-demand', '/downtimes', '/unplanned-runs',
    '/reports', '/reports/daily', '/reports/equipment', '/reports/assets', '/reports/materials', '/reports/downtimes',
    '/dictionary/shifts'
  ])('%s открыт', path => {
    expect(roles(path)).toContain('Observer')
  })

  it.each([
    '/planning/shift-work-plan', '/planning/shift-plan', '/settings', '/dictionary/imm', '/dictionary/molds',
    '/dictionary/product-types', '/dictionary/plastics', '/dictionary/colorants', '/dictionary/personnel',
    '/dictionary/downtime-reasons', '/admin/templates', '/admin/telemetry'
  ])('%s закрыт', path => {
    expect(roles(path)).not.toContain('Observer')
  })

  it.each(['Adjuster', 'Operator', 'ShiftLead'])('отчёт по причинам простоев закрыт для %s', role => {
    expect(roles('/reports/downtimes')).not.toContain(role)
  })
})
