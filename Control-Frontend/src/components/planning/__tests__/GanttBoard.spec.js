// @vitest-environment jsdom
import { describe, it, expect } from 'vitest'
import { mount } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import GanttBoard from '../GanttBoard.vue'

const MIN = 60_000
const T0 = new Date(2026, 9, 15, 10, 0).getTime()
const at = (m) => new Date(T0 + m * MIN).toISOString()

function item(id, startMin) {
  return {
    task: { id, status: 'Planned', moldName: 'ПФ', immName: 'ТПА-1', planQuantity: 10, plannedSetupMinutes: 30 },
    productArticle: null,
    plan: { setupStart: at(startMin), setupEnd: at(startMin + 30), releaseEnd: at(startMin + 90), bufferEnd: at(startMin + 100) },
    fact: { setupStart: null, setupEnd: null, releaseEnd: null, forecastEnd: null },
    bufferRemainingSeconds: null, overdueNotStartedSeconds: null, setupLagSeconds: null
  }
}

const board = {
  rows: [
    { imm: { id: 'i1', name: 'ТПА-1', isActive: true }, tasks: [item('a', 0), item('b', 50)] },
    { imm: { id: 'i2', name: 'ТПА-2', isActive: false }, tasks: [item('c', 0)] }
  ]
}

const mountBoard = (props = {}) => mount(GanttBoard, {
  props: { ...props, board, from: new Date(T0 - 60 * MIN), to: new Date(T0 + 300 * MIN), now: new Date(T0 + 20 * MIN), ticks: [] },
  global: { plugins: [ElementPlus] }
})

describe('GanttBoard', () => {
  it('строки ТПА, архивный — с пометкой', () => {
    const w = mountBoard()
    expect(w.findAll('.gantt__row')).toHaveLength(2)
    expect(w.findAll('.gantt__row')[1].text()).toContain('в архиве')
  })

  it('пересекающиеся задания — на разных дорожках', () => {
    const pairs = mountBoard().findAll('.gantt__row')[0].findAll('.pair-lane')
    expect(pairs[0].attributes('style')).toContain('top: 0px')
    expect(pairs[1].attributes('style')).toContain('top: 44px')
  })

  it('у каждой дорожки — подписи «План» и «Факт» и свой фон', () => {
    const row = mountBoard().findAll('.gantt__row')[0]
    expect(row.findAll('[data-test="lane-kinds"]').map(k => k.text())).toEqual(['ПланФакт', 'ПланФакт'])
    expect(row.findAll('.lane-bg')).toHaveLength(2)
  })

  describe('конфликты', () => {
    const c = (id, fromMin, toMin, imms = ['i1', 'i1'], kind = 'Plan') => ({
      kind, resource: 'Imm', overlapStart: at(fromMin), overlapEnd: at(toMin), overlapSeconds: (toMin - fromMin) * 60,
      task: { id: `${id}1`, immId: imms[0] }, other: { id: `${id}2`, immId: imms[1] }
    })
    const early = c('e', -200, -100), inside = c('m', 0, 60), late = c('l', 400, 500)
    const icon = (w) => w.find('[data-test="conflict-icon"]')

    it('значок и стрелки — в сторону конфликтов вне периода', async () => {
      const w = mountBoard({ conflicts: [early, inside, late] })
      const [first, second] = w.findAll('.gantt__row')
      expect(second.find('[data-test="conflict-icon"]').exists()).toBe(false)

      await first.find('[data-test="conflict-earlier"]').trigger('click')
      await first.find('[data-test="conflict-later"]').trigger('click')
      await icon(first).trigger('click')
      expect(w.emitted('show-conflict')).toEqual([[early, 'i1'], [late, 'i1'], [inside, 'i1']])
    })

    it('конфликт виден в периоде — без стрелок; по ПФ значок у обоих ТПА', () => {
      const w = mountBoard({ conflicts: [c('m', 0, 60, ['i1', 'i2'])] })
      expect(w.findAll('[data-test="conflict-icon"]')).toHaveLength(2)
      expect(w.find('[data-test="conflict-earlier"]').exists()).toBe(false)
      expect(w.find('[data-test="conflict-later"]').exists()).toBe(false)
    })

    it('подсветка заданий конфликта и фокус на его ТПА', () => {
      const w = mountBoard({ highlightIds: ['a', 'b'], onlyImmIds: ['i1'] })
      expect(w.findAll('.gantt__row')).toHaveLength(1)
      expect(w.findAll('.pair--highlighted')).toHaveLength(2)
    })
  })

  it('линия «сейчас» внутри окна', () => {
    expect(mountBoard().find('.now-line').exists()).toBe(true)
  })

  it('select из пары пробрасывается наверх', async () => {
    const w = mountBoard()
    await w.find('.pair').trigger('click')
    expect(w.emitted('select')[0][0].id).toBe('a')
  })
})
