<template>
  <el-dialog v-model="visible" :title="title" width="900px">
    <div v-loading="loading">
      <div class="mb-4 flex items-center gap-4">
        <span
          class="inline-flex items-center px-2.5 py-0.5 rounded-full text-xs font-medium"
          :class="`${getOrderStatusMeta(order?.status).bg} ${getOrderStatusMeta(order?.status).text}`"
        >
          {{ getOrderStatusMeta(order?.status).label }}
        </span>
        <span class="text-gray-500 text-sm">Завершить до: {{ formatDate(order?.dueDate) }}</span>
        <el-button v-if="ganttLink" class="ml-auto" size="small" data-test="show-on-gantt" @click="$emit('show-on-gantt', orderId)">
          Показать на план-графике
        </el-button>
      </div>

      <el-descriptions :column="4" border class="mb-4">
        <el-descriptions-item label="Заказано">{{ number(order?.quantity) }}</el-descriptions-item>
        <el-descriptions-item label="Выпущено">{{ number(order?.producedQuantity) }}</el-descriptions-item>
        <el-descriptions-item label="Брак">{{ number(order?.defectQuantity) }}</el-descriptions-item>
        <el-descriptions-item label="Годных">{{ number(order?.goodQuantity) }}</el-descriptions-item>
        <!-- План важен, пока заказ не закрыт: из него видно, откуда предупреждение «Не хватает заданий» -->
        <template v-if="isOrderActive">
          <el-descriptions-item label="Запланировано">
            <span data-test="planned">{{ number(plannedQuantity) }}</span>
          </el-descriptions-item>
          <el-descriptions-item label="Не выпущено">
            <span data-test="not-produced">{{ number(notProducedQuantity) }}</span>
          </el-descriptions-item>
          <el-descriptions-item label="Не хватает в плане" :span="2">
            <span :class="order.shortageQuantity > 0 && 'text-orange-700 font-semibold'" data-test="shortage">{{ number(order.shortageQuantity) }}</span>
          </el-descriptions-item>
        </template>
      </el-descriptions>
      <p v-if="order?.setupDefectQuantity > 0" data-test="setup-defect" class="text-sm mb-4">
        <span class="text-gray-500">Брак при наладке:</span> {{ order.setupDefectQuantity }}
      </p>
      <el-progress :percentage="progressPercentage" class="mb-6" />

      <div class="flex justify-between items-center mb-2">
        <span class="font-semibold">Задания</span>
        <div v-if="canEdit" class="flex gap-2">
          <!-- el-tooltip не получает события от disabled-кнопки — нужна обёртка -->
          <el-tooltip
            :disabled="isOrderActive"
            content="Задание можно создать только для активного заказа"
          >
            <span>
              <el-button
                size="small"
                type="primary"
                :disabled="!isOrderActive"
                @click="openCreateTask"
              >
                Создать задание
              </el-button>
            </span>
          </el-tooltip>
          <el-tooltip
            :disabled="isOrderActive"
            content="Привязать задание можно только к активному заказу"
          >
            <span>
              <el-button size="small" :disabled="!isOrderActive" @click="openAttachDialog">
                Привязать существующее
              </el-button>
            </span>
          </el-tooltip>
        </div>
      </div>
      <el-table border :data="order?.tasks ?? []" stripe style="width: 100%">
        <el-table-column prop="immName" label="ТПА" />
        <el-table-column prop="productFullArticle" label="Изделие" />
        <el-table-column prop="moldName" label="ПФ" />
        <el-table-column prop="planQuantity" label="План" width="90" align="center" />
        <el-table-column prop="actualQuantity" label="Факт" width="90" align="center" />
        <el-table-column prop="defectQuantity" label="Брак" width="90" align="center" />
        <el-table-column label="Статус" width="120">
          <template #default="{ row }">{{ row.status }}</template>
        </el-table-column>
        <el-table-column v-if="canEdit" label="" width="110" fixed="right">
          <template #default="{ row }">
            <el-button size="small" type="danger" @click="detach(row)">Отвязать</el-button>
          </template>
        </el-table-column>
      </el-table>
    </div>

    <el-dialog v-model="attachDialogVisible" title="Привязать задание" width="480px" append-to-body>
      <el-select
        v-model="selectedTaskId"
        filterable
        placeholder="Выберите задание"
        class="w-full"
        :loading="attachLoading"
      >
        <el-option
          v-for="t in attachableTasks"
          :key="t.id"
          :label="`${t.immName} / ${t.moldName} / ${t.productFullArticle}`"
          :value="t.id"
        />
      </el-select>
      <template #footer>
        <el-button @click="attachDialogVisible = false">Отмена</el-button>
        <el-button type="primary" :disabled="!selectedTaskId" @click="attach">Привязать</el-button>
      </template>
    </el-dialog>

    <TaskFormModal
      v-if="lockedOrder"
      v-model="taskFormVisible"
      :locked-order="lockedOrder"
      append-to-body
      @success="onTaskCreated"
    />
  </el-dialog>
</template>

<script setup>
import { ref, computed, watch } from 'vue'
import { ElMessage } from 'element-plus'
import dayjs from 'dayjs'
import { useAuthStore } from '@/stores/auth'
import { ordersApi } from '@/api/orders'
import { tasksApi } from '@/api/tasks'
import { getOrderStatusMeta } from '@/constants/orderStatus'
import { apiErrorMessage } from '@/utils/apiError'
import TaskFormModal from '@/views/tasks/TaskFormModal.vue'

const props = defineProps({
  modelValue: {
    type: Boolean,
    default: false
  },
  orderId: {
    type: String,
    default: null
  },
  // Кнопка «Показать на план-графике» — только в карточке, открытой со страницы «Заказы»
  ganttLink: {
    type: Boolean,
    default: false
  },
  // Только просмотр при любой роли (карточка с план-графика)
  readonly: {
    type: Boolean,
    default: false
  }
})

const emit = defineEmits(['update:modelValue', 'updated', 'show-on-gantt'])

const loading = ref(false)
const order = ref(null)
const attachDialogVisible = ref(false)
const attachLoading = ref(false)
const attachableTasks = ref([])
const selectedTaskId = ref(null)
const taskFormVisible = ref(false)

const authStore = useAuthStore()
// Observer — только чтение (PZP-07a)
const canEdit = computed(() => !props.readonly && (authStore.isManager || authStore.isAdmin))

const visible = computed({
  get: () => props.modelValue,
  set: (value) => emit('update:modelValue', value)
})

const progressPercentage = computed(() => {
  if (!order.value) return 0
  return Math.min(100, Math.round(order.value.progressPercent ?? 0))
})

const isOrderActive = computed(() => order.value?.status === 'Active')
// Пока грузится другой заказ, в order ещё прежний — его номер в заголовок не ставим
const title = computed(() => {
  const o = order.value
  if (!o || o.id !== props.orderId) return 'Карточка заказа'
  return `Карточка заказа № ${o.number}${o.orderDate ? ` от ${formatDate(o.orderDate)}` : ''}`
})
const plannedQuantity = computed(() => (order.value?.finishedGoodQuantity ?? 0) + (order.value?.unfinishedPlanQuantity ?? 0))
// Сколько годных из запланированного ещё предстоит выпустить; перевыпуск не даёт минуса
const notProducedQuantity = computed(() => Math.max(plannedQuantity.value - (order.value?.goodQuantity ?? 0), 0))
const number = (n) => (n ?? 0).toLocaleString('ru-RU')

// Идентификация заказа для формы задания; остаток и связанные задания она уточняет через getById.
const lockedOrder = computed(() =>
  order.value
    ? {
        id: order.value.id,
        number: order.value.number,
        productId: order.value.productId,
        productTypeId: order.value.productTypeId,
        productFullArticle: order.value.productFullArticle
      }
    : null
)

watch(
  () => props.modelValue,
  (isOpen) => {
    if (isOpen && props.orderId) loadOrder()
  },
  { immediate: true }
)

function formatDate(date) {
  return date ? dayjs(date).format('DD.MM.YYYY') : '—'
}

async function loadOrder() {
  loading.value = true
  try {
    const { data } = await ordersApi.getById(props.orderId)
    order.value = data
  } catch (error) {
    ElMessage.error(apiErrorMessage(error, 'Ошибка загрузки заказа'))
  } finally {
    loading.value = false
  }
}

async function detach(row) {
  try {
    await ordersApi.detachTask(props.orderId, row.taskId)
    ElMessage.success('Задание отвязано')
    await loadOrder()
    emit('updated')
  } catch (error) {
    ElMessage.error(apiErrorMessage(error, 'Ошибка отвязки задания'))
  }
}

async function openAttachDialog() {
  selectedTaskId.value = null
  attachDialogVisible.value = true
  attachLoading.value = true
  try {
    const { data } = await tasksApi.getList()
    attachableTasks.value = data.filter(
      (t) => !t.orderId && t.productId === order.value?.productId
    )
  } catch (error) {
    attachableTasks.value = []
    ElMessage.error(apiErrorMessage(error, 'Не удалось загрузить задания для привязки'))
  } finally {
    attachLoading.value = false
  }
}

async function attach() {
  if (!selectedTaskId.value) return
  try {
    await ordersApi.attachTask(props.orderId, selectedTaskId.value)
    ElMessage.success('Задание привязано')
    attachDialogVisible.value = false
    await loadOrder()
    emit('updated')
  } catch (error) {
    ElMessage.error(apiErrorMessage(error, 'Ошибка привязки задания'))
  }
}

function openCreateTask() {
  taskFormVisible.value = true
}

async function onTaskCreated() {
  await loadOrder()
  emit('updated')
}
</script>
