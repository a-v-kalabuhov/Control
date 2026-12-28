// @vitest-environment jsdom
import { describe, it, expect } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import MaterialConsumptionTable from '../MaterialConsumptionTable.vue'
import MaterialDeviationTable from '../MaterialDeviationTable.vue'
import MaterialReportWarnings from '../MaterialReportWarnings.vue'

const plain = (s) => s.replace(/[\u00a0\u202f]/g, ' ')

async function mountWith(component, props) {
  const w = mount(component, { props, global: { plugins: [ElementPlus] } })
  await flushPromises()
  return w
}

const tableRows = (w) => w.findAll('tr.el-table__row')
const cells = (row) => row.findAll('td').map(td => plain(td.text()))
const visibleRows = (w) => tableRows(w).filter(r => r.element.style.display !== 'none')

const amounts = (planGrams, factGrams, preliminaryGrams = 0, deviationPercent = -24) => ({
  planGrams, factGrams, preliminaryGrams, deviationGrams: factGrams - planGrams, deviationPercent
})
const material = (materialId, name, article, data = amounts(1000000, 760200)) =>
  ({ materialId, name, article, isActive: true, ...data })

const groups = [
  {
    type: 'plastic',
    total: amounts(2000000, 1520400, 5000),
    materials: [material('m1', 'ПП Бален', 'PP-1'), material('m2', 'ПП Бален', 'PP-2')]
  },
  { type: 'colorant', total: amounts(20000, 15200), materials: [material('m3', 'Красный', 'R-1', amounts(20000, 15200))] },
  {
    type: 'unspecified',
    total: amounts(0, 3000, 0, null),
    materials: [material(null, 'Материал не указан', null, amounts(0, 3000, 0, null))]
  }
]

describe('MaterialConsumptionTable', () => {
  it('заголовки групп с промежуточным итогом, у «Материал не указан» итога нет', async () => {
    const w = await mountWith(MaterialConsumptionTable, { groups })
    const rows = tableRows(w).map(cells)

    expect(rows.map(r => r[0])).toEqual([
      'Пластики', 'ПП БаленPP-1', 'ПП БаленPP-2', 'Красители', 'КрасныйR-1', 'Материал не указан'
    ])
    expect(rows[0].slice(1)).toEqual(['2 000,0', '1 520,4', '5,0', '\u2212479,6', '\u221224,0 %'])
    expect(rows[3].slice(1, 3)).toEqual(['20,0', '15,2'])
  })

  it('нет предварительного факта и процента — прочерки', async () => {
    const w = await mountWith(MaterialConsumptionTable, { groups })

    expect(cells(tableRows(w).at(-1)).slice(1)).toEqual(['0,0', '3,0', '—', '+3,0', '—'])
  })

  it('артикул — второй строкой мелко, одноимённые материалы различимы', async () => {
    const w = await mountWith(MaterialConsumptionTable, { groups })

    expect(w.findAll('[data-test="article"]').map(a => a.text())).toEqual(['PP-1', 'PP-2', 'R-1'])
    expect(w.find('[data-test="article"]').classes()).toContain('text-xs')
  })
})

const numbers = {
  planQuantity: 10000, factQuantity: 7000, normGramsPerPart: 100, factGramsPerPart: 108.6,
  overrunGrams: 60200, overrunPercent: 8.6
}
const task = (taskId, extra = {}) => ({
  taskId, immName: 'ТПА-3', releaseFrom: '2026-12-01', releaseTo: '2026-12-03',
  hasManualOutput: false, automaticQuantity: 7000, ...numbers, ...extra
})
const deviations = (tasks = [task('t1')]) => [{
  materialId: 'm1', name: 'ПП Бален', article: 'PP-1', isActive: true, overrunGrams: 60200, overrunPercent: 8.6,
  products: [{ productId: 'p1', productFullArticle: 'Крышка 12.0', ...numbers, tasks }]
}]

const expand = async (w, index) => {
  await visibleRows(w)[index].find('.el-table__expand-icon').trigger('click')
  await flushPromises()
}

describe('MaterialDeviationTable', () => {
  const mountDeviations = (list = deviations(), unclosedShiftCount = 3) =>
    mountWith(MaterialDeviationTable, { deviations: list, unclosedShiftCount })

  it('подзаголовок с числом незакрытых смен', async () => {
    const w = await mountDeviations()

    expect(w.text()).toContain('По закрытым сменам. Не закрыто смен за период: 3')
  })

  it('дерево свёрнуто и раскрывается до задания; у материала шт и г/дет. пусто', async () => {
    const w = await mountDeviations()

    expect(visibleRows(w)).toHaveLength(1)
    expect(cells(visibleRows(w)[0])).toEqual(['ПП БаленPP-1', '', '', '', '', '+60,2', '+8,6 %'])

    await expand(w, 0)
    expect(visibleRows(w)).toHaveLength(2)
    await expand(w, 1)
    expect(visibleRows(w)).toHaveLength(3)
    expect(cells(visibleRows(w)[2])).toEqual(
      ['Задание, ТПА-3, 01.12–03.12', '10 000', '7 000', '100,0', '108,6', '+60,2', '+8,6 %'])
  })

  it('open-task — только по клику на задание', async () => {
    const w = await mountDeviations()
    await expand(w, 0)
    await expand(w, 1)

    await visibleRows(w)[0].trigger('click')
    await visibleRows(w)[1].trigger('click')
    expect(w.emitted('open-task')).toBeUndefined()

    await visibleRows(w)[2].trigger('click')
    expect(w.emitted('open-task')).toEqual([['t1']])
  })

  it('пометка о ручном выпуске — только при hasManualOutput', async () => {
    const w = await mountDeviations(deviations([
      task('t1', { hasManualOutput: true, automaticQuantity: 6500 }),
      task('t2')
    ]))

    const marks = w.findAll('[data-test="manual-output"]')
    expect(marks.map(m => plain(m.text()))).toEqual(['Ручной выпуск: 7 000 шт, автоматический: 6 500 шт'])
  })

  it('нет отклонений — строка прочерков без реакции на клик', async () => {
    const w = await mountDeviations([])

    expect(tableRows(w)).toHaveLength(1)
    expect(cells(tableRows(w)[0])).toEqual(Array(7).fill('—'))
    await tableRows(w)[0].trigger('click')
    expect(w.emitted('open-task')).toBeUndefined()
  })
})

describe('MaterialReportWarnings', () => {
  it('без предупреждений ничего не рисует', async () => {
    const w = await mountWith(MaterialReportWarnings, { warnings: [] })

    expect(w.find('*').exists()).toBe(false)
  })

  it('строка с заданием и текстом; клик — open-task', async () => {
    const w = await mountWith(MaterialReportWarnings, {
      warnings: [{ kind: 'noRecipe', taskId: 't1', immName: 'ТПА-3', productFullArticle: 'Крышка 12.0' }]
    })

    expect(w.text()).toContain('Предупреждения (1): нет рецепта — 1')
    expect(w.find('[data-test="warning-item"]').exists()).toBe(false)
    await w.find('[data-test="warnings-toggle"]').trigger('click')

    const item = w.find('[data-test="warning-item"]')
    expect(item.findAll('td').slice(0, 2).map(td => td.text())).toEqual(['ТПА-3', 'Крышка 12.0'])
    expect(item.text()).toContain('Нет рецепта: масса отнесена к строке «Материал не указан»')

    await item.trigger('click')
    await item.trigger('keydown', { key: 'Enter' })
    expect(w.emitted('open-task')).toEqual([['t1'], ['t1']])
  })
})
