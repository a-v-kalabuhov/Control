// @vitest-environment jsdom
import { describe, it, expect } from 'vitest'
import { nextTick } from 'vue'
import { mount } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import OrdersGanttBoard from '../OrdersGanttBoard.vue'
import OrderWarningsBanner from '../OrderWarningsBanner.vue'

const T0 = new Date(2026, 9, 15, 10, 0).getTime()
const at = (m) => new Date(T0 + m * 60_000).toISOString()

const item = (id, orderId, startMin) => ({
  task: { id, orderId, status: 'Planned', moldName: 'ПФ', immName: 'ТПА-1', planQuantity: 10, plannedSetupMinutes: 30 },
  productArticle: null,
  plan: { setupStart: at(startMin), setupEnd: at(startMin + 30), releaseEnd: at(startMin + 90), bufferEnd: at(startMin + 100) },
  fact: { setupStart: null, setupEnd: null, releaseEnd: null, forecastEnd: null },
  bufferRemainingSeconds: null, overdueNotStartedSeconds: null, setupLagSeconds: null
})
const order = (id, over = {}) => ({
  id, number: id, orderDate: null, dueDate: '2026-10-15', dueAt: at(200), status: 'Active', customer: null,
  productArticle: 'A1', quantity: 100, coveredQuantity: 100, shortageQuantity: 0, lateSeconds: null, tasks: [], ...over
})
const end = (taskId, m) => ({ taskId, endAt: at(m), planPercent: 30, factPercent: null, totalPercent: 70, isLate: false })

const board = { rows: [
  { imm: { id: 'i1', name: 'ТПА-1', isActive: true }, tasks: [item('a', 'o1', 0), item('b', 'o2', 110)] },
  { imm: { id: 'i2', name: 'ТПА-2', isActive: true }, tasks: [item('c', null, 0)] }
] }
const orders = [
  order('o1', { tasks: [end('a', 100)] }),
  order('o2', { tasks: [end('b', 210)] }),
  order('o3', { coveredQuantity: 0, shortageQuantity: 100, dueAt: at(9999) }),
  order('o4', { tasks: [end('z', 9999)] })
]
const mountBoard = (props = {}) => mount(OrdersGanttBoard, {
  props: { board, orders, from: new Date(T0 - 3_600_000), to: new Date(T0 + 300 * 60_000), now: new Date(T0), ...props },
  global: { plugins: [ElementPlus] }
})
const bundle = (w, id) => w.find(`[data-order-id="${id}"]`)

describe('OrdersGanttBoard', () => {
  it('чужое задание в строке ТПА приглушено, своё — нет', () => {
    const pairs = bundle(mountBoard(), 'o1').findAll('.pair')
    expect(pairs).toHaveLength(2)
    expect(pairs.map(p => p.classes('pair--muted'))).toEqual([false, true])
    expect(pairs.map(p => p.attributes('data-task-id'))).toEqual(['a', undefined])
  })

  it('линии срока и окончания задания; вне периода — нет', () => {
    const w = mountBoard()
    expect(bundle(w, 'o1').findAll('[data-test="line-due"]')).toHaveLength(1)
    expect(bundle(w, 'o1').findAll('[data-test="line-end"]')).toHaveLength(1)
    expect(bundle(w, 'o1').text()).toContain('30 % · всего 70 %')
    expect(bundle(w, 'o3').find('[data-test="line-due"]').exists()).toBe(false)
  })

  it('заказ без строк объясняет причину, «Без заказа» — последний пучок', () => {
    const w = mountBoard()
    expect(bundle(w, 'o3').find('[data-test="bundle-empty"]').text()).toBe('Нет заданий')
    expect(bundle(w, 'o4').find('[data-test="bundle-empty"]').text()).toBe('Заданий вне показанного периода: 1')
    const last = w.findAll('.bundle').at(-1)
    expect(last.text()).toContain('Без заказа')
    expect(last.text()).toContain('ТПА-2')
    expect(last.find('[data-test="line-due"]').exists()).toBe(false)
  })

  it('прогноз: дата, выделена при выходе за срок; без прогноза строки нет', () => {
    const forecast = (id) => bundle(w, id).find('[data-test="forecast"]')
    const w = mountBoard({ orders: [
      order('o1', { forecastDate: '2026-10-14', forecastAt: at(150) }),
      order('o2', { forecastDate: '2026-10-16', forecastAt: at(250) }),
      order('o3', { forecastDate: null, forecastAt: null })
    ] })
    expect(forecast('o1').text()).toBe('Прогноз 14.10.2026')
    expect(forecast('o1').classes()).not.toContain('bundle__warn')
    expect(forecast('o2').classes()).toContain('bundle__warn')
    expect(forecast('o3').exists()).toBe(false)
  })

  it('щелчок по номеру заказа просит открыть карточку; у «Без заказа» ссылки нет', async () => {
    const w = mountBoard()
    await bundle(w, 'o1').find('[data-test="open-order"]').trigger('click')
    expect(w.emitted('open-order')).toEqual([['o1']])
    expect(bundle(w, 'no-order').find('[data-test="open-order"]').exists()).toBe(false)
  })

  it('линия текущего времени — и на оси дат', () => {
    expect(mountBoard().find('.gantt__axis [data-test="axis-now"]').attributes('style')).toMatch(/left: 16\.6/)
    expect(mountBoard({ now: new Date(T0 + 9999 * 60_000) }).find('[data-test="axis-now"]').exists()).toBe(false)
  })

  describe('линия под мышью', () => {
    // Ось: 200…800 px, период 09:00–15:00, т. е. 100 px — час
    const rect = (left, width) => () => ({ left, width, top: 0 })
    const move = async (clientX, clientY = 300) => {
      const w = mountBoard()
      await nextTick() // ось попадает в компонент линии после монтирования
      w.find('.gantt__axis').element.getBoundingClientRect = rect(200, 600)
      w.find('.cursor').element.getBoundingClientRect = rect(0, 800)
      await w.find('.gantt').trigger('mousemove', { clientX, clientY })
      return w
    }
    const label = (w) => w.find('[data-test="cursor-label"]')

    it('показывает дату и время под курсором и исчезает вместе с ним', async () => {
      const w = await move(350)
      expect(label(w).text()).toBe('15.10.2026 10:30')
      expect(w.find('[data-test="cursor-line"]').attributes('style')).toContain('left: 350px')
      await w.find('.gantt').trigger('mouseleave')
      expect(label(w).exists()).toBe(false)
    })

    it('у правого края подпись слева от линии, над названиями ТПА линии нет', async () => {
      expect(label(await move(350)).classes('cursor__label--flipped')).toBe(false)
      expect(label(await move(780)).classes('cursor__label--flipped')).toBe(true)
      expect(label(await move(100)).exists()).toBe(false)
    })

    it('при смене периода прежнее время убирается', async () => {
      const w = await move(350)
      await w.setProps({ to: new Date(T0 + 600 * 60_000) })
      expect(label(w).exists()).toBe(false)
    })
  })

  it('фокус на конфликте показывает заказы, скрытые фильтром', () => {
    expect(mountBoard({ filter: 'completed' }).findAll('.bundle')).toHaveLength(0)
    expect(mountBoard({ filter: 'completed', onlyTaskIds: ['b'] }).findAll('.bundle')).toHaveLength(1)
  })

  it('фокус оставляет заказы заданий конфликта; щелчок по бару открывает задание', async () => {
    const w = mountBoard({ onlyTaskIds: ['b'] })
    expect(w.findAll('.bundle').map(b => b.attributes('data-order-id'))).toEqual(['o2'])
    await w.find('[data-task-id="b"]').trigger('click')
    expect(w.emitted('select')[0][0].id).toBe('b')
  })
})

describe('OrderWarningsBanner', () => {
  const mountBanner = (list) => mount(OrderWarningsBanner, { props: { orders: list }, global: { plugins: [ElementPlus] } })

  it('без предупреждений не показывается', () => {
    expect(mountBanner([order('o1')]).find('[data-test="order-warnings-banner"]').exists()).toBe(false)
  })

  it('считает заказы, раскрывается, щелчок по строке выбирает заказ', async () => {
    const w = mountBanner([order('o1', { shortageQuantity: 5, lateSeconds: 3600 }), order('o2', { lateSeconds: 60 }), order('o3')])
    expect(w.text()).toContain('2 заказа требуют внимания: не хватает заданий — 1, выход за срок — 2')
    await w.find('[data-test="order-warnings-toggle"]').trigger('click')
    const rows = w.findAll('[data-test="order-warning-row"]')
    expect(rows).toHaveLength(3)
    await rows[2].trigger('click')
    expect(w.emitted('select')).toEqual([['o2']])
  })
})
