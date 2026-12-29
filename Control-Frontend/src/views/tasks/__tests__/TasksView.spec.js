// @vitest-environment jsdom
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises, enableAutoUnmount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus, { ElMessage } from 'element-plus'
import TasksView from '../TasksView.vue'
import TaskDetailModal from '../TaskDetailModal.vue'
import { useTasksStore } from '@/stores/tasks'
import { tasksApi } from '@/api/tasks'

// Смонтированные страницы следят за общим адресом: без размонтирования реагировали бы на чужие тесты
enableAutoUnmount(afterEach)

vi.mock('@/router', () => ({ default: { push: vi.fn() } }))
const router = vi.hoisted(() => ({ route: null, replace: vi.fn() }))
vi.mock('vue-router', async () => {
  const { reactive } = await import('vue')
  router.route = reactive({ query: {} })
  return { useRoute: () => router.route, useRouter: () => ({ replace: router.replace }) }
})
// Переход по адресу: replace меняет query, как настоящий роутер
const resetRoute = (query = {}) => {
  router.route.query = query
  router.replace.mockImplementation(({ query }) => { router.route.query = query })
}

vi.mock('@/api/tasks', () => ({
  tasksApi: {
    getList: vi.fn(() => Promise.resolve({ data: [] })),
    getById: vi.fn()
  }
}))
vi.mock('@/api/shifts', () => ({
  shiftsApi: { getShifts: vi.fn(() => Promise.resolve({ data: [] })) }
}))

function mountView() {
  return mount(TasksView, {
    global: {
      plugins: [ElementPlus],
      stubs: {
        TaskFilters: true,
        TaskProgress: true,
        TaskStatusBadge: true,
        TaskFormModal: true,
        TaskDetailModal: true,
        IssueTaskDialog: true,
        Plus: true,
        Document: true,
        Edit: true,
        Clock: true,
        Warning: true,
        TrendCharts: true,
        WarningFilled: true
      }
    }
  })
}

describe('TasksView — обновление рецепта', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    vi.spyOn(useTasksStore(), 'loadTasks').mockResolvedValue()
  })

  it('поздний ответ замены старого задания не переключает открытую карточку нового', async () => {
    const taskA = { id: 'task-a' }
    const taskB = { id: 'task-b' }
    const wrapper = mountView()
    await flushPromises()
    wrapper.vm.openDetail(taskA)
    wrapper.vm.openDetail(taskB)
    await flushPromises()

    wrapper.findComponent(TaskDetailModal).vm.$emit('recipe-changed', { id: 'task-a', recipeEdited: true })
    await flushPromises()

    expect(wrapper.findComponent(TaskDetailModal).props('task')).toEqual(taskB)
    expect(useTasksStore().loadTasks).toHaveBeenCalled()
  })
})

describe('TasksView — правка веса (PZP-24)', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    vi.spyOn(useTasksStore(), 'loadTasks').mockResolvedValue()
  })

  it('менеджер и администратор могут открыть Closed из строки', async () => {
    const { useAuthStore } = await import('@/stores/auth')
    const auth = useAuthStore()
    auth.userRole = 'Manager'
    const wrapper = mountView()
    await flushPromises()
    expect(wrapper.vm.canEditTask({ status: 'Closed' })).toBe(true)

    auth.userRole = 'Admin'
    await flushPromises()
    expect(wrapper.vm.canEditTask({ status: 'Completed' })).toBe(true)

    auth.userRole = 'Adjuster'
    await flushPromises()
    expect(wrapper.vm.canEditTask({ status: 'Closed' })).toBe(false)
  })
})

describe('TasksView — завершение наладки из карточки (BL-85)', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    vi.spyOn(useTasksStore(), 'loadTasks').mockResolvedValue()
  })

  it.each([
    ['своё задание — карточка закрывается', 'task-a', false],
    ['уже открыто другое — остаётся', 'task-b', true]
  ])('%s, список обновляется', async (_, openedId, visible) => {
    const wrapper = mountView()
    await flushPromises()
    wrapper.vm.openDetail({ id: openedId })
    await flushPromises()
    useTasksStore().loadTasks.mockClear()

    wrapper.findComponent(TaskDetailModal).vm.$emit('setup-completed', 'task-a')
    await flushPromises()

    expect(wrapper.findComponent(TaskDetailModal).props('modelValue')).toBe(visible)
    expect(useTasksStore().loadTasks).toHaveBeenCalledTimes(1)
  })
})

const task = { id: 't1', status: 'Issued', planQuantity: 10, actualQuantity: 0 }

describe('TasksView — переход из уведомления (?task=)', () => {
  let error

  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    vi.spyOn(useTasksStore(), 'loadTasks').mockResolvedValue()
    resetRoute()
    error = vi.spyOn(ElMessage, 'error').mockImplementation(() => {})
    tasksApi.getById.mockImplementation(() => Promise.resolve({ data: task }))
  })

  afterEach(() => error.mockRestore())

  const open = async () => {
    const wrapper = mountView()
    await flushPromises()
    return wrapper
  }
  const card = (wrapper) => wrapper.findComponent(TaskDetailModal)

  it('открывает карточку и убирает task из адреса; повторный переход открывает снова', async () => {
    resetRoute({ task: 't1' })
    const wrapper = await open()

    expect(tasksApi.getById).toHaveBeenCalledWith('t1')
    expect(card(wrapper).props('modelValue')).toBe(true)
    expect(card(wrapper).props('task')).toEqual(task)
    expect(router.route.query).toEqual({})

    card(wrapper).vm.$emit('update:modelValue', false)
    router.route.query = { task: 't1' }
    await flushPromises()

    expect(tasksApi.getById).toHaveBeenCalledTimes(2)
    expect(card(wrapper).props('modelValue')).toBe(true)
  })

  it('задания нет — сообщение, карточка закрыта, task убран', async () => {
    tasksApi.getById.mockImplementation(() => Promise.reject({ response: { status: 404 } }))
    resetRoute({ task: 't1' })
    const wrapper = await open()

    expect(error).toHaveBeenCalledWith('Задание не найдено')
    expect(card(wrapper).props('modelValue')).toBe(false)
    expect(router.route.query).toEqual({})
  })

  it('без параметра задание не запрашивается', async () => {
    await open()

    expect(tasksApi.getById).not.toHaveBeenCalled()
  })
})
