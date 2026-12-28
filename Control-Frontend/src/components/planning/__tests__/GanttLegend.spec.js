// @vitest-environment jsdom
import { describe, it, expect, afterEach } from 'vitest'
import { mount } from '@vue/test-utils'
import GanttLegend from '../GanttLegend.vue'
import { TASK_STATUS_LABELS, TASK_STATUS_HEX } from '@/constants/taskStatus'

const items = (w) => w.findAll('[data-test="legend-item"]')

describe('GanttLegend', () => {
  afterEach(() => {
    document.cookie = 'gantt_legend_collapsed_v1=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/'
  })

  it('сворачивается и разворачивается, выбор сохраняется до следующего открытия', async () => {
    const w = mount(GanttLegend)
    const toggle = w.find('[data-test="legend-toggle"]')
    expect(toggle.attributes('aria-expanded')).toBe('true')

    await toggle.trigger('click')
    expect(items(w)).toHaveLength(0)
    expect(toggle.attributes('aria-expanded')).toBe('false')

    const reopened = mount(GanttLegend)
    expect(items(reopened)).toHaveLength(0)
    await reopened.find('[data-test="legend-toggle"]').trigger('click')
    expect(items(reopened).length).toBeGreaterThan(0)
    expect(items(mount(GanttLegend)).length).toBeGreaterThan(0)
  })

  it('показывает каждый статус его цветом на диаграмме', () => {
    const w = mount(GanttLegend)
    for (const [status, color] of Object.entries(TASK_STATUS_HEX)) {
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

  it('обозначения заказа — только в режиме «По заказам»', () => {
    const marks = ['.due-mark', '.end-mark', '.pair--muted']
    const orders = mount(GanttLegend, { props: { orders: true } })
    const imm = mount(GanttLegend)
    for (const m of marks) {
      expect(orders.find(m).exists(), m).toBe(true)
      expect(imm.find(m).exists(), m).toBe(false)
    }
  })

  it('расшифровывает линию текущего времени', () => {
    expect(items(mount(GanttLegend)).map(i => i.text())).toContain('текущее время')
  })
})
