<template>
  <el-dialog
    v-model="visible"
    title="Задание"
    width="95%"
    :close-on-click-modal="false"
    class="mobile-task-dialog"
  >
    <div v-loading="loading">
      <!-- Статус -->
      <div class="mb-4 text-center">
        <MobileStatusBadge :status="task?.status" />
      </div>

      <!-- Информация -->
      <el-descriptions :column="1" border class="mb-4">
        <el-descriptions-item label="Оборудование">
          <div class="text-lg font-bold">{{ task?.immName }}</div>
        </el-descriptions-item>
        <el-descriptions-item label="Пресс-форма">
          <div class="text-base">{{ task?.moldName }}</div>
        </el-descriptions-item>
        <el-descriptions-item label="Изделие">
          <div class="text-base font-semibold">{{ task?.productFullArticle }}</div>
          <div v-if="productSecondary(task?.productTypeName, task?.productName)" class="text-sm text-gray-500">
            {{ productSecondary(task?.productTypeName, task?.productName) }}
          </div>
        </el-descriptions-item>
        <el-descriptions-item label="Заказчик">
          <div class="flex items-center gap-1">
            <span>{{ customerLabel }}</span>
            <el-tooltip v-if="customerMismatch" :content="customerMismatchHint">
              <el-icon class="text-amber-500" data-test="customer-mismatch"><Warning /></el-icon>
            </el-tooltip>
          </div>
        </el-descriptions-item>
        <el-descriptions-item label="Рецепт">
          <template v-if="task?.recipeIngredients?.length">
            <div
              v-for="row in task.recipeIngredients"
              :key="row.id"
              :class="recipeSumOk ? 'text-base' : 'text-base text-red-600'"
            >
              {{ row.materialArticle }} — {{ formatPercent(row.percent) }} %
            </div>
          </template>
          <span v-else>—</span>
        </el-descriptions-item>
        <el-descriptions-item label="Тарная единица">
          {{ task?.packagingUnit ? `${task.packagingUnit} шт.` : '—' }}
        </el-descriptions-item>
        <el-descriptions-item label="План">
          <div class="text-xl font-bold text-primary-600">{{ task?.planQuantity }} шт</div>
        </el-descriptions-item>
        <el-descriptions-item label="Факт">
          <div class="text-xl font-bold" :class="progressColor">{{ task?.actualQuantity || 0 }} шт</div>
        </el-descriptions-item>
        <el-descriptions-item label="Прогресс">
          <el-progress 
            :percentage="progressPercent" 
            :stroke-width="16"
            :status="progressStatus"
          />
        </el-descriptions-item>
        <el-descriptions-item label="Норматив наладки">
          {{ task ? formatDuration((task.plannedSetupMinutes ?? 0) * 60) : '—' }}
        </el-descriptions-item>
        <el-descriptions-item label="Выдано">
          {{ formatDate(task?.issuedAt) }}
        </el-descriptions-item>
        <el-descriptions-item label="Наладчик">
          {{ task?.personnelName || '—' }}
        </el-descriptions-item>
      </el-descriptions>

      <!-- BL-21: годные детали наладки -->
      <SetupGoodBlock
        v-if="visible && task?.status === 'InProgress'"
        :task="task"
        @changed="$emit('setup-good-changed')"
      />

      <!-- Примечание -->
      <el-alert
        v-if="task?.note"
        title="Примечание"
        type="info"
        :closable="false"
        class="mb-4"
      >
        {{ task.note }}
      </el-alert>

      <!-- Кнопки: Выдано -->
      <div v-if="task?.status === 'Issued'" class="mt-4">
        <el-button
          type="success"
          size="large"
          class="w-full h-14 text-lg"
          @click="$emit('start', task)"
        >
          <el-icon class="mr-1"><VideoPlay /></el-icon>
          Начать
        </el-button>
      </div>

      <!-- Кнопки: Наладка -->
      <div v-else-if="task?.status === 'Setup'" class="mt-4 space-y-3">
        <!-- Индикатор верификации пресс-формы -->
        <div
          class="flex items-center gap-2 rounded-lg px-3 py-2 text-sm"
          :class="task?.moldVerifiedAt ? 'bg-green-50 text-green-700' : 'bg-orange-50 text-orange-700'"
        >
          <el-icon>
            <CircleCheck v-if="task?.moldVerifiedAt" />
            <Warning v-else />
          </el-icon>
          <span v-if="task?.moldVerifiedAt">
            Пресс-форма верифицирована ({{ formatDate(task.moldVerifiedAt) }})
          </span>
          <span v-else>Пресс-форма не отсканирована</span>
        </div>

        <el-button
          type="primary"
          size="large"
          class="w-full h-14 text-lg"
          @click="$emit('complete-setup', task)"
        >
          <el-icon class="mr-1"><CircleCheck /></el-icon>
          Завершить наладку
        </el-button>
        <el-button
          type="danger"
          plain
          size="large"
          class="w-full h-12"
          @click="$emit('cancel-setup', task)"
        >
          Отменить наладку
        </el-button>
      </div>

      <!-- Кнопки: В работе -->
      <div v-else-if="task?.status === 'InProgress'" class="grid grid-cols-2 gap-3 mt-4">
        <el-button
          type="primary"
          size="large"
          class="h-14 text-lg"
          @click="$emit('complete', task)"
        >
          <el-icon class="mr-1"><CircleCheck /></el-icon>
          Завершить
        </el-button>

        <el-button
          type="warning"
          size="large"
          class="h-14 text-lg"
          @click="openDowntime"
        >
          <el-icon class="mr-1"><Clock /></el-icon>
          Простой
        </el-button>

        <el-button
          type="success"
          plain
          size="large"
          class="h-14 text-lg col-span-2"
          @click="$emit('add-quantity', task)"
        >
          <el-icon class="mr-1"><Plus /></el-icon>
          Продолжить выпуск
        </el-button>

        <el-button
          v-if="canClose"
          type="info"
          size="large"
          class="h-14 text-lg col-span-2"
          @click="$emit('close', task)"
        >
          <el-icon class="mr-1"><DocumentDelete /></el-icon>
          Закрыть
        </el-button>
      </div>

      <!-- Кнопка Закрыть для Completed -->
      <div v-else-if="task?.status === 'Completed' && canClose" class="mt-4">
        <el-button
          type="info"
          size="large"
          class="w-full h-14 text-lg"
          @click="$emit('close', task)"
        >
          <el-icon class="mr-1"><DocumentDelete /></el-icon>
          Закрыть
        </el-button>
      </div>
    </div>
  </el-dialog>

  <!-- Диалог простоя -->
  <el-dialog
    v-model="downtimeVisible"
    title="Простой"
    width="95%"
  >
    <el-form label-position="top">
      <el-form-item label="Причина простоя">
        <el-select v-model="downtimeReason" class="w-full" size="large">
          <el-option
            v-for="reason in mobileStore.downtimeReasons"
            :key="reason.id"
            :label="reason.name"
            :value="reason.id"
          />
        </el-select>
      </el-form-item>
    </el-form>

    <template #footer>
      <el-button 
        v-if="mobileStore.activeDowntime?.immId !== task?.immId"
        type="warning" 
        size="large"
        class="w-full h-12"
        @click="startDowntime"
      >
        Начать простой
      </el-button>
      <el-button 
        v-else
        type="success" 
        size="large"
        class="w-full h-12"
        @click="stopDowntime"
      >
        Завершить простой
      </el-button>
    </template>
  </el-dialog>
</template>

<script setup>
import { ref, computed } from 'vue'
import { ElMessage } from 'element-plus'
import { useMobileStore } from '@/stores/mobile'
import { useAuthStore } from '@/stores/auth'
import MobileStatusBadge from '@/components/mobile/MobileStatusBadge.vue'
import SetupGoodBlock from '@/components/mobile/SetupGoodBlock.vue'
import { formatDuration } from '@/utils/taskPlan'
import { productSecondary } from '@/utils/productLabel'
import { formatPercent, isRecipeSumOk } from '@/utils/recipe'
import { taskCustomer, hasTaskCustomerMismatch } from '@/utils/taskCustomer'
import dayjs from 'dayjs'

const props = defineProps({
  modelValue: {
    type: Boolean,
    default: false
  },
  task: {
    type: Object,
    default: null
  }
})

const emit = defineEmits(['update:modelValue', 'start', 'complete', 'complete-setup', 'cancel-setup', 'close', 'add-quantity', 'setup-good-changed'])

const mobileStore = useMobileStore()
const authStore = useAuthStore()

const visible = computed({
  get: () => props.modelValue,
  set: (value) => emit('update:modelValue', value)
})

const loading = ref(false)
const downtimeVisible = ref(false)
const downtimeReason = ref(null)

const progressPercent = computed(() => {
  if (!props.task?.planQuantity || props.task.planQuantity === 0) return 0
  return Math.min(100, Math.round((props.task.actualQuantity / props.task.planQuantity) * 100))
})

const progressStatus = computed(() => {
  if (progressPercent.value >= 100) return 'success'
  if (progressPercent.value >= 75) return ''
  if (progressPercent.value >= 50) return 'warning'
  return 'exception'
})

const progressColor = computed(() => {
  if (progressPercent.value >= 100) return 'text-green-600'
  if (progressPercent.value >= 75) return 'text-blue-600'
  if (progressPercent.value >= 50) return 'text-yellow-600'
  return 'text-red-600'
})

const recipeSumOk = computed(() => isRecipeSumOk(props.task?.recipeIngredients ?? []))

const customerLabel = computed(() => taskCustomer(props.task) || '—')
const customerMismatch = computed(() => hasTaskCustomerMismatch(props.task))
const customerMismatchHint = computed(() =>
  `В заказе: ${props.task?.orderCustomer}; в типе изделия: ${props.task?.productTypeCompany}`)

const canClose = computed(() => {
  return ['Completed', 'InProgress'].includes(props.task?.status) && 
         (authStore.isManager || authStore.isAdmin)
})

const formatDate = (date) => {
  if (!date) return '—'
  return dayjs(date).format('DD.MM.YYYY HH:mm')
}

const openDowntime = () => {
  downtimeReason.value = null
  downtimeVisible.value = true
}

const startDowntime = async () => {
  if (!downtimeReason.value) {
    ElMessage.warning('Выберите причину простоя')
    return
  }

  const result = await mobileStore.startDowntime(props.task.immId, downtimeReason.value)
  if (result.success) {
    downtimeVisible.value = false
  }
}

const stopDowntime = async () => {
  const result = await mobileStore.stopDowntime(props.task.immId)
  if (result.success) {
    downtimeVisible.value = false
  }
}
</script>

<style scoped>
.mobile-task-dialog :deep(.el-dialog__body) {
  @apply p-4;
}

.mobile-task-dialog :deep(.el-button) {
  @apply min-h-[48px];
}

.mobile-task-dialog :deep(.el-input__wrapper),
.mobile-task-dialog :deep(.el-select .el-input__wrapper) {
  @apply min-h-[48px];
}
</style>