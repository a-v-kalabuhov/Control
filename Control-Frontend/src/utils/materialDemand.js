import dayjs from 'dayjs'
import { formatKg, materialLabel } from '@/utils/materialReport'

// Потребность в сырье (BL-54): сервер отдаёт граммы по сменам, здесь — столбцы и строки таблицы.

// У «Материал не указан» строка одна: итог повторил бы её.
const TOTAL_TITLES = { plastic: 'Итого: Пластики', colorant: 'Итого: Красители' }

// Время смен — в поясе браузера, как на остальных экранах.
const shiftLabel = (column) => {
  const time = `${dayjs(column.startAt).format('HH:mm')}–${dayjs(column.endAt).format('HH:mm')}`
  return column.shiftNumber == null ? 'Сутки' : `Смена ${column.shiftNumber}, ${time}`
}

// Столбцы по датам; indexes — номера смен сервера, которые складывает столбец. shifts — вложенные столбцы.
export function demandDates(columns) {
  const dates = new Map()
  columns.forEach((column, index) => {
    if (!dates.has(column.shiftDate)) {
      dates.set(column.shiftDate, {
        key: column.shiftDate,
        label: dayjs(column.shiftDate).format('DD.MM.YYYY'),
        isCurrent: false,
        indexes: [],
        shifts: []
      })
    }
    const date = dates.get(column.shiftDate)
    date.isCurrent ||= column.isCurrent
    date.indexes.push(index)
    date.shifts.push({
      key: `${column.shiftDate}/${column.shiftNumber ?? 'day'}`,
      label: shiftLabel(column),
      isCurrent: column.isCurrent,
      indexes: [index]
    })
  })
  return [...dates.values()]
}

const groupRows = (groups, prefix, withTotals) => groups.flatMap(group => {
  const rows = group.materials.map(material => ({
    key: `${prefix}/m:${material.materialId ?? 'none'}`,
    label: materialLabel(material),
    article: material.article,
    grams: material.grams,
    totalGrams: material.totalGrams
  }))
  const title = TOTAL_TITLES[group.type]
  if (withTotals && title) {
    rows.push({ key: `${prefix}/t:${group.type}`, label: title, isTotal: true, ...group.total })
  }
  return rows
})

// По ТПА: у каждого станка заголовок и его материалы, в конце — общий итог по материалам.
export function demandRows(demand, byImm) {
  if (!demand.groups.length) return []
  if (!byImm) return groupRows(demand.groups, 'all', true)
  return [
    ...demand.imms.flatMap(imm => [
      { key: `imm:${imm.immId}`, label: imm.immName, isHeader: true },
      ...groupRows(imm.groups, `imm:${imm.immId}`, false)
    ]),
    { key: 'all', label: 'Все ТПА', isHeader: true },
    ...groupRows(demand.groups, 'all', true)
  ]
}

// Нет потребности — пустая ячейка.
export function demandCell(row, column) {
  if (row.isHeader) return ''
  const grams = column.indexes.reduce((sum, index) => sum + row.grams[index], 0)
  return grams === 0 ? '' : formatKg(grams)
}
