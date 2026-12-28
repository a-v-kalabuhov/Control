// План-график по заказам (PZP-07e): группировка доски в пучки и отметки над ними.
import { assignLanes } from './shiftTimeline'

export const NO_ORDER = 'no-order'

const number = (n) => n.toLocaleString('ru-RU')

// 'YYYY-MM-DD' — дата по календарю завода, пояс браузера не участвует
export function dateLabel(date) {
  if (!date) return ''
  const [y, m, d] = date.split('-')
  return `${d}.${m}.${y}`
}

// Вниз, а не к ближайшему: 99,6 % не должно выглядеть полным покрытием
export function percentLabel(value) {
  if (value > 0 && value < 1) return '<1 %'
  return `${Math.floor(value + 1e-9)} %`
}

export const orderTitle = (order) =>
  `№ ${order.number}${order.orderDate ? ` от ${dateLabel(order.orderDate)}` : ''}`

// Пучки в порядке заказов; строки — ТПА с заданиями заказа, чужие задания этих ТПА остаются (рисуются приглушённо).
// Задания без заказа — последним пучком.
export function orderGroups(board, orders) {
  const rowsOf = (orderId) => board.rows.filter(r => r.tasks.some(t => (t.task.orderId ?? null) === orderId))
  const groups = orders.map(order => ({ key: order.id, orderId: order.id, order, rows: rowsOf(order.id) }))
  const rest = rowsOf(null)
  if (rest.length) groups.push({ key: NO_ORDER, orderId: null, order: null, rows: rest })
  return groups
}

// Отменённые заказы и задания без заказа — только в «Все»
export const ORDER_FILTERS = [
  { value: 'active', label: 'Невыполненные', status: 'Active' },
  { value: 'completed', label: 'Выполненные', status: 'Completed' },
  { value: 'all', label: 'Все' }
]

export function filterGroups(groups, filter) {
  const status = ORDER_FILTERS.find(f => f.value === filter)?.status
  return status ? groups.filter(g => g.order?.status === status) : groups
}

function endText(t) {
  const share = t.factPercent == null
    ? percentLabel(t.planPercent)
    : `план ${percentLabel(t.planPercent)}, факт ${percentLabel(t.factPercent)}`
  return `${share} · всего ${percentLabel(t.totalPercent)}`
}

// Вертикальные линии пучка в % окна: окончания заданий и срок. Вне окна — не рисуются.
export function orderMarks(order, from, to) {
  if (!order) return []
  const f = from.getTime()
  const total = to.getTime() - f
  const marks = order.tasks.map(t => ({ key: t.taskId, kind: 'end', at: t.endAt, late: t.isLate, text: endText(t) }))
  marks.push({ key: 'due', kind: 'due', at: order.dueAt, late: false, text: `срок ${dateLabel(order.dueDate)}` })
  return marks
    .map(m => ({ ...m, pct: (new Date(m.at).getTime() - f) / total * 100 }))
    .filter(m => m.pct >= 0 && m.pct < 100)
}

const CHAR_PX = 6.5
const LABEL_PADDING_PX = 12

// Уровень каждой подписи, чтобы соседние не перекрывались; у правого края подпись встаёт слева от линии.
export function placeLabels(marks, trackWidth) {
  const boxes = marks.map(m => {
    const x = m.pct / 100 * trackWidth
    const width = m.text.length * CHAR_PX + LABEL_PADDING_PX
    const flipped = x + width > trackWidth
    return { flipped, start: flipped ? x - width : x, end: flipped ? x : x + width }
  })
  const levels = assignLanes(boxes)
  return marks.map((m, i) => ({ ...m, flipped: boxes[i].flipped, level: levels[i] }))
}

// Строки таблицы предупреждений: одна на вид предупреждения заказа
export function orderWarnings(orders) {
  return orders.flatMap(order => {
    const items = []
    if (order.shortageQuantity > 0) {
      items.push({
        key: `${order.id}|shortage`, order, kind: 'Не хватает заданий',
        details: order.tasks.length === 0
          ? 'Нет заданий'
          : `Не покрыто ${number(order.shortageQuantity)} из ${number(order.quantity)} шт`
      })
    }
    if (order.lateSeconds != null)
      items.push({ key: `${order.id}|late`, order, kind: 'Выход за срок', lateSeconds: order.lateSeconds })
    return items
  })
}

export function coverageLabel(order) {
  const percent = order.quantity > 0 ? order.coveredQuantity / order.quantity * 100 : 0
  return `Покрыто ${percentLabel(percent)} из ${number(order.quantity)} шт`
}
