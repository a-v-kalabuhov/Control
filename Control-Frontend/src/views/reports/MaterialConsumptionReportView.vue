<template>
  <div>
    <!-- Заголовок -->
    <div class="mb-6 flex items-center justify-between">
      <div>
        <h2 class="text-2xl font-bold text-gray-800">Расход материалов</h2>
        <p class="text-gray-600 mt-1">План, факт и отклонение от нормы</p>
      </div>
      <div class="flex gap-2">
        <el-button @click="goBack">Назад</el-button>
        <el-button type="success" @click="exportExcel" :loading="exporting" :disabled="!canLoad" data-test="export-excel">
          <el-icon class="mr-1"><Download /></el-icon>
          Excel
        </el-button>
      </div>
    </div>

    <!-- Фильтры -->
    <el-card class="mb-4">
      <el-form :inline="true" class="report-filters">
        <el-form-item label="Период">
          <el-date-picker
            v-model="dateRange"
            type="daterange"
            range-separator="—"
            start-placeholder="Начало"
            end-placeholder="Окончание"
            value-format="YYYY-MM-DD"
            class="w-64"
          />
        </el-form-item>
        <el-form-item>
          <el-button type="primary" @click="loadReport" :loading="loading" :disabled="!canLoad" data-test="load-report">
            Сформировать
          </el-button>
        </el-form-item>
      </el-form>
    </el-card>

    <!-- Отчёт сформирован за другой период -->
    <el-alert
      v-if="isStale"
      data-test="stale-hint"
      type="warning"
      show-icon
      :closable="false"
      class="mb-4"
      title="Фильтры изменены — нажмите «Сформировать», чтобы обновить отчёт"
    />

    <div v-loading="loading" class="min-h-[120px]" :class="{ 'stale-report': isStale }">
      <template v-if="report">
        <MaterialReportWarnings :warnings="report.warnings" class="mb-4" @open-task="openTask" />

        <el-empty v-if="report.groups.length === 0" description="Нет данных за период" />
        <template v-else>
          <MaterialConsumptionTable :groups="report.groups" class="mb-4" />
          <MaterialDeviationTable
            :deviations="report.deviations"
            :unclosed-shift-count="report.unclosedShiftCount"
            @open-task="openTask"
          />
        </template>
      </template>
    </div>

    <p class="text-sm text-gray-500 mt-4">Расход при наладке и при работе без задания не учитывается</p>

    <TaskDetailModal v-model="taskVisible" :task="selectedTask" readonly />
  </div>
</template>

<script setup>
import { ref, computed, onMounted } from 'vue'
import { useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import dayjs from 'dayjs'
import { useReportsStore } from '@/stores/reports'
import { tasksApi } from '@/api/tasks'
import MaterialConsumptionTable from '@/components/reports/MaterialConsumptionTable.vue'
import MaterialDeviationTable from '@/components/reports/MaterialDeviationTable.vue'
import MaterialReportWarnings from '@/components/reports/MaterialReportWarnings.vue'
import TaskDetailModal from '@/views/tasks/TaskDetailModal.vue'

const router = useRouter()
const reportsStore = useReportsStore()

const loading = ref(false)
const exporting = ref(false)
// Последние 7 суток включая сегодня; очищенный выбор дат — null.
const dateRange = ref([dayjs().subtract(6, 'day').format('YYYY-MM-DD'), dayjs().format('YYYY-MM-DD')])

const canLoad = computed(() => !!dateRange.value)
const report = computed(() => reportsStore.materialsReport)

// Даты уходят календарными строками YYYY-MM-DD: время или пояс сдвинули бы сутки на сервере.
const requestParams = () => ({ dateFrom: dateRange.value[0], dateTo: dateRange.value[1] })

// Период, за который сформирован показанный отчёт: при расхождении отчёт помечается устаревшим.
const filtersKey = () => JSON.stringify(dateRange.value)
const loadedFiltersKey = ref(null)
const isStale = computed(() => loadedFiltersKey.value !== null && loadedFiltersKey.value !== filtersKey())

const loadReport = async () => {
  if (!canLoad.value) return
  loading.value = true
  const key = filtersKey()
  try {
    const { success } = await reportsStore.loadMaterialsReport(requestParams())
    loadedFiltersKey.value = success ? key : null
  } finally {
    loading.value = false
  }
}

onMounted(loadReport)

const exportExcel = async () => {
  exporting.value = true
  try {
    await reportsStore.exportToExcel('materials', requestParams())
  } finally {
    exporting.value = false
  }
}

const goBack = () => {
  router.push('/reports')
}

const selectedTask = ref(null)
const taskVisible = ref(false)
// Ответы могут прийти не в порядке кликов: открывается только последнее выбранное задание.
let taskRequest = 0

const openTask = async (taskId) => {
  const request = ++taskRequest
  try {
    const { data } = await tasksApi.getById(taskId)
    if (request !== taskRequest) return
    selectedTask.value = data
    taskVisible.value = true
  } catch {
    if (request === taskRequest) ElMessage.error('Ошибка загрузки задания')
  }
}
</script>

<style scoped>
/* Отступ под полями = отступу над ними (padding карточки); при переносе строк — row-gap */
.report-filters {
  @apply flex flex-wrap gap-y-3;
}
.report-filters :deep(.el-form-item) {
  @apply mb-0;
}

/* Показанный отчёт не соответствует текущим фильтрам */
.stale-report {
  opacity: 0.5;
  transition: opacity 0.2s;
}
</style>
