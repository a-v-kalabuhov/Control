// Сравнение строк для сортировки столбцов: пустые первыми, «ТПА-2» раньше «ТПА-10».
export const sortText = (a, b) => (a ?? '').localeCompare(b ?? '', 'ru', { numeric: true })
