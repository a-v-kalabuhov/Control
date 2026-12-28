// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount } from '@vue/test-utils'
import { REPORT_STATUS, REPORT_STATUS_KEYS } from '@/constants/effectiveStatus'

const chartMock = vi.hoisted(() => ({
  setOption: vi.fn(), resize: vi.fn(), dispose: vi.fn(), dispatchAction: vi.fn(), on: vi.fn()
}))

vi.mock('echarts', () => ({
  init: () => chartMock,
  graphic: { clipRectByRect: vi.fn(() => ({})) }
}))

const { default: GanttChart } = await import('../GanttChart.vue')

const data = [{
  immId: 'imm-1',
  immName: 'ТПА-1',
  // Как у сервера за прошедшие сутки: хронология доходит до конца периода
  timeline: [
    { type: 'Production', start: '2026-10-01T05:00:00Z', end: '2026-10-01T06:00:00Z' },
    { type: 'NoData', start: '2026-10-01T06:00:00Z', end: '2026-10-01T19:00:00Z' }
  ]
}]
// Сутки завода 01.10.2026 в Екатеринбурге (UTC+5): пояс намеренно не совпадает с поясом браузера.
const period = {
  periodStart: '2026-09-30T19:00:00Z', periodEnd: '2026-10-01T19:00:00Z', timeZone: 'Asia/Yekaterinburg'
}
const lastOption = () => chartMock.setOption.mock.calls.at(-1)[0]

describe('GanttChart — палитра эффективных состояний', () => {
  it('легенда — все состояния отчёта в цветах и подписях общей палитры', () => {
    const w = mount(GanttChart, { props: { data: [], shifts: [], ...period } })

    const items = w.findAll('[data-test="legend-item"]')
    expect(items.map(i => i.text())).toEqual(REPORT_STATUS_KEYS.map(k => REPORT_STATUS[k].label))
    items.forEach((item, i) => {
      const swatch = item.find('span').element.style.background
      const expected = REPORT_STATUS[REPORT_STATUS_KEYS[i]].hex
      // jsdom нормализует цвет в rgb(...)
      const hex = expected.replace('#', '')
      const rgb = `rgb(${parseInt(hex.slice(0, 2), 16)}, ${parseInt(hex.slice(2, 4), 16)}, ${parseInt(hex.slice(4, 6), 16)})`
      expect(swatch).toBe(rgb)
    })
    expect(w.text()).not.toContain('Авария')
  })
})

describe('GanttChart — масштаб', () => {
  beforeEach(() => vi.clearAllMocks())

  it('ось времени масштабируется ползунком и колесом, минимум — минута', () => {
    mount(GanttChart, { props: { data, shifts: [], ...period } })

    const { dataZoom, xAxis } = lastOption()
    expect(dataZoom.map(z => z.type)).toEqual(['slider', 'inside'])
    dataZoom.forEach(z => {
      expect(z.xAxisIndex).toBe(0)
      expect(z.filterMode).toBe('none')
      expect(z.minValueSpan).toBe(60 * 1000)
    })
    // Иначе при приближении не появятся мелкие деления
    expect(xAxis.minInterval).toBeUndefined()
    expect(xAxis.axisLabel.formatter.second).toBe('{HH}:{mm}:{ss}')
    expect(xAxis.axisLabel.formatter.minute).toBe('{HH}:{mm}')
    expect(xAxis.axisLabel.formatter.day).toBe('{HH}:{mm}')
  })

  it('resetZoom возвращает весь период', () => {
    const w = mount(GanttChart, { props: { data, shifts: [], ...period } })

    w.vm.resetZoom()

    expect(chartMock.dispatchAction).toHaveBeenCalledWith({ type: 'dataZoom', start: 0, end: 100 })
  })

  it('снимает тот же обработчик resize, что повесил', () => {
    const add = vi.spyOn(window, 'addEventListener')
    const remove = vi.spyOn(window, 'removeEventListener')
    const w = mount(GanttChart, { props: { data, shifts: [], ...period } })
    const handler = add.mock.calls.find(c => c[0] === 'resize')[1]

    w.unmount()

    expect(remove).toHaveBeenCalledWith('resize', handler)
    add.mockRestore(); remove.mockRestore()
  })
})

describe('GanttChart — причина простоя в подсказке', () => {
  beforeEach(() => vi.clearAllMocks())

  const tooltipOf = (segment) => {
    const timeline = [{ start: '2026-10-01T05:00:00Z', end: '2026-10-01T06:00:00Z', ...segment }]
    mount(GanttChart, { props: { data: [{ immId: 'imm-1', immName: 'ТПА-1', timeline }], shifts: [], ...period } })
    const { tooltip, series } = lastOption()
    return tooltip.formatter({ value: series[0].data[0] })
  }

  it('простой — с причиной или «Причина не указана», работа — без неё', () => {
    expect(tooltipOf({ type: 'Downtime', reasonName: 'Нет сырья' })).toContain('Простой: Нет сырья')
    expect(tooltipOf({ type: 'Downtime', reasonName: null })).toContain('Простой: Причина не указана')
    expect(tooltipOf({ type: 'Production' })).not.toContain('Причина')
  })

  it('причина из справочника экранируется: подсказка — HTML', () => {
    const html = tooltipOf({ type: 'Downtime', reasonName: '<img src=x>' })
    expect(html).toContain('&lt;img src=x&gt;')
    expect(html).not.toContain('<img')
  })
})

describe('GanttChart — клик по сегменту', () => {
  beforeEach(() => vi.clearAllMocks())

  it('клик по сегменту → segment-click с ТПА и границами сегмента', () => {
    const w = mount(GanttChart, { props: { data, shifts: [], ...period } })
    const onClick = chartMock.on.mock.calls.find(c => c[0] === 'click')[1]
    const s = Date.parse('2026-10-01T05:00:00Z'), e = Date.parse('2026-10-01T06:00:00Z')

    onClick({ seriesType: 'custom', value: ['ТПА-1', s, e, 'Production', 'imm-1'] })

    expect(w.emitted('segment-click')).toEqual([[{ immId: 'imm-1', start: s, end: e }]])
  })

  it('данные серии несут immId пятым значением', () => {
    mount(GanttChart, { props: { data, shifts: [], ...period } })
    expect(lastOption().series[0].data[0][4]).toBe('imm-1')
  })
})

describe('GanttChart — время завода', () => {
  beforeEach(() => vi.clearAllMocks())

  // Ось хранит «стенные часы» завода как UTC, поэтому ожидания не зависят от пояса машины с тестами.
  const wall = (s) => Date.parse(`${s}Z`)
  const shifts = [
    { id: 's1', number: 1, startTime: '08:00', endTime: '20:00', durationMinutes: 720, timeZoneId: 'Asia/Yekaterinburg' },
    { id: 's2', number: 2, startTime: '20:00', endTime: '08:00', durationMinutes: 720, timeZoneId: 'Asia/Yekaterinburg' }
  ]
  const shiftLines = () => lastOption().series[0].markLine.data.filter(l => l.name.startsWith('Смена')).map(l => [l.name, l.xAxis])

  it('ось суток — 00:00–24:00 завода, линии смен — на своём времени', () => {
    mount(GanttChart, { props: { data, shifts, ...period } })

    const { useUTC, xAxis } = lastOption()
    expect(useUTC).toBe(true)
    expect(xAxis.min).toBe(wall('2026-10-01T00:00:00'))
    expect(xAxis.max).toBe(wall('2026-10-02T00:00:00'))
    expect(shiftLines()).toEqual([
      ['Смена 1 08:00', wall('2026-10-01T08:00:00')],
      ['Смена 2 20:00', wall('2026-10-01T20:00:00')]
    ])
  })

  it('ночная смена: ось — период смены ±30 мин', () => {
    mount(GanttChart, {
      props: {
        data, shifts, timeZone: 'Asia/Yekaterinburg', shiftSelected: true,
        periodStart: '2026-10-01T15:00:00Z', periodEnd: '2026-10-02T03:00:00Z'
      }
    })

    const { xAxis } = lastOption()
    expect(xAxis.min).toBe(wall('2026-10-01T19:30:00'))
    expect(xAxis.max).toBe(wall('2026-10-02T08:30:00'))
    expect(shiftLines()).toEqual([['Смена 2 20:00', wall('2026-10-01T20:00:00')]])
  })

  it('смена не с целого часа: линии начала и конца есть, часовая сетка не меняется', () => {
    const half = [{ id: 's1', number: 1, startTime: '07:30', endTime: '19:30', durationMinutes: 720, timeZoneId: 'Asia/Yekaterinburg' }]
    mount(GanttChart, { props: { data, shifts: half, ...period } })

    const lines = lastOption().series[0].markLine.data
    const dashed = lines.filter(l => l.lineStyle.type === 'dashed').map(l => [l.name, l.xAxis])
    expect(dashed).toEqual([
      ['Смена 1 07:30', wall('2026-10-01T07:30:00')],
      ['', wall('2026-10-01T19:30:00')]
    ])
    expect(lines.filter(l => l.lineStyle.type === 'solid')).toHaveLength(25)
  })

  it('граница смены на целом часе заменяет линию сетки; вне оси — не рисуется', () => {
    mount(GanttChart, { props: { data, shifts, ...period } })

    const xs = lastOption().series[0].markLine.data.map(l => l.xAxis)
    expect(xs).toHaveLength(25)
    expect(new Set(xs).size).toBe(25)
    expect(Math.max(...xs)).toBe(wall('2026-10-02T00:00:00'))
  })

  it('сегмент рисуется на оси в поясе завода', () => {
    mount(GanttChart, { props: { data, shifts, ...period } })
    const { series } = lastOption()
    const row = series[0].data[0]
    const coord = vi.fn(() => [0, 0])

    series[0].renderItem({ coordSys: {} }, { value: i => row[i], coord, size: () => [0, 10], style: x => x })

    expect(coord.mock.calls.map(([[x]]) => x)).toEqual([wall('2026-10-01T10:00:00'), wall('2026-10-01T11:00:00')])
  })

  it('подсказка и ползунок показывают время завода', () => {
    mount(GanttChart, { props: { data, shifts, ...period } })
    const { tooltip, series, dataZoom } = lastOption()

    expect(tooltip.formatter({ value: series[0].data[0] })).toContain('10:00:00 — 11:00:00')
    expect(dataZoom[0].labelFormatter(wall('2026-10-01T08:15:00'))).toBe('08:15:00')
  })

  it('смены загрузились после отчёта — диаграмма перестраивается', async () => {
    const w = mount(GanttChart, { props: { data, shifts: [], ...period } })
    expect(shiftLines()).toEqual([])

    await w.setProps({ shifts })

    expect(shiftLines()).toHaveLength(2)
  })
})

describe('GanttChart — линия «Сейчас»', () => {
  beforeEach(() => vi.clearAllMocks())

  const nowLines = () => lastOption().series[0].markLine.data.filter(l => l.name.startsWith('Сейчас'))
  const imm = (id, end) => ({
    immId: id, immName: id, timeline: [{ type: 'Production', start: period.periodStart, end }]
  })

  it('период ещё идёт — линия там, где сервер оборвал хронологию, время — завода', () => {
    const cut = [imm('a', '2026-10-01T09:25:40Z'), { immId: 'b', immName: 'b', timeline: [] }]
    mount(GanttChart, { props: { data: cut, shifts: [], ...period } })

    const [line, ...rest] = nowLines()
    expect(rest).toEqual([])
    expect(line.xAxis).toBe(Date.parse('2026-10-01T14:25:40Z')) // стенное время завода, UTC+5
    expect(line.label.formatter).toBe('Сейчас 14:25')
  })

  it('период закончился — линии нет', () => {
    mount(GanttChart, { props: { data, shifts: [], ...period } })
    expect(nowLines()).toEqual([])
  })

  it('период не начался, хронологии нет — линии нет', () => {
    mount(GanttChart, { props: { data: [{ immId: 'a', immName: 'a', timeline: [] }], shifts: [], ...period } })
    expect(nowLines()).toEqual([])
  })

  it('смена закончилась, но поле после неё ещё не прошло — линия в поле', () => {
    mount(GanttChart, { props: { data: [imm('a', '2026-10-01T19:10:00Z')], shifts: [], ...period, shiftSelected: true } })
    expect(nowLines().map(l => l.name)).toEqual(['Сейчас 00:10'])
  })
})
