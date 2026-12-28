import { EFFECTIVE_STATUS } from './effectiveStatus'

export const TASK_STATUS = {
  PLANNED: 'Planned',
  ISSUED: 'Issued',
  SETUP: 'Setup',
  IN_PROGRESS: 'InProgress',
  COMPLETED: 'Completed',
  CLOSED: 'Closed'
}

export const TASK_STATUS_LABELS = {
  [TASK_STATUS.PLANNED]: 'Планируется',
  [TASK_STATUS.ISSUED]: 'Выдано',
  [TASK_STATUS.SETUP]: 'Наладка',
  [TASK_STATUS.IN_PROGRESS]: 'В работе',
  [TASK_STATUS.COMPLETED]: 'Выполнено',
  [TASK_STATUS.CLOSED]: 'Закрыто'
}

// Единая палитра статусов задания: план-график, бейджи, мобильные карточки.
// «Наладка» и «В работе» — тех же цветов, что состояния ТПА «Наладка» и «Работа».
export const TASK_STATUS_HEX = {
  [TASK_STATUS.PLANNED]: '#94a3b8',
  [TASK_STATUS.ISSUED]: '#0ea5e9',
  [TASK_STATUS.SETUP]: EFFECTIVE_STATUS.Setup.hex,
  [TASK_STATUS.IN_PROGRESS]: EFFECTIVE_STATUS.Production.hex,
  [TASK_STATUS.COMPLETED]: '#0f766e',
  [TASK_STATUS.CLOSED]: '#475569'
}

export const taskStatusHex = (status) => TASK_STATUS_HEX[status] ?? TASK_STATUS_HEX[TASK_STATUS.PLANNED]
