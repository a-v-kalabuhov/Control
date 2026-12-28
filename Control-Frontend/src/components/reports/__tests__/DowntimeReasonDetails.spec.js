// @vitest-environment jsdom
import { describe, it, expect, vi } from 'vitest'
import { mount, RouterLinkStub } from '@vue/test-utils'
import dayjs from 'dayjs'

const push = vi.fn()
vi.mock('vue-router', () => ({ useRouter: () => ({ push }) }))
const { default: DowntimeReasonDetails } = await import('../DowntimeReasonDetails.vue')

const reason = { reasonId: 'r1', reasonName: 'Нет материала', seconds: 1, eventCount: 1 }
const noReason = { reasonId: null, reasonName: null, seconds: 1, eventCount: 1 }
const event = (o = {}) => ({
  id: 'e1', startTime: '2026-12-20T19:10:00Z', endTime: '2026-12-21T00:40:00Z',
  seconds: 13200, operators: ['Иванов И. И.', 'Петров П. П.'], ...o
})
const details = (o = {}) => ({
  reasonId: 'r1', seconds: 51120, eventCount: 11,
  imms: [
    { immId: 'i1', immName: 'ТПА-03', isActive: true, seconds: 29160, eventCount: 5, events: [
      event(), event({ id: 'e2', endTime: null, seconds: 3900, operators: [] })
    ] },
    { immId: 'i2', immName: 'ТПА-07', isActive: false, seconds: 21960, eventCount: 6, events: [event({ id: 'e3' })] }
  ],
  ...o
})
const period = { dateFrom: '2026-12-21', dateTo: '2026-12-27' }
const mountDetails = (props = {}) => mount(DowntimeReasonDetails, {
  props: { reason, details: details(), period, ...props },
  global: { stubs: { RouterLink: RouterLinkStub } }
})
const toggles = (w) => w.findAll('[data-test="imm-toggle"]')
const time = (v) => dayjs(v).format('DD.MM HH:mm')

describe('DowntimeReasonDetails', () => {
  it('в заголовке числа из details, а не из reason', () => {
    expect(mountDetails().get('h3').text()).toBe('Нет материала — 14,2 ч · 11 простоев')
  })

  it('все ТПА раскрыты, клик по заголовку сворачивает только его', async () => {
    const w = mountDetails()
    expect(w.findAll('table')).toHaveLength(2)
    expect(toggles(w)[0].text()).toContain('ТПА-03 — 8,1 ч · 5 простоев')
    await toggles(w)[0].trigger('click')
    expect(w.findAll('table')).toHaveLength(1)
    expect(toggles(w).map(t => t.attributes('aria-expanded'))).toEqual(['false', 'true'])
    await toggles(w)[0].trigger('click')
    expect(w.findAll('table')).toHaveLength(2)
  })

  it('строки простоев: время, часть в периоде, литейщики, «Идёт», «Не назначен»', () => {
    const cells = mountDetails().findAll('table')[0].findAll('tbody tr')
      .map(tr => tr.findAll('td').map(td => td.text()))
    expect(cells[0]).toEqual([
      time('2026-12-20T19:10:00Z'), time('2026-12-21T00:40:00Z'), '3 ч 40 мин', 'Иванов И. И., Петров П. П.'
    ])
    expect(cells[1]).toEqual([time('2026-12-20T19:10:00Z'), 'Идёт', '1 ч 05 мин', 'Не назначен'])
  })

  it('архивный ТПА помечен, у «В периоде» есть подсказка', () => {
    const w = mountDetails()
    expect(toggles(w)[1].text()).toContain('ТПА-07 (архив)')
    expect(toggles(w)[0].text()).not.toContain('(архив)')
    const th = w.findAll('th').find(t => t.text() === 'В периоде')
    expect(th.attributes('title'))
      .toBe('Часть простоя внутри периода. Время, занятое другой записью журнала, не повторяется')
  })

  it('строка открывает журнал на сутках начала простоя — кликом и с клавиатуры', async () => {
    const row = mountDetails().findAll('[data-test="downtime-row"]')[0]
    const day = dayjs('2026-12-20T19:10:00Z').format('YYYY-MM-DD')
    const link = { path: '/downtimes', query: { dateFrom: day, dateTo: day, immId: 'i1', eventId: 'e1' } }
    await row.trigger('click')
    await row.trigger('keydown.enter')
    expect(push.mock.calls).toEqual([[link], [link]])
    expect(row.attributes('tabindex')).toBe('0')
  })

  it('пустые детали — пояснение', () => {
    const w = mountDetails({ details: details({ seconds: 0, eventCount: 0, imms: [] }) })
    expect(w.text()).toContain('Простоев с этой причиной больше нет. Нажмите «Сформировать», чтобы обновить отчёт')
  })

  it('без причины у каждого ТПА ссылка в журнал', () => {
    const w = mountDetails({ reason: noReason, details: details({ reasonId: null }) })
    const links = w.findAllComponents(RouterLinkStub)
    expect(links.map(l => l.text())).toEqual(['Открыть в журнале', 'Открыть в журнале'])
    expect(links.map(l => l.props('to'))).toEqual(['i1', 'i2'].map(immId => ({
      path: '/downtimes', query: { ...period, immId, withoutReason: 'true' }
    })))
  })

  it('у причины ссылки в журнал нет', () => {
    expect(mountDetails().findAllComponents(RouterLinkStub)).toHaveLength(0)
  })
})
