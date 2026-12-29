<template>
  <div>
    <PageToolbar>
      <div class="flex flex-wrap items-center gap-2">
        <el-radio-group v-model="mode" size="small" data-test="mode">
          <el-radio-button value="imm">По ТПА</el-radio-button>
          <el-radio-button value="orders">По заказам</el-radio-button>
        </el-radio-group>
        <el-radio-group v-if="mode === 'orders'" v-model="orderFilter" size="small" aria-label="Какие заказы показать" data-test="order-filter">
          <el-radio-button v-for="f in ORDER_FILTERS" :key="f.value" :value="f.value">{{ f.label }}</el-radio-button>
        </el-radio-group>
        <el-radio-group v-model="scale" size="small">
          <el-radio-button v-for="s in SCALES" :key="s" :value="s">{{ SCALE_LABELS[s] }}</el-radio-button>
        </el-radio-group>
        <el-button-group>
          <el-button size="small" data-test="prev" @click="step(-1)">←</el-button>
          <el-button size="small" data-test="today" @click="showToday">Сегодня</el-button>
          <el-button size="small" data-test="next" @click="step(1)">→</el-button>
        </el-button-group>
        <span class="text-sm text-gray-600">Начало</span>
        <el-date-picker
          :model-value="period.from"
          type="date"
          size="small"
          format="DD.MM.YYYY"
          :clearable="false"
          style="width: 130px"
          aria-label="Первый день на диаграмме"
          data-test="period-start"
          @update:model-value="$event && (pickedAnchor = dateAnchor($event))"
        />
      </div>
      <template #description>{{ periodText }}</template>
    </PageToolbar>

    <PlanConflictsBanner
      :active-key="activeKey"
      :focus-key="focusKey"
      @select="showConflict($event)"
      @focus="focusConflict"
    />

    <OrderWarningsBanner
      v-if="mode === 'orders' && ordersBoard"
      :orders="ordersBoard.orders"
      :active-order-id="activeOrderId"
      @select="showOrder"
    />

    <GanttLegend class="mb-3" :orders="mode === 'orders'" />

    <div v-if="activeConflict" class="mb-2 flex items-center gap-2 text-sm text-gray-600" data-test="conflict-note">
      <template v-if="focusKey">
        <span>{{ mode === 'orders' ? 'Показаны заказы конфликта' : 'Показаны ТПА конфликта' }}</span>
        <el-button size="small" data-test="show-all" @click="focusKey = null">Показать все</el-button>
      </template>
      <template v-else>
        <span>Подсвечены задания конфликта</span>
        <el-button size="small" data-test="clear-highlight" @click="activeKey = null">Снять подсветку</el-button>
      </template>
    </div>

    <el-card ref="boardCard" v-loading="loading && !(mode === 'orders' ? ordersBoard : board)" class="gantt-card">
      <OrdersGanttBoard
        v-if="mode === 'orders' && ordersBoard"
        :board="ordersBoard.board"
        :orders="ordersBoard.orders"
        :from="period.from"
        :to="period.to"
        :now="now"
        :ticks="ticks"
        :highlight-ids="highlightIds"
        :active-order-id="activeOrderId"
        :filter="orderFilter"
        :only-task-ids="focusKey && activeConflict ? highlightIds : null"
        @select="openDetail"
        @open-order="openOrder"
      />
      <GanttBoard
        v-else-if="mode === 'imm' && board"
        :board="board"
        :from="period.from"
        :to="period.to"
        :now="now"
        :ticks="ticks"
        :conflicts="planConflicts.items"
        :active-conflict-key="activeKey"
        :highlight-ids="highlightIds"
        :only-imm-ids="focusKey && activeConflict ? conflictImmIds(activeConflict) : null"
        @select="openDetail"
        @show-conflict="showConflict"
      />
    </el-card>

    <OrderDetailModal v-model="orderVisible" :order-id="openedOrderId" readonly />

    <TaskDetailModal
      v-model="detailVisible"
      :task="selectedTask"
      @open-task="openTaskById"
      @edit="editTask"
      @issue="issueTask"
      @close="closeTask"
      @setup-completed="onSetupCompleted"
      @recipe-changed="onRecipeChanged"
    />
    <TaskFormModal v-model="formVisible" :task="editingTask" @success="load" />
    <IssueTaskDialog v-model="issueVisible" :task="issuingTask" @issued="load" />
  </div>
</template>

<script setup>
import { ref, computed, watch, nextTick, onMounted, onUnmounted } from 'vue'
import PageToolbar from '@/components/common/PageToolbar.vue'
import { ElMessage } from 'element-plus'
import PlanConflictsBanner from '@/components/planning/PlanConflictsBanner.vue'
import GanttBoard from '@/components/planning/GanttBoard.vue'
import OrdersGanttBoard from '@/components/planning/OrdersGanttBoard.vue'
import OrderWarningsBanner from '@/components/planning/OrderWarningsBanner.vue'
import GanttLegend from '@/components/planning/GanttLegend.vue'
import OrderDetailModal from '@/components/orders/OrderDetailModal.vue'
import TaskDetailModal from '@/views/tasks/TaskDetailModal.vue'
import TaskFormModal from '@/views/tasks/TaskFormModal.vue'
import IssueTaskDialog from '@/views/tasks/IssueTaskDialog.vue'
import { planningApi } from '@/api/planning'
import { tasksApi } from '@/api/tasks'
import { usePlanConflictsStore } from '@/stores/planConflicts'
import { useDashboardStore } from '@/stores/dashboard'
import { useTasksStore } from '@/stores/tasks'
import { apiErrorMessage } from '@/utils/apiError'
import { conflictImmIds, conflictKey, conflictSide } from '@/utils/planConflicts'
import { ORDER_FILTERS } from '@/utils/ordersBoard'
import { readCookie, writeCookie } from '@/utils/tableSort'
import { archivedTaskRefs } from '@/utils/taskIssueCheck'
import { SCALES, SCALE_LABELS, periodFor, defaultAnchor, dateAnchor, stepAnchor, periodLabel, gridTicks } from '@/utils/planningBoard'

const REFRESH_MS = 60_000

const props = defineProps({
  orderId: { type: String, default: null } // заказ, на котором открыть режим «По заказам»
})

const dashboardStore = useDashboardStore()
const tasksStore = useTasksStore()
const planConflicts = usePlanConflictsStore()

// Группировка строк: по ТПА или по заказам (PZP-07e); выбор запоминается
const MODE_COOKIE = 'gantt_mode_v1'
const mode = ref(props.orderId || readCookie(MODE_COOKIE) === 'orders' ? 'orders' : 'imm')
const ordersBoard = ref(null) // { board, orders } — ответ режима «По заказам»
const activeOrderId = ref(null)
const orderFilter = ref('all')

const scale = ref('week')
// Выбранное начало периода; null — не выбрано, начало по умолчанию своё у каждого режима
const pickedAnchor = ref(null)
const today = ref(new Date())
const anchor = computed(() => pickedAnchor.value ?? defaultAnchor(scale.value, today.value))
const now = ref(new Date())
const board = ref(null)
const loading = ref(false)

const firstShiftStart = computed(() =>
  dashboardStore.shifts.length ? Math.min(...dashboardStore.shifts.map(s => s.startMinutes)) : 0)
const period = computed(() => periodFor(scale.value, anchor.value, firstShiftStart.value))
const ticks = computed(() => gridTicks(scale.value, period.value.from, period.value.to, dashboardStore.shifts))
const periodText = computed(() => periodLabel(scale.value, period.value.from, period.value.to))

// Счётчик запросов: применяем только ответ последнего, устаревшие игнорируем
let loadSeq = 0
async function load() {
  const seq = ++loadSeq
  const byOrders = mode.value === 'orders'
  loading.value = true
  try {
    const { data: response } = await (byOrders ? planningApi.getOrdersBoard : planningApi.getBoard)({
      from: period.value.from.toISOString(),
      to: period.value.to.toISOString(),
      // Заказ из ссылки нужен на диаграмме, даже если он выполнен и его заданий в периоде нет
      ...(byOrders && props.orderId ? { orderId: props.orderId } : {})
    })
    if (seq !== loadSeq) return
    const data = byOrders ? response.board : response
    if (byOrders) ordersBoard.value = response
    else board.value = data
    now.value = new Date(data.now)
    refreshSelectedTask(data)
    planConflicts.load()
    if (pendingScroll) {
      const target = pendingScroll
      pendingScroll = null
      await scrollToConflict(target)
    }
  } catch (error) {
    if (seq !== loadSeq) return
    // Последняя загруженная доска остаётся на экране, таймер продолжает попытки
    ElMessage.error(apiErrorMessage(error, 'Не удалось загрузить план-график'))
  } finally {
    if (seq === loadSeq) loading.value = false
  }
}

function step(dir) {
  pickedAnchor.value = stepAnchor(scale.value, anchor.value, dir)
}

function showToday() {
  today.value = new Date()
  pickedAnchor.value = null
}

// Ключ-строка: новый массив в геттере срабатывал бы на каждый пересчёт period (например, загрузку смен)
watch(() => `${period.value.from.getTime()}|${period.value.to.getTime()}`, load)

watch(mode, (value) => {
  writeCookie(MODE_COOKIE, value)
  activeOrderId.value = null
  // Доска другого режима могла остаться от прежнего периода
  board.value = null
  ordersBoard.value = null
  load()
})

let timer = null
onMounted(async () => {
  // Таймер — до первого await, иначе ранний unmount оставит его без владельца
  timer = setInterval(load, REFRESH_MS)
  if (dashboardStore.shifts.length === 0) await dashboardStore.loadShifts()
  await load()
  if (props.orderId && ordersBoard.value) await showOrder(props.orderId)
})
onUnmounted(() => clearInterval(timer))

// ── Показ конфликта: период, прокрутка и подсветка, карточку не открываем — она закроет диаграмму ──
const activeKey = ref(null)
const focusKey = ref(null) // либо null, либо равен activeKey
const boardCard = ref(null)
let pendingScroll = null

const activeConflict = computed(() => planConflicts.items.find(c => conflictKey(c) === activeKey.value) ?? null)
const highlightIds = computed(() => activeConflict.value ? [activeConflict.value.task.id, activeConflict.value.other.id] : [])

// Конфликт исчез после обновления — подсветка и фокус снимаются сами
watch(activeConflict, (c) => {
  if (c) return
  activeKey.value = null
  focusKey.value = null
})

// immId — строка ТПА, к которой прокрутить; без него — задание 1
async function showConflict(conflict, immId = conflict.task.immId) {
  const key = conflictKey(conflict)
  activeKey.value = key
  if (focusKey.value !== key) focusKey.value = null
  const target = { conflict, immId }
  if (conflictSide(conflict, period.value.from, period.value.to) !== 0) {
    // Смена anchor меняет период, watch загружает доску; прокрутка — после её ответа
    pendingScroll = target
    // Неделя и месяц начинаются за сутки до пересечения — видно, что ему предшествует
    const start = new Date(conflict.overlapStart)
    pickedAnchor.value = scale.value === 'day' ? start : stepAnchor('day', start, -1)
    return
  }
  await scrollToConflict(target)
}

async function focusConflict(conflict) {
  if (!conflict) {
    focusKey.value = null
    return
  }
  focusKey.value = conflictKey(conflict)
  await showConflict(conflict)
}

async function scrollToConflict({ conflict, immId }) {
  const { id } = conflict.task.immId === immId ? conflict.task : conflict.other
  await scrollToElement(`[data-task-id="${id}"]`)
}

// Заказ на диаграмме есть всегда: активные и заказ из ссылки показываются независимо от периода
async function showOrder(orderId) {
  focusKey.value = null
  activeOrderId.value = orderId
  await scrollToElement(`[data-order-id="${orderId}"]`)
}

// Цель перехода может быть скрыта фильтром заказов — тогда он сбрасывается
async function scrollToElement(selector) {
  await nextTick()
  const find = () => boardCard.value?.$el.querySelector(selector)
  if (!find() && mode.value === 'orders' && orderFilter.value !== 'all') {
    orderFilter.value = 'all'
    await nextTick()
  }
  find()?.scrollIntoView({ block: 'center', behavior: 'smooth' })
}

const orderVisible = ref(false)
const openedOrderId = ref(null)

function openOrder(id) {
  openedOrderId.value = id
  orderVisible.value = true
}

// ── Карточка задания: правка плана — только здесь (Гантт неинтерактивный) ──────
const detailVisible = ref(false)
const selectedTask = ref(null)
const formVisible = ref(false)
const editingTask = ref(null)
const issueVisible = ref(false)
const issuingTask = ref(null)

// Открытая карточка показывает свежие данные; если задание ушло с доски — прежний снимок
function refreshSelectedTask(data) {
  if (!selectedTask.value) return
  for (const row of data.rows ?? []) {
    const item = row.tasks?.find(t => t.task.id === selectedTask.value.id)
    if (item) {
      selectedTask.value = item.task
      return
    }
  }
}

function openDetail(task) {
  selectedTask.value = task
  detailVisible.value = true
}

async function onRecipeChanged(task) {
  if (selectedTask.value?.id === task.id) selectedTask.value = task
  await load()
}

async function openTaskById(id) {
  try {
    const { data } = await tasksApi.getById(id)
    openDetail(data)
  } catch (error) {
    ElMessage.error(apiErrorMessage(error, 'Не удалось открыть задание'))
  }
}

function editTask(task) {
  detailVisible.value = false
  editingTask.value = task
  formVisible.value = true
}

async function issueTask(task) {
  let inactive
  try {
    inactive = await archivedTaskRefs(task)
  } catch {
    ElMessage.error('Не удалось проверить актуальность данных задания')
    return
  }
  if (inactive.length > 0) {
    ElMessage.warning(`Переведено в архив: ${inactive.join(', ')}. Отредактируйте задание перед выдачей.`)
    editTask(task)
    return
  }
  detailVisible.value = false
  issuingTask.value = task
  issueVisible.value = true
}

async function onSetupCompleted(taskId) {
  if (selectedTask.value?.id === taskId) detailVisible.value = false
  await load()
}

async function closeTask(task, closeReason) {
  // Стор не бросает: ошибку показывает сам и возвращает { success: false }
  const result = await tasksStore.closeTask(task.id, { closeReason })
  if (!result?.success) return
  detailVisible.value = false
  await load()
}
</script>
