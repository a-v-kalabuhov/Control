// Всплывающие карточки уведомлений. card = { key, rowIds }: строки, а не элементы, потому что сервер
// может свернуть уже показанные строки в сводный элемент.

// items — все непрочитанные элементы, пришедшие за сеанс; seen помнит показанные и закрытые строки.
export function applyPoll({ seen, cards }, items) {
  const unread = new Set(items.flatMap(item => item.unreadIds))
  const freshItems = items.filter(item => item.unreadIds.some(id => !seen.has(id)))
  const freshIds = freshItems.flatMap(item => item.unreadIds)
  const moved = new Set(freshIds)

  const next = cards
    .map(card => ({ key: card.key, rowIds: card.rowIds.filter(id => unread.has(id) && !moved.has(id)) }))
    .filter(card => card.rowIds.length)
  if (freshItems.length) {
    // Ключ — по впервые увиденной строке: такой ещё не было ни в одной карточке
    next.push({ key: Math.max(...freshIds.filter(id => !seen.has(id))), rowIds: freshIds })
  }

  return { seen: new Set([...seen, ...unread]), cards: next, hasNew: freshItems.length > 0 }
}

export function cardView(card, items) {
  const own = items.filter(item => item.unreadIds.some(id => card.rowIds.includes(id)))
  if (own.length === 0) return null
  return own.length === 1 ? { kind: 'single', item: own[0] } : { kind: 'summary', count: own.length }
}
