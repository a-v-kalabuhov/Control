import dayjs from 'dayjs'

// Значения из данных сервера возвращаются исходной строкой: у них могут быть доли секунды,
// а округлённая граница пересечётся с соседним интервалом.

export function defaultAssignStart(shift, assignments, nowMs = Date.now()) {
  const shiftEndMs = Date.parse(shift.endAtUtc)
  const ends = assignments
    .filter(assignment => !assignment.isWorkIntervalEmpty)
    .map(assignment => assignment.unassignedAt ?? shift.endAtUtc)
  if (!ends.length) return shift.startAtUtc

  const latestEnd = ends.reduce((latest, end) => Date.parse(end) > Date.parse(latest) ? end : latest)
  if (Date.parse(latestEnd) < shiftEndMs) return latestEnd

  const isRunning = Date.parse(shift.startAtUtc) <= nowMs && nowMs < shiftEndMs
  return isRunning ? new Date(nowMs).toISOString() : shift.startAtUtc
}

export function defaultFinishAt(shift, nowMs = Date.now()) {
  // shift.state может устареть на открытой странице, поэтому сравниваем с концом смены.
  return nowMs < Date.parse(shift.endAtUtc) ? new Date(nowMs).toISOString() : shift.endAtUtc
}

export function canFinishAssignment(assignment, nowMs = Date.now()) {
  return !assignment.unassignedAt && Date.parse(assignment.workStart) <= nowMs
}

export function assignmentEndLabel(assignment, nowMs = Date.now()) {
  return Date.parse(assignment.unassignedAt) <= nowMs ? 'Завершил работу' : 'Работает до'
}

export function deleteConfirmLines(assignment) {
  const format = value => dayjs(value).format('DD.MM.YYYY HH:mm')
  const end = assignment.unassignedAt ? ` до ${format(assignment.unassignedAt)}` : ''
  return [
    'Удалить запись о работе:',
    `${assignment.operatorName} - с ${format(assignment.assignedAt)}${end}?`
  ]
}
