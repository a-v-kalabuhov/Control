// Конфликты плана (PZP-07b): подписи, цвета, строки для баннера, тултипа и карточки.
import { formatClock, formatDuration } from './shiftTimeline'

export const CONFLICT_KIND_LABELS = { Plan: 'Конфликт плана', Deviation: 'Конфликт отклонения' }
export const CONFLICT_KIND_COLORS = { Plan: '#dc2626', Deviation: '#ea580c' }

export const conflictsOf = (items, taskId) =>
  (items ?? []).filter(c => c.task.id === taskId || c.other.id === taskId)

// Конфликт плана важнее отклонения
export function worstKind(conflicts) {
  if (!conflicts?.length) return null
  return conflicts.some(c => c.kind === 'Plan') ? 'Plan' : 'Deviation'
}

// Ключ пары (на пару — один конфликт), устойчивый к обновлению: ресурс, границы, вид и порядок сторон со временем меняются
export const conflictKey = (c) => [c.task.id, c.other.id].sort().join('|')

export const conflictImmIds = (c) => [...new Set([c.task.immId, c.other.immId])]

export const conflictsOfImm = (items, immId) => (items ?? []).filter(c => conflictImmIds(c).includes(immId))

const startMs = (c) => new Date(c.overlapStart).getTime()
const endMs = (c) => new Date(c.overlapEnd).getTime()

// Где конфликт относительно окна [from, to): -1 — раньше, 0 — виден, 1 — позже
export function conflictSide(c, from, to) {
  if (endMs(c) <= from.getTime()) return -1
  return startMs(c) >= to.getTime() ? 1 : 0
}

// Ближайший к окну конфликт со стороны side (-1 — раньше, 1 — позже)
export function nearestOnSide(conflicts, from, to, side) {
  const found = conflicts.filter(c => conflictSide(c, from, to) === side)
  if (!found.length) return null
  return found.reduce((best, c) =>
    (side < 0 ? endMs(c) > endMs(best) : startMs(c) < startMs(best)) ? c : best)
}

// Клик по значку ТПА: сначала ближайший конфликт, повторные клики — следующие по времени, по кругу
export function nextConflict(conflicts, activeKey, from, to) {
  if (!conflicts.length) return null
  const sorted = [...conflicts].sort((a, b) => startMs(a) - startMs(b))
  const active = sorted.findIndex(c => conflictKey(c) === activeKey)
  if (active >= 0) return sorted[(active + 1) % sorted.length]
  const visible = sorted.find(c => conflictSide(c, from, to) === 0)
  if (visible) return visible
  const before = nearestOnSide(sorted, from, to, -1)
  const after = nearestOnSide(sorted, from, to, 1)
  if (!before || !after) return before ?? after
  return from.getTime() - endMs(before) < startMs(after) - to.getTime() ? before : after
}

export const otherSide = (conflict, taskId) => (conflict.task.id === taskId ? conflict.other : conflict.task)

export const taskRefLabel = (ref) => [ref.productArticle, ref.moldName, ref.immName].filter(Boolean).join(' · ')

function resourceText(conflict) {
  if (conflict.resource === 'Imm') return 'по ТПА'
  const mold = `ПФ «${conflict.task.moldName}»`
  return conflict.resource === 'ImmAndMold' ? `по ТПА и ${mold}` : `по ${mold}`
}

export function conflictLine(conflict, taskId) {
  const label = CONFLICT_KIND_LABELS[conflict.kind] ?? conflict.kind
  return `${label} ${resourceText(conflict)} с «${taskRefLabel(otherSide(conflict, taskId))}», ` +
    `пересечение ${formatDuration(conflict.overlapSeconds * 1000)}`
}

// Вид ресурса добавляем, только если его нет в самом названии: «ТПА-01» — не «ТПА ТПА-01»
const withKind = (kind, name) => (name.startsWith(kind) ? name : `${kind} ${name}`.trim())

export function resourceLabel(c) {
  const imm = withKind('ТПА', c.task.immName ?? '')
  const mold = withKind('ПФ', c.task.moldName ?? '')
  if (c.resource === 'ImmAndMold') return `${imm}, ${mold}`
  return c.resource === 'Imm' ? imm : mold
}

export function overlapStartLabel(c) {
  const d = new Date(c.overlapStart)
  return `${d.toLocaleDateString('ru-RU', { day: '2-digit', month: '2-digit', year: 'numeric' })} ${formatClock(d)}`
}

// Строка подсказки значка ТПА: вид, ресурс, начало, длительность, участники
export const conflictTimeLine = (c) =>
  `${CONFLICT_KIND_LABELS[c.kind] ?? c.kind}, ${resourceLabel(c)}: ${overlapStartLabel(c)}, ` +
  `${formatDuration(c.overlapSeconds * 1000)} — «${taskRefLabel(c.task)}» и «${taskRefLabel(c.other)}»`
