import dayjs from 'dayjs'

// Отчёт о расходе материалов (BL-57): сервер отдаёт граммы и проценты без округления,
// здесь только их показ. Тексты предупреждений те же, что в выгрузках
// (MaterialConsumptionExcel.cs, для потребности в сырье BL-54 — MaterialDemandText.cs).

const DASH = '—'
const MINUS = '\u2212'

// Знак ставится по округлённому числу: ноль после округления остаётся без знака.
function formatNumber(value, digits, signed = false) {
  const text = value.toLocaleString('ru-RU', {
    minimumFractionDigits: digits,
    maximumFractionDigits: digits,
    signDisplay: 'exceptZero'
  })
  return (signed ? text : text.replace(/^\+/, '')).replace('-', MINUS)
}

export const formatKg = (grams, { signed = false } = {}) =>
  grams == null ? DASH : formatNumber(grams / 1000, 1, signed)

export const formatPercent = (value) =>
  value == null ? DASH : `${formatNumber(value, 1, true)}\u00a0%`

export const formatGramsPerPart = (grams) => grams == null ? DASH : formatNumber(grams, 1)

export const formatPieces = (n) => n == null ? DASH : formatNumber(n, 0)

export const materialLabel = (row) => row.isActive === false ? `${row.name} (архив)` : row.name

// Даты смен — календарные (YYYY-MM-DD), пояс не пересчитывается.
const shortDate = (date) => dayjs(date).format('DD.MM')

export function taskLabel(task) {
  const from = shortDate(task.releaseFrom)
  return `Задание, ${task.immName}, ${task.releaseFrom === task.releaseTo ? from : `${from}–${shortDate(task.releaseTo)}`}`
}

const deviationNumbers = (node) => ({
  planQuantity: node.planQuantity,
  factQuantity: node.factQuantity,
  normGramsPerPart: node.normGramsPerPart,
  factGramsPerPart: node.factGramsPerPart,
  overrunGrams: node.overrunGrams,
  overrunPercent: node.overrunPercent
})

// Дерево «материал → изделие → задание» для el-table. Изделие и задание повторяются
// под разными материалами (пластик и краситель), поэтому ключ строки — весь путь.
export function deviationRows(deviations) {
  if (!deviations.length) return [{ key: 'empty', level: 'empty' }]

  return deviations.map(material => {
    const materialKey = `m:${material.materialId ?? 'none'}`
    return {
      key: materialKey,
      level: 'material',
      label: materialLabel(material),
      article: material.article,
      overrunGrams: material.overrunGrams,
      overrunPercent: material.overrunPercent,
      children: material.products.map(product => {
        const productKey = `${materialKey}/p:${product.productId}`
        return {
          key: productKey,
          level: 'product',
          label: product.productFullArticle,
          ...deviationNumbers(product),
          children: product.tasks.map(task => ({
            key: `${productKey}/t:${task.taskId}`,
            level: 'task',
            label: taskLabel(task),
            taskId: task.taskId,
            hasManualOutput: task.hasManualOutput,
            automaticQuantity: task.automaticQuantity,
            ...deviationNumbers(task)
          }))
        }
      })
    }
  })
}

const WARNING_LABELS = {
  noRecipe: 'нет рецепта',
  plasticSumBelow100: 'пластиков меньше 100 %',
  plasticSumAbove100: 'пластиков больше 100 %',
  overdueNotIssued: 'задание не выдано',
  unknownCycle: 'не задан цикл или число гнёзд',
  closedOutputMismatch: 'выпуск не совпадает с рапортом'
}

// «Предупреждения (3): нет рецепта — 2, задание не выдано — 1»: виды видны и в свёрнутом списке
export function warningsTitle(warnings) {
  const counts = new Map()
  for (const { kind } of warnings) counts.set(kind, (counts.get(kind) ?? 0) + 1)
  const parts = [...counts].map(([kind, count]) => `${WARNING_LABELS[kind] ?? kind} — ${count}`)
  return `Предупреждения (${warnings.length}): ${parts.join(', ')}`
}

export function warningText(warning) {
  switch (warning.kind) {
    case 'noRecipe':
      return 'Нет рецепта: масса отнесена к строке «Материал не указан»'
    case 'plasticSumBelow100':
      return 'Сумма пластиков меньше 100 %: остаток отнесён к строке «Материал не указан»'
    case 'plasticSumAbove100':
      return 'Сумма пластиков больше 100 %: доли уменьшены до 100 %'
    case 'unknownCycle':
      return 'Не задан цикл или число гнёзд: вся потребность отнесена к началу выпуска'
    case 'overdueNotIssued':
      return 'Плановое начало прошло, задание не выдано: потребность посчитана от текущего момента'
    case 'closedOutputMismatch':
      return `Смена ${dayjs(warning.shiftDate).format('DD.MM.YYYY')} № ${warning.shiftNumber}: `
        + `привязка циклов изменилась после закрытия. В рапорте ${formatPieces(warning.reportQuantity)} шт, `
        + `по циклам ${formatPieces(warning.cyclesQuantity)} шт. В отчёте число из рапорта`
    default:
      return warning.kind
  }
}
