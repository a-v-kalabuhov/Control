// @vitest-environment jsdom
import { describe, it, expect } from 'vitest'
import { mount } from '@vue/test-utils'
import DowntimeReasonBars from '../DowntimeReasonBars.vue'

const reasons = [
  { reasonId: 'r1', reasonName: 'Нет материала', seconds: 51120, eventCount: 11 },
  { reasonId: null, reasonName: null, seconds: 25560, eventCount: 38 },
  { reasonId: 'r2', reasonName: 'Поломка ПФ', seconds: 12780, eventCount: 4 }
]
const mountBars = (props = {}) => mount(DowntimeReasonBars, { props: { reasons, activeKey: null, ...props } })
const rows = (w) => w.findAll('button')

describe('DowntimeReasonBars', () => {
  it('строки в порядке reasons, с подписями часов и числа простоев', () => {
    const texts = rows(mountBars()).map(r => r.text())
    expect(texts).toHaveLength(3)
    expect(texts[0]).toContain('Нет материала')
    expect(texts[0]).toContain('14,2 ч · 11 простоев')
    expect(texts[1]).toContain('Причина не указана')
    expect(texts[1]).toContain('7,1 ч · 38 простоев')
    expect(texts[2]).toContain('Поломка ПФ')
  })

  it('доля причины — от общего времени простоев', () => {
    expect(mountBars().findAll('[data-test="reason-share"]').map(s => s.text())).toEqual(['57,1%', '28,6%', '14,3%'])
  })

  it('ширина полосы — относительно самой длинной причины', () => {
    const bars = mountBars().findAll('[data-test^="bar"]')
    expect(bars.map(b => b.element.style.width)).toEqual(['100%', '50%', '25%'])
  })

  it('полоса без причины серая, остальные одного цвета', () => {
    const w = mountBars()
    const none = w.get('[data-test="bar-none"]')
    const colored = w.findAll('[data-test="bar"]')
    expect(colored).toHaveLength(2)
    expect(colored[0].classes()).toEqual(colored[1].classes())
    expect(none.classes()).not.toEqual(colored[0].classes())
    expect(none.classes()).toContain('bg-gray-400')
  })

  it('клик по полосе и по названию даёт select с причиной', async () => {
    const w = mountBars()
    await w.findAll('[data-test="bar"]')[0].trigger('click')
    await w.findAll('[data-test="reason-name"]')[1].trigger('click')
    expect(w.emitted('select')).toEqual([[reasons[0]], [reasons[1]]])
  })

  it('открытая причина отмечена aria-expanded', () => {
    expect(rows(mountBars({ activeKey: 'none' })).map(r => r.attributes('aria-expanded')))
      .toEqual(['false', 'true', 'false'])
  })
})
