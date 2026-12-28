// @vitest-environment jsdom
import { describe, it, expect, vi, afterEach, beforeEach } from 'vitest'
import { mount, flushPromises, RouterLinkStub } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import dayjs from 'dayjs'
import utc from 'dayjs/plugin/utc'
import timezone from 'dayjs/plugin/timezone'

const push = vi.fn()
vi.mock('vue-router', () => ({ useRouter: () => ({ push }) }))
const { default: StatusTimelineTable } = await import('../StatusTimelineTable.vue')

dayjs.extend(utc)
dayjs.extend(timezone)

const iso = (s) => dayjs(`2026-10-01 ${s}`).toISOString()
const seg = (type, from, to) => ({ type, start: iso(from), end: iso(to) })

async function mountTable(data, periodStart = iso('08:00'), periodEnd = iso('16:00'), timeZone = dayjs.tz.guess()) {
  const w = mount(StatusTimelineTable, {
    props: { data, periodStart, periodEnd, timeZone },
    global: { plugins: [ElementPlus], stubs: { RouterLink: RouterLinkStub } }
  })
  await flushPromises()
  return w
}

describe('StatusTimelineTable', () => {
  afterEach(() => vi.useRealTimers())

  it('группа на каждый ТПА со сводкой ненулевых состояний', async () => {
    const w = await mountTable([
      { immId: 'a', immName: 'ТПА-1', timeline: [seg('Setup', '07:30', '08:30'), seg('Production', '08:30', '16:30')] },
      { immId: 'b', immName: 'ТПА-2', timeline: [seg('NoTask', '08:00', '16:00')] }
    ])

    const groups = w.findAll('[data-test="imm-group"]')
    expect(groups).toHaveLength(2)
    expect(groups[0].text()).toContain('ТПА-1')
    const summary = groups[0].findAll('[data-test="summary-item"]').map(s => s.text())
    expect(summary).toEqual(['Работа 7:30:00', 'Наладка 0:30:00'])
  })

  it('строки: состояние, начало, конец, длительность — в пределах периода', async () => {
    const w = await mountTable([
      { immId: 'a', immName: 'ТПА-1', timeline: [seg('Setup', '07:30', '08:30'), seg('Production', '08:30', '16:30')] }
    ])

    const text = w.find('[data-test="imm-group"] .el-table').text()
    expect(text).toContain('Наладка')
    expect(text).toContain('08:00:00')
    expect(text).toContain('08:30:00')
    expect(text).toContain('0:30:00')
    expect(text).toContain('16:00:00')
    // по ячейкам: в сплошном тексте «16:00:00» + «7:30:00» дают ложное «07:30:00»
    const cells = w.findAll('[data-test="imm-group"] .el-table td').map(c => c.text())
    expect(cells).not.toContain('07:30:00')
  })

  it('время строк — в поясе завода', async () => {
    const w = await mountTable(
      [{ immId: 'a', immName: 'ТПА-1', timeline: [{ type: 'Production', start: '2026-10-01T05:00:00Z', end: '2026-10-01T06:00:00Z' }] }],
      '2026-09-30T19:00:00Z', '2026-10-01T19:00:00Z', 'Asia/Yekaterinburg')

    const cells = w.findAll('[data-test="imm-group"] .el-table td').map(c => c.text())
    expect(cells.slice(1, 3)).toEqual(['10:00:00', '11:00:00'])
  })

  it('причина — только у простоя; без причины — «Причина не указана»', async () => {
    const w = await mountTable([{
      immId: 'a', immName: 'ТПА-1', timeline: [
        seg('Production', '08:00', '09:00'),
        { ...seg('Downtime', '09:00', '10:00'), reasonName: 'Нет сырья' },
        { ...seg('Downtime', '10:00', '16:00'), reasonName: null }
      ]
    }])

    expect(w.find('.el-table__header').text()).toContain('Причина')
    expect(w.findAll('[data-test="row-reason"]').map(c => c.text())).toEqual(['', 'Нет сырья', 'Причина не указана'])
  })

  it('строка простоя открывает журнал на его отрезке, остальные строки не кликабельны', async () => {
    const w = await mountTable([
      { immId: 'a', immName: 'ТПА-1', timeline: [seg('Production', '08:00', '09:00'), seg('Downtime', '09:00', '16:00')] }
    ])
    const link = {
      path: '/downtimes',
      query: { dateFrom: '2026-10-01', dateTo: '2026-10-01', immId: 'a', spanFrom: iso('09:00'), spanTo: iso('16:00') }
    }
    const rows = w.findAll('tr.el-table__row')
    await rows[0].trigger('click')
    expect(push).not.toHaveBeenCalled()
    await rows[1].trigger('click')
    expect(push).toHaveBeenCalledWith(link)
    expect(w.findAllComponents(RouterLinkStub).map(l => l.props('to'))).toEqual([link])
  })

  it('идущий период: конец последнего сегмента — «сейчас»', async () => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(dayjs('2026-10-01 10:00').toDate())
    const w = await mountTable([
      { immId: 'a', immName: 'ТПА-1', timeline: [seg('Production', '08:00', '10:00')] }
    ])

    expect(w.findAll('[data-test="row-end"]').at(-1).text()).toBe('сейчас')
  })

  it('ТПА без сегментов в периоде — «Нет данных за период»', async () => {
    const w = await mountTable([{ immId: 'a', immName: 'ТПА-1', timeline: [] }])

    expect(w.find('[data-test="no-data"]').text()).toBe('Нет данных за период')
  })
})

describe('StatusTimelineTable.focusEpisode', () => {
  const data = [
    { immId: 'a', immName: 'ТПА-1', timeline: [seg('Setup', '08:00', '08:30'), seg('Production', '08:30', '16:00')] },
    { immId: 'b', immName: 'ТПА-2', timeline: [seg('NoTask', '08:00', '16:00')] }
  ]
  const ms = (s) => dayjs(`2026-10-01 ${s}`).valueOf()
  let scrollSpy
  beforeEach(() => { scrollSpy = vi.fn(); Element.prototype.scrollIntoView = scrollSpy })

  it('раскрывает свёрнутую группу, подсвечивает строку эпизода и прокручивает к ней', async () => {
    const w = await mountTable(data)
    await w.findComponent({ name: 'ElCollapse' }).vm.$emit('update:modelValue', ['b'])
    await flushPromises()

    const ok = await w.vm.focusEpisode('a', ms('09:00'), ms('09:30'))
    await flushPromises()

    expect(ok).toBe(true)
    expect(w.findComponent({ name: 'ElCollapse' }).props('modelValue')).toContain('a')
    const rows = w.findAll('[data-test="imm-group"]')[0].findAll('tr.el-table__row')
    expect(rows[1].classes()).toContain('current-row')
    expect(rows[0].classes()).not.toContain('current-row')
    expect(scrollSpy).toHaveBeenCalledWith({ block: 'center', behavior: 'smooth' })
  })

  it('новый фокус снимает подсветку в другой группе', async () => {
    const w = await mountTable(data)
    await w.vm.focusEpisode('a', ms('08:00'), ms('08:10'))
    await w.vm.focusEpisode('b', ms('09:00'), ms('09:10'))
    await flushPromises()

    expect(w.findAll('[data-test="imm-group"]')[0].findAll('tr.current-row')).toHaveLength(0)
    expect(w.findAll('[data-test="imm-group"]')[1].findAll('tr.current-row')).toHaveLength(1)
  })

  it('эпизода нет (вне периода / неизвестный ТПА) → false, без прокрутки', async () => {
    const w = await mountTable(data)
    expect(await w.vm.focusEpisode('a', ms('07:30'), ms('08:00'))).toBe(false)
    expect(await w.vm.focusEpisode('zzz', ms('09:00'), ms('09:10'))).toBe(false)
    expect(scrollSpy).not.toHaveBeenCalled()
  })
})
