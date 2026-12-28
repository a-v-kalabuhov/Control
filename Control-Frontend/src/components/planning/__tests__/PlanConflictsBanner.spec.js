// @vitest-environment jsdom
import { describe, it, expect, beforeEach } from 'vitest'
import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus from 'element-plus'
import PlanConflictsBanner from '../PlanConflictsBanner.vue'
import { CONFLICT_KIND_COLORS, conflictKey } from '@/utils/planConflicts'
import { usePlanConflictsStore } from '@/stores/planConflicts'

const ref = (id) => ({ id, immName: `ТПА-${id}`, moldName: `ПФ-${id}`, productArticle: `A${id}.0`, plannedStartAt: '2026-10-21T07:00:00Z' })
const mountBanner = (props = {}) => mount(PlanConflictsBanner, { props, global: { plugins: [ElementPlus] } })

describe('PlanConflictsBanner', () => {
  beforeEach(() => setActivePinia(createPinia()))

  it('нет проблем — баннера нет', () => {
    expect(mountBanner().find('[data-test="plan-conflicts-banner"]').exists()).toBe(false)
  })

  const items = [
    { kind: 'Plan', resource: 'Imm', task: ref('1'), other: ref('2'), overlapStart: '2026-10-21T07:00:00', overlapSeconds: 3000 },
    { kind: 'Deviation', resource: 'Mold', task: ref('3'), other: ref('1'), overlapStart: '2026-10-22T08:30:00', overlapSeconds: 1500 }
  ]

  it('счётчики, раскрытие таблицы, клик по строке — select с конфликтом', async () => {
    usePlanConflictsStore().data = { taskCount: 3, planCount: 1, deviationCount: 1, items }
    const w = mountBanner()
    expect(w.text()).toContain('3 задания требуют корректировки: 1 конфликт плана, 1 конфликт отклонения')

    await w.find('[data-test="plan-conflicts-toggle"]').trigger('click')
    const rows = w.findAll('[data-test="plan-conflict-row"]')
    expect(rows).toHaveLength(2)
    expect(rows[0].findAll('td').slice(1).map(c => c.text())).toEqual([
      'Конфликт плана', 'ТПА-1', 'A1.0 · ПФ-1 · ТПА-1', 'A2.0 · ПФ-2 · ТПА-2', '21.10.2026 07:00', '50м'
    ])

    await rows[1].trigger('click')
    expect(w.emitted('select')[0][0]).toEqual(items[1])
  })

  it('галочка «Фокус»: включение отдаёт конфликт, снятие — null, строка при этом не выбирается', async () => {
    usePlanConflictsStore().data = { taskCount: 3, planCount: 1, deviationCount: 1, items }
    const w = mountBanner({ focusKey: conflictKey(items[1]) })
    await w.find('[data-test="plan-conflicts-toggle"]').trigger('click')
    const boxes = w.findAll('[data-test="plan-conflict-focus"] input')
    expect(boxes.map(b => b.element.checked)).toEqual([false, true])

    await boxes[0].setValue(true)
    await boxes[1].setValue(false)

    expect(w.emitted('focus')).toEqual([[items[0]], [null]])
    expect(w.emitted('select')).toBeUndefined()
  })

  it('рамка красная при конфликтах плана, оранжевая — при одних отклонениях', () => {
    const store = usePlanConflictsStore()
    const rgb = (hex) => `rgb(${[1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16)).join(', ')})`
    store.data = { taskCount: 3, planCount: 1, deviationCount: 1, items }
    expect(mountBanner().element.style.borderColor).toBe(rgb(CONFLICT_KIND_COLORS.Plan))
    store.data = { taskCount: 2, planCount: 0, deviationCount: 1, items: [items[1]] }
    expect(mountBanner().element.style.borderColor).toBe(rgb(CONFLICT_KIND_COLORS.Deviation))
  })
})
