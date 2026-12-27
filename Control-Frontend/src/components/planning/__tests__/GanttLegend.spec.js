// @vitest-environment jsdom
import { describe, it, expect } from 'vitest'
import { mount } from '@vue/test-utils'
import GanttLegend from '../GanttLegend.vue'
import { GANTT_STATUS_COLORS } from '@/utils/planningBoard'
import { TASK_STATUS_LABELS } from '@/constants/taskStatus'

const items = (w) => w.findAll('[data-test="legend-item"]')

describe('GanttLegend', () => {
  it('показывает каждый статус его цветом на диаграмме', () => {
    const w = mount(GanttLegend)
    for (const [status, color] of Object.entries(GANTT_STATUS_COLORS)) {
      const item = items(w).find(i => i.text() === TASK_STATUS_LABELS[status])
      expect(item, status).toBeTruthy()
      expect(item.find('.legend__swatch').element.style.getPropertyValue('--c')).toBe(color)
    }
  })

  it.each([
    'seg--plan-setup', 'seg--plan-release', 'seg--plan-buffer',
    'seg--fact-setup', 'seg--fact-release', 'seg--fact-forecast', 'seg--fact-remaining', 'seg--fact-overrun',
    'pair--conflict-plan', 'pair--conflict-deviation'
  ])('расшифровывает обозначение %s', (cls) => {
    expect(mount(GanttLegend).find(`.${cls}`).exists()).toBe(true)
  })

  it('расшифровывает линию текущего времени', () => {
    expect(items(mount(GanttLegend)).map(i => i.text())).toContain('текущее время')
  })
})
