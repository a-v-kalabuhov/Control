import dayjs from 'dayjs'

// Фильтры отчётов ↔ адрес страницы.

const DATE_FORMAT = 'YYYY-MM-DD'

export function immOptionsFor(imms, archive) {
  if (archive === 'only') return imms.filter(i => !i.isActive)
  if (archive === 'include') return imms
  return imms.filter(i => i.isActive)
}

// Повторный параметр приходит массивом, а dayjs переносит «31 февраля» на март — оба случая неверны.
// Шаблон нужен отдельно: строка «Invalid Date» после format остаётся сама собой.
const isDate = (v) => typeof v === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(v) && dayjs(v).format(DATE_FORMAT) === v

// Период из адреса: [с, по] или null, если его нет или он непригоден.
export function parseDateRange({ dateFrom, dateTo }) {
  return isDate(dateFrom) && isDate(dateTo) && dateFrom <= dateTo ? [dateFrom, dateTo] : null
}

// Значения из адреса могут быть любыми: всё непригодное заменяется значениями по умолчанию.
export function parseReportFilters(query, imms) {
  // По умолчанию — последние 7 суток включая сегодня
  const dateRange = parseDateRange(query)
    ?? [dayjs().subtract(6, 'day').format(DATE_FORMAT), dayjs().format(DATE_FORMAT)]

  // Без архивных ТПА переключатель архива скрыт, и режим «include»/«only» из адреса было бы не сменить.
  const archive = ['include', 'only'].includes(query.archive) && imms.some(i => !i.isActive)
    ? query.archive
    : 'exclude'

  const optionIds = immOptionsFor(imms, archive).map(i => i.id)
  const known = [query.immIds].flat().filter(id => optionIds.includes(id))

  return { dateRange, archive, immIds: known.length ? known : optionIds }
}

// immIds — результат selectedIdsParam: undefined означает «все ТПА режима».
export function reportFiltersQuery({ dateFrom, dateTo, archive, immIds, operatorIds, withoutOperator }) {
  return {
    dateFrom, dateTo, archive,
    ...(immIds && { immIds }),
    ...(operatorIds && { operatorIds }),
    ...(withoutOperator && { withoutOperator: 'true' })
  }
}
