import { describe, expect, it } from 'vitest'
import { applyPoll, cardView } from '../notificationCards'

const item = (id, unreadIds = [id], extra = {}) => ({ id, unreadIds, type: 'Downtime', text: `n${id}`, ...extra })
const empty = () => ({ seen: new Set(), cards: [] })
const view = (state, items) => state.cards.map(card => cardView(card, items))

describe('applyPoll и cardView', () => {
  it('один новый — карточка single', () => {
    const items = [item(1)]
    const state = applyPoll(empty(), items)
    expect(state.hasNew).toBe(true)
    expect(view(state, items)).toEqual([{ kind: 'single', item: items[0] }])
  })

  it('три новых за опрос — одна сводная карточка', () => {
    const items = [item(3), item(2), item(1)]
    const state = applyPoll(empty(), items)
    expect(view(state, items)).toEqual([{ kind: 'summary', count: 3 }])
  })

  it('повтор того же ответа — нового нет', () => {
    const items = [item(1)]
    const next = applyPoll(applyPoll(empty(), items), items)
    expect(next.hasNew).toBe(false)
    expect(next.cards).toHaveLength(1)
  })

  it('строка исчезла из ответа — карточка убрана', () => {
    const next = applyPoll(applyPoll(empty(), [item(1)]), [])
    expect(next.cards).toEqual([])
  })

  it('из сводной ушли две — остаётся single', () => {
    const items = [item(3), item(2), item(1)]
    const next = applyPoll(applyPoll(empty(), items), [items[0]])
    expect(view(next, [items[0]])).toEqual([{ kind: 'single', item: items[0] }])
  })

  it('закрытая карточка не возвращается', () => {
    const items = [item(1)]
    const state = applyPoll(empty(), items)
    const next = applyPoll({ seen: state.seen, cards: [] }, items)
    expect(next.cards).toEqual([])
    expect(next.hasNew).toBe(false)
  })

  it('третья строка обрыва сворачивает две показанные в одну карточку', () => {
    const state = applyPoll(applyPoll(empty(), [item(1)]), [item(2), item(1)])
    expect(state.cards).toHaveLength(2)

    const summary = item(1, [1, 2, 3], { type: 'ConnectionLost', text: 'Нет связи с 3 ТПА', rows: [] })
    const next = applyPoll(state, [summary])
    expect(next.hasNew).toBe(true)
    expect(view(next, [summary])).toEqual([{ kind: 'single', item: summary }])
  })
})
