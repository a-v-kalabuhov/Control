import dayjs from 'dayjs'

// Фильтры отчётов ↔ адрес страницы.

const DATE_FORMAT = 'YYYY-MM-DD'

export function immOptionsFor(imms, archive) {
  if (archive === 'only') return imms.filter(i => !i.isActive)
  if (archive === 'include') return imms
  return imms.filter(i => i.isActive)
}

// Повторный параметр приходит массивом, а dayjs переносит «31 февраля» на март — оба случая неверны.
const isDate = (v) => typeof v === 'string' && dayjs(v).format(DATE_FORMAT) === v

// Значения из адреса могут быть любыми: всё непригодное заменяется значениями по умолчанию.
export function parseReportFilters(query, imms) {
  const { dateFrom, dateTo } = query
  // По умолчанию — последние 7 суток включая сегодня
  const dateRange = isDate(dateFrom) && isDate(dateTo) && dateFrom <= dateTo
    ? [dateFrom, dateTo]
    : [dayjs().subtract(6, 'day').format(DATE_FORMAT), dayjs().format(DATE_FORMAT)]

  // Без архивных ТПА переключатель архива скрыт, и режим «include»/«only» из адреса было бы не сменить.
  const archive = ['include', 'only'].includes(query.archive) && imms.some(i => !i.isActive)
    ? query.archive
    : 'exclude'

  const optionIds = immOptionsFor(imms, archive).map(i => i.id)
  const known = [query.immIds].flat().filter(id => optionIds.includes(id))

  return { dateRange, archive, immIds: known.length ? known : optionIds }
}

// immIds — результат selectedIdsParam: undefined означает «все ТПА режима».
export function reportFiltersQuery({ dateFrom, dateTo, archive, immIds }) {
  return { dateFrom, dateTo, archive, ...(immIds && { immIds }) }
}
