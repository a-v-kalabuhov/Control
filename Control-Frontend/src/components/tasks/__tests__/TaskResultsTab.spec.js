// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus from 'element-plus'

vi.mock('@/api/tasks', () => ({
  tasksApi: { getResults: vi.fn() }
}))
vi.mock('@/api/dashboard', () => ({
  dashboardApi: { getTaskResults: vi.fn() }
}))
vi.mock('@/api/shiftStaffing', () => ({
  shiftStaffingApi: { task: vi.fn() }
}))

import { tasksApi } from '@/api/tasks'
import { dashboardApi } from '@/api/dashboard'
import { shiftStaffingApi } from '@/api/shiftStaffing'
import TaskResultsTab from '../TaskResultsTab.vue'

const completed = () => ({
  releaseStarted: true,
  releaseFrom: '2026-10-14T13:09:00Z',
  releaseTo: '2026-10-15T16:41:00Z',
  inProgress: false,
  output: {
    planQuantity: 100, actualQuantity: 110, defectQuantity: 4,
    goodQuantity: 106, overrunQuantity: 10, deviationReason: 'Перевыпуск по просьбе мастера'
  },
  cycles: {
    count: 567, avgInjectionSeconds: 12.84, plannedInjectionSeconds: 55,
    avgFullCycleSeconds: 66, plannedFullCycleSeconds: 60,
    avgCushion: 410.25, minCushion: 400, maxCushion: 420
  },
  time: { windowSeconds: 3600, productionSeconds: 1800, downtimeSeconds: 1200, downtimeCount: 4, offlineSeconds: 600 }
})

function mountTab() {
  return mount(TaskResultsTab, {
    props: { taskId: 't1' },
    global: { plugins: [ElementPlus] }
  })
}

const rowText = (w, testId) => w.find(`[data-test="${testId}"]`).text()

describe('TaskResultsTab', () => {
  beforeEach(() => { vi.clearAllMocks() })
  afterEach(() => { vi.useRealTimers(); vi.restoreAllMocks() })

  it('выпуск не начат — одна строка, без блоков', async () => {
    tasksApi.getResults.mockResolvedValue({ data: { releaseStarted: false, inProgress: false } })
    const w = mountTab()
    await flushPromises()

    expect(tasksApi.getResults).toHaveBeenCalledWith('t1')
    expect(w.text()).toContain('Выпуск ещё не начат')
    expect(w.find('[data-test="output"]').exists()).toBe(false)
  })

  it.each([[20, true], [0, false]])('выпуск не начат, брак при наладке %i — подпись видна: %s', async (value, shown) => {
    tasksApi.getResults.mockResolvedValue({
      data: { releaseStarted: false, inProgress: false, setupDefectQuantity: value }
    })
    const w = mountTab()
    await flushPromises()

    expect(w.text()).toContain('Выпуск ещё не начат')
    const line = w.find('[data-test="setup-defect"]')
    expect(line.exists()).toBe(shown)
    if (shown) expect(line.text()).toBe('Брак при наладке: 20')
  })

  it('выпуск: план, выпущено, брак, годных, перевыпуск, причина', async () => {
    tasksApi.getResults.mockResolvedValue({ data: completed() })
    const w = mountTab()
    await flushPromises()

    const out = rowText(w, 'output')
    expect(out).toContain('100')
    expect(out).toContain('110')
    expect(out).toContain('106')
    expect(out).toContain('10')
    expect(out).toContain('Перевыпуск по просьбе мастера')
  })

  it('без перевыпуска и причины — «—» и строки причины нет', async () => {
    const data = completed()
    data.output.overrunQuantity = 0
    data.output.deviationReason = null
    tasksApi.getResults.mockResolvedValue({ data })
    const w = mountTab()
    await flushPromises()

    expect(w.find('[data-test="overrun"]').text()).toBe('—')
    expect(w.find('[data-test="deviation-reason"]').exists()).toBe(false)
  })

  it('циклы: факт, эталон и отклонение со знаком и цветом', async () => {
    tasksApi.getResults.mockResolvedValue({ data: completed() })
    const w = mountTab()
    await flushPromises()

    const inj = rowText(w, 'cycle-injection')
    expect(inj).toContain('12.8 с')
    expect(inj).toContain('55')
    expect(inj).toContain('−77 %')
    expect(w.find('[data-test="cycle-injection"] [data-test="deviation"]').classes()).toContain('text-green-600')

    const full = rowText(w, 'cycle-full')
    expect(full).toContain('66.0 с')
    expect(full).toContain('+10 %')
    expect(w.find('[data-test="cycle-full"] [data-test="deviation"]').classes()).toContain('text-red-600')
    expect(rowText(w, 'cycles-header')).toContain('567')
  })

  it('подушка: среднее, мин и макс', async () => {
    tasksApi.getResults.mockResolvedValue({ data: completed() })
    const w = mountTab()
    await flushPromises()

    const text = rowText(w, 'cushion')
    expect(text).toContain('410.3')
    expect(text).toContain('мин 400.0')
    expect(text).toContain('макс 420.0')
  })

  it('подушка не измерялась — строки нет', async () => {
    const data = completed()
    data.cycles.avgCushion = data.cycles.minCushion = data.cycles.maxCushion = null
    tasksApi.getResults.mockResolvedValue({ data })
    const w = mountTab()
    await flushPromises()

    expect(w.find('[data-test="cushion"]').exists()).toBe(false)
  })

  it('нет среднего или эталона — «—»', async () => {
    const data = completed()
    data.cycles.avgInjectionSeconds = null
    data.cycles.plannedFullCycleSeconds = null
    tasksApi.getResults.mockResolvedValue({ data })
    const w = mountTab()
    await flushPromises()

    expect(w.find('[data-test="cycle-injection"] [data-test="deviation"]').text()).toBe('—')
    expect(w.find('[data-test="cycle-full"] [data-test="deviation"]').text()).toBe('—')
  })

  it('время выпуска: длительности, проценты, количество простоев', async () => {
    tasksApi.getResults.mockResolvedValue({ data: completed() })
    const w = mountTab()
    await flushPromises()

    expect(rowText(w, 'time-Production')).toContain('30 мин')
    expect(rowText(w, 'time-Production')).toContain('50 %')
    expect(rowText(w, 'time-Downtime')).toContain('Простои (4)')
    expect(rowText(w, 'time-Downtime')).toContain('33 %')
    expect(rowText(w, 'time-Offline')).toContain('Нет связи')
    expect(rowText(w, 'time-Offline')).toContain('17 %')
  })

  it('задание в работе — пометка «в работе» и обновление раз в минуту', async () => {
    // Только таймеры компонента: flushPromises из test-utils ходит через setImmediate — его не подменяем
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
    tasksApi.getResults.mockResolvedValue({ data: { ...completed(), inProgress: true } })
    const w = mountTab()
    await flushPromises()

    expect(w.text()).toContain('в работе')
    expect(tasksApi.getResults).toHaveBeenCalledTimes(1)

    await vi.advanceTimersByTimeAsync(60_000)
    expect(tasksApi.getResults).toHaveBeenCalledTimes(2)

    w.unmount()
    await vi.advanceTimersByTimeAsync(60_000)
    expect(tasksApi.getResults).toHaveBeenCalledTimes(2)   // таймер снят
  })

  it('завершённое задание не опрашивается повторно', async () => {
    // Только таймеры компонента: flushPromises из test-utils ходит через setImmediate — его не подменяем
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
    tasksApi.getResults.mockResolvedValue({ data: completed() })
    mountTab()
    await flushPromises()

    await vi.advanceTimersByTimeAsync(120_000)
    expect(tasksApi.getResults).toHaveBeenCalledTimes(1)
  })

  it('ошибка первой загрузки — сообщение и «Повторить», повтор загружает данные', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => {})
    tasksApi.getResults.mockRejectedValueOnce(new Error('500'))
    const w = mountTab()
    await flushPromises()

    expect(w.text()).toContain('Не удалось загрузить итоги')
    expect(w.find('[data-test="output"]').exists()).toBe(false)

    tasksApi.getResults.mockResolvedValue({ data: completed() })
    const retry = w.findAll('button').find(b => b.text() === 'Повторить')
    await retry.trigger('click')
    await flushPromises()

    expect(tasksApi.getResults).toHaveBeenCalledTimes(2)
    expect(w.text()).not.toContain('Не удалось загрузить итоги')
    expect(w.find('[data-test="output"]').exists()).toBe(true)
  })

  it('сбой фонового обновления — прежние данные остаются, опрос продолжается', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => {})
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
    tasksApi.getResults.mockResolvedValueOnce({ data: { ...completed(), inProgress: true } })
    const w = mountTab()
    await flushPromises()
    tasksApi.getResults.mockRejectedValueOnce(new Error('500'))

    await vi.advanceTimersByTimeAsync(60_000)
    expect(tasksApi.getResults).toHaveBeenCalledTimes(2)
    expect(w.find('[data-test="output"]').exists()).toBe(true)
    expect(w.text()).not.toContain('Не удалось загрузить итоги')

    tasksApi.getResults.mockResolvedValue({ data: { ...completed(), inProgress: true } })
    await vi.advanceTimersByTimeAsync(60_000)
    expect(tasksApi.getResults).toHaveBeenCalledTimes(3)
  })

  it('литейщик загружает результаты через endpoint с проверкой текущей смены', async () => {
    dashboardApi.getTaskResults.mockResolvedValue({ data: { releaseStarted: false, inProgress: false } })
    const w = mount(TaskResultsTab, {
      props: { taskId: 't1', operator: true },
      global: { plugins: [ElementPlus] }
    })
    await flushPromises()

    expect(dashboardApi.getTaskResults).toHaveBeenCalledWith('t1')
    expect(tasksApi.getResults).not.toHaveBeenCalled()
    expect(w.text()).toContain('Выпуск ещё не начат')
  })

  it('staffingItemId загружает results из shiftStaffingApi.task без tasks/dashboard APIs', async () => {
    shiftStaffingApi.task.mockResolvedValue({
      data: { task: { id: 't1' }, results: completed() }
    })
    const w = mount(TaskResultsTab, {
      props: { taskId: 't1', staffingItemId: 'item-1' },
      global: { plugins: [ElementPlus] }
    })
    await flushPromises()

    expect(shiftStaffingApi.task).toHaveBeenCalledWith('item-1', 't1')
    expect(tasksApi.getResults).not.toHaveBeenCalled()
    expect(dashboardApi.getTaskResults).not.toHaveBeenCalled()
    expect(rowText(w, 'output')).toContain('110')
  })

  it('staffing-режим сохраняет silent refresh inProgress раз в 60 секунд и cleanup', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
    shiftStaffingApi.task.mockResolvedValue({
      data: { task: { id: 't1' }, results: { ...completed(), inProgress: true } }
    })
    const w = mount(TaskResultsTab, {
      props: { taskId: 't1', staffingItemId: 'item-1' },
      global: { plugins: [ElementPlus] }
    })
    await flushPromises()

    await vi.advanceTimersByTimeAsync(60_000)
    expect(shiftStaffingApi.task).toHaveBeenCalledTimes(2)
    expect(tasksApi.getResults).not.toHaveBeenCalled()
    expect(dashboardApi.getTaskResults).not.toHaveBeenCalled()

    w.unmount()
    await vi.advanceTimersByTimeAsync(60_000)
    expect(shiftStaffingApi.task).toHaveBeenCalledTimes(2)
  })

  it.each([[9, true], [0, false]])('брак при наладке %i — подпись видна: %s', async (value, shown) => {
    const data = completed()
    data.output.setupDefectQuantity = value
    tasksApi.getResults.mockResolvedValue({ data })
    const w = mountTab()
    await flushPromises()

    const line = w.find('[data-test="setup-defect"]')
    expect(line.exists()).toBe(shown)
    expect(w.text().includes('Брак при наладке')).toBe(shown)
    if (shown) expect(line.text()).toBe('Брак при наладке: 9')
    // обычный брак не меняется
    expect(rowText(w, 'output')).toMatch(/Брак\s*4/)
  })
})
