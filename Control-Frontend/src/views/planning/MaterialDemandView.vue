<template>
  <div>
    <div class="mb-6 flex items-center justify-between">
      <div>
        <h2 class="text-2xl font-bold text-gray-800">Потребность в сырье</h2>
        <p class="text-gray-600 mt-1">Сколько пластиков и красителей понадобится по плану заданий, кг</p>
      </div>
      <div class="flex gap-2">
        <el-button
          v-for="format in EXPORTS"
          :key="format.type"
          :loading="exporting === format.type"
          :disabled="!demand || isStale || !!exporting"
          :data-test="`export-${format.type}`"
          @click="exportFile(format)"
        >
          <el-icon class="mr-1"><Download /></el-icon>
          {{ format.label }}
        </el-button>
      </div>
    </div>

    <el-card class="mb-4">
      <el-form :inline="true" class="demand-filters">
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
          <el-button type="primary" :loading="loading" :disabled="!dateRange" data-test="load" @click="load">
            Сформировать
          </el-button>
        </el-form-item>
        <el-form-item label="Столбцы">
          <el-radio-group v-model="columnMode" data-test="column-mode">
            <el-radio-button value="date">По датам</el-radio-button>
            <el-radio-button value="shift">По сменам</el-radio-button>
          </el-radio-group>
        </el-form-item>
        <el-form-item label="Строки">
          <el-radio-group v-model="rowMode" data-test="row-mode">
            <el-radio-button value="all">Все материалы</el-radio-button>
            <el-radio-button value="imm">По ТПА</el-radio-button>
          </el-radio-group>
        </el-form-item>
      </el-form>
    </el-card>

    <el-alert
      v-if="isStale"
      data-test="stale-hint"
      type="warning"
      show-icon
      :closable="false"
      class="mb-4"
      title="Период изменён — нажмите «Сформировать», чтобы обновить таблицу"
    />

    <div v-loading="loading" class="min-h-[120px]" :class="{ 'opacity-50': isStale }">
      <template v-if="demand">
        <MaterialReportWarnings :warnings="demand.warnings" class="mb-4" @open-task="openTask" />

        <el-empty
          v-if="!demand.columns.length"
          description="Все смены периода прошли. Расход за прошлые даты — в отчёте «Расход материалов»"
        />
        <el-empty v-else-if="!rows.length" description="На этот период потребности в сырье нет" />
        <el-card v-else>
          <!-- key: при смене вида столбцов el-table иначе смешивает старые и новые -->
          <el-table :key="columnMode" :data="rows" row-key="key" :row-class-name="rowClass" style="width: 100%">
            <el-table-column label="Материал" min-width="220" fixed>
              <template #default="{ row }">
                <div>{{ row.label }}</div>
                <div v-if="row.article" class="text-xs text-gray-500">{{ row.article }}</div>
              </template>
            </el-table-column>
            <el-table-column label="Итого, кг" min-width="110" align="right" fixed>
              <template #default="{ row }">{{ row.isHeader ? '' : formatKg(row.totalGrams) }}</template>
            </el-table-column>
            <template v-if="columnMode === 'date'">
              <el-table-column
                v-for="date in dates"
                :key="date.key"
                :label="columnLabel(date)"
                min-width="120"
                align="right"
              >
                <template #default="{ row }">{{ demandCell(row, date) }}</template>
              </el-table-column>
            </template>
            <template v-else>
              <el-table-column v-for="date in dates" :key="date.key" :label="date.label" align="center">
                <el-table-column
                  v-for="shift in date.shifts"
                  :key="shift.key"
                  :label="columnLabel(shift)"
                  min-width="130"
                  align="right"
                >
                  <template #default="{ row }">{{ demandCell(row, shift) }}</template>
                </el-table-column>
              </el-table-column>
            </template>
          </el-table>
        </el-card>
      </template>
    </div>

    <p class="text-sm text-gray-500 mt-4">
      Потребность по плану заданий, без складских остатков и без запаса на брак и наладку. Идущая смена — только
      с указанного времени и до её конца
    </p>

    <TaskDetailModal v-model="taskVisible" :task="selectedTask" readonly />
  </div>
</template>

<script setup>
import { ref, computed, onMounted } from 'vue'
import { ElMessage } from 'element-plus'
import dayjs from 'dayjs'
import { planningApi } from '@/api/planning'
import { tasksApi } from '@/api/tasks'
import { downloadBlob } from '@/utils/downloadBlob'
import { formatKg } from '@/utils/materialReport'
import { demandCell, demandDates, demandRows } from '@/utils/materialDemand'
import MaterialReportWarnings from '@/components/reports/MaterialReportWarnings.vue'
import TaskDetailModal from '@/views/tasks/TaskDetailModal.vue'

const EXPORTS = [
  { type: 'excel', label: 'Excel', extension: 'xlsx' },
  { type: 'pdf', label: 'PDF', extension: 'pdf' }
]

const demand = ref(null)
const loading = ref(false)
const exporting = ref(null)
// До первого ответа период неизвестен: начало (дату идущей смены) определяет сервер.
const dateRange = ref(null)
const columnMode = ref('date')
const rowMode = ref('all')

const dates = computed(() => demandDates(demand.value.columns))
const rows = computed(() => demandRows(demand.value, rowMode.value === 'imm'))
const isStale = computed(() => !!demand.value
  && (dateRange.value?.[0] !== demand.value.dateFrom || dateRange.value?.[1] !== demand.value.dateTo))

// Идущая смена считается с момента формирования; время — в поясе браузера.
// Пробел неразрывный: пометка переносится целиком.
const columnLabel = (column) =>
  column.isCurrent ? `${column.label} (с\u00a0${dayjs(demand.value.now).format('HH:mm')})` : column.label
const rowClass = ({ row }) => row.isHeader ? 'font-semibold demand-header' : row.isTotal ? 'font-semibold' : ''

const load = async () => {
  loading.value = true
  try {
    const params = dateRange.value ? { dateFrom: dateRange.value[0], dateTo: dateRange.value[1] } : {}
    const { data } = await planningApi.getMaterialDemand(params)
    demand.value = data
    dateRange.value = [data.dateFrom, data.dateTo]
  } catch (error) {
    demand.value = null
    const message = error.response?.status === 400 ? error.response.data : null
    ElMessage.error(typeof message === 'string' ? message : 'Ошибка загрузки потребности в сырье')
  } finally {
    loading.value = false
  }
}

onMounted(load)

const exportFile = async ({ type, extension }) => {
  exporting.value = type
  const { dateFrom, dateTo } = demand.value
  try {
    const { data } = await planningApi.exportMaterialDemand(type, { dateFrom, dateTo })
    downloadBlob(data, `material-demand-${dateFrom}-${dateTo}.${extension}`)
  } catch {
    ElMessage.error('Ошибка выгрузки потребности в сырье')
  } finally {
    exporting.value = null
  }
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
.demand-filters {
  @apply flex flex-wrap gap-y-3;
}
.demand-filters :deep(.el-form-item) {
  @apply mb-0;
}
:deep(.demand-header) {
  --el-table-tr-bg-color: var(--el-fill-color-light);
}
</style>
