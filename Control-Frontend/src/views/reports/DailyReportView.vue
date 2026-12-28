<template>
  <div>
    <!-- Заголовок -->
    <div class="mb-6 flex items-center justify-between">
      <div>
        <h2 class="text-2xl font-bold text-gray-800">Картина рабочего дня</h2>
        <p class="text-gray-600 mt-1">Детальный отчёт по сменам и ТПА</p>
      </div>
      <div class="flex gap-2">
        <el-button @click="goBack">Назад</el-button>
        <el-button type="success" @click="exportExcel" :loading="exporting">
          <el-icon class="mr-1"><Download /></el-icon>
          Excel
        </el-button>
      </div>
    </div>

    <!-- Фильтры -->
    <el-card class="mb-4">
      <el-form :inline="true">
        <el-form-item label="Дата">
          <el-date-picker
            v-model="filters.date"
            type="date"
            placeholder="Выберите дату"
            value-format="YYYY-MM-DD"
            class="w-48"
          />
        </el-form-item>
        <el-form-item label="Смена">
          <el-select v-model="filters.shiftId" placeholder="Вся смена" clearable class="w-44">
            <el-option
              v-for="shift in shifts"
              :key="shift.id"
              :label="`Смена ${shift.number}: (${shift.startTime}–${shift.endTime})`"
              :value="shift.id"
            />
          </el-select>
        </el-form-item>
        <el-form-item label="ТПА">
          <el-select v-model="filters.immId" placeholder="Все" clearable class="w-48">
            <el-option
              v-for="imm in imms"
              :key="imm.id"
              :label="imm.name"
              :value="imm.id"
            />
          </el-select>
        </el-form-item>
        <el-form-item>
          <el-button type="primary" @click="loadReport">Сформировать</el-button>
        </el-form-item>
      </el-form>
    </el-card>

    <!-- Диаграмма и таблица статусов -->
    <el-card class="mb-4" v-if="reportData?.immData?.length">
      <template #header>
        <div class="flex items-center justify-between">
          <div>
            <span class="font-semibold">{{ ganttTitle }}</span>
            <span v-if="timeNote" data-test="factory-time" class="ml-3 text-sm text-gray-500">{{ timeNote }}</span>
          </div>
          <el-button v-if="activeTab === 'chart'" size="small" data-test="reset-zoom" @click="ganttRef?.resetZoom?.()">
            Сбросить масштаб
          </el-button>
        </div>
      </template>
      <el-tabs v-model="activeTab" @tab-change="onTabChange">
        <el-tab-pane label="Диаграмма" name="chart">
          <GanttChart
            ref="ganttRef"
            :data="reportData.immData"
            :shifts="shifts"
            :period-start="reportData.periodStart"
            :period-end="reportData.periodEnd"
            :time-zone="timeZone"
            :shift-selected="reportData.shiftNumber != null"
            @segment-click="onSegmentClick"
          />
        </el-tab-pane>
        <el-tab-pane label="Таблица статусов" name="table" lazy>
          <StatusTimelineTable
            ref="statusTableRef"
            :data="reportData.immData"
            :period-start="reportData.periodStart"
            :period-end="reportData.periodEnd"
            :time-zone="timeZone"
          />
        </el-tab-pane>
      </el-tabs>
    </el-card>

    <!-- Таблица -->
    <el-card v-loading="loading">
      <el-table 
        :data="reportData?.immData || []" 
        stripe 
        style="width: 100%"
        :summary-method="getSummaries"
        show-summary
      >
        <el-table-column prop="immName" label="ТПА" width="150" fixed />
        <el-table-column prop="moldName" label="Пресс-форма" min-width="180" />
        <el-table-column prop="planQuantity" label="План" width="80" align="center" />
        <el-table-column prop="actualQuantity" label="Факт" width="80" align="center" />
        <el-table-column prop="cycleCount" label="Смыкания" width="90" align="center" />
        <el-table-column
          v-for="k in HOUR_KEYS"
          :key="k"
          :label="`${EFFECTIVE_STATUS[k].label} (ч)`"
          width="110"
          align="right"
        >
          <template #default="{ row }">
            {{ toHours(row.seconds?.[k]) }}
          </template>
        </el-table-column>
        <el-table-column label="Эффективность" width="120">
          <template #default="{ row }">
            <el-tag v-if="row.efficiency != null" :type="getEfficiencyType(row.efficiency)" data-test="efficiency">
              {{ formatEfficiency(row.efficiency) }}
            </el-tag>
            <span v-else data-test="efficiency">—</span>
          </template>
        </el-table-column>
        <el-table-column label="Расход сырья (кг)" width="130">
          <template #default="{ row }">
            {{ row.rawMaterialKg?.toFixed(2) || '0.00' }}
          </template>
        </el-table-column>
        <el-table-column label="Простои по причинам" min-width="200">
          <template #default="{ row }">
            <div v-if="row.downtimeDetails?.length" class="text-xs">
              <div v-for="(detail, idx) in row.downtimeDetails" :key="idx" class="text-gray-600">
                {{ detail.reasonName || NO_REASON_LABEL }}: {{ (detail.durationSeconds / 60).toFixed(0) }} мин
              </div>
            </div>
            <span v-else class="text-gray-400">—</span>
          </template>
        </el-table-column>
      </el-table>
    </el-card>
  </div>
</template>

<script setup>
import { ref, reactive, computed, onMounted, nextTick } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import { useReportsStore } from '@/stores/reports'
import { immApi } from '@/api/imm'
import { shiftsApi } from '@/api/shifts'
import GanttChart from '@/components/reports/GanttChart.vue'
import StatusTimelineTable from '@/components/reports/StatusTimelineTable.vue'
import { buildStatusRows, findEpisodeIndex, NO_REASON_LABEL } from '@/utils/statusRows'
import dayjs from 'dayjs'
import { parseDateRange } from '@/utils/reportFilters'
import { factoryTimeZone, factoryTimeNote } from '@/utils/factoryTime'
import { toHours, formatEfficiency } from '@/utils/equipmentReport'
import { EFFECTIVE_STATUS, EFFECTIVE_STATUS_KEYS } from '@/constants/effectiveStatus'

// Колонки часов — эффективные состояния (как в «Производительности»), «Нет данных» не показываем.
const HOUR_KEYS = EFFECTIVE_STATUS_KEYS

const route = useRoute()
const router = useRouter()
const reportsStore = useReportsStore()

const loading = ref(false)
const exporting = ref(false)
const imms = ref([])
const shifts = ref([])
const reportData = ref(null)

// Сутки и смены отчёта — завода, поэтому и время здесь в поясе завода, а не браузера.
const timeZone = computed(() => factoryTimeZone(shifts.value))
const timeNote = computed(() => reportData.value
  ? factoryTimeNote(timeZone.value, reportData.value.periodStart, reportData.value.periodEnd)
  : '')

const loadedFilters = ref({ date: null, shiftId: null, immId: null })

// Вкладка сохраняется между «Сформировать»; по умолчанию — диаграмма.
const activeTab = ref('chart')
const ganttRef = ref(null)

// Пока вкладка скрыта, ширина диаграммы могла измениться (resize окна) — пересчитать при показе.
const onTabChange = (name) => {
  saveAddress()
  if (name === 'chart') nextTick(() => ganttRef.value?.resize?.())
}

const statusTableRef = ref(null)

// Клик по сегменту диаграммы — открыть таблицу статусов на его эпизоде.
// Проверяем заранее: панель таблицы ленивая, до первого показа её компонента нет.
const onSegmentClick = async ({ immId, start, end }) => {
  const { immData, periodStart, periodEnd } = reportData.value ?? {}
  const imm = immData?.find(i => i.immId === immId)
  const rows = imm ? buildStatusRows(imm.timeline, periodStart, periodEnd) : []
  if (findEpisodeIndex(rows, start, end) < 0) {
    ElMessage.info('Эпизод вне периода отчёта')
    return
  }
  activeTab.value = 'table'
  saveAddress()
  await nextTick() // ленивая панель монтируется после переключения
  await statusTableRef.value?.focusEpisode(immId, start, end)
}

// Сформированный отчёт — в адресе: из журнала простоев «Назад» возвращает к нему же
const saveAddress = () => {
  if (!loadedFilters.value.date) return
  const { date, shiftId, immId } = loadedFilters.value
  router.replace({ query: { date, ...(shiftId && { shiftId }), ...(immId && { immId }), ...(activeTab.value === 'table' && { tab: 'table' }) } })
}

const browserToday = dayjs().format('YYYY-MM-DD')
const filters = reactive({
  date: browserToday,
  shiftId: null,
  immId: null
})

onMounted(async () => {
  await Promise.all([loadImms(), loadShifts()])
  const { date, shiftId, immId, tab } = route.query
  if (!parseDateRange({ dateFrom: date, dateTo: date })) return
  filters.date = date
  filters.shiftId = shifts.value.some(s => s.id === shiftId) ? shiftId : null
  filters.immId = imms.value.some(i => i.id === immId) ? immId : null
  if (tab === 'table') activeTab.value = 'table'
  await loadReport()
})

const loadImms = async () => {
  try {
    const response = await immApi.getList({ isActive: true })
    imms.value = response.data
  } catch {
    ElMessage.error('Ошибка загрузки ТПА')
  }
}

const loadShifts = async () => {
  try {
    const response = await shiftsApi.getShifts()
    shifts.value = response.data ?? []
    // «Сегодня» — на заводе; дату, уже выбранную пользователем, не трогаем
    if (filters.date === browserToday) filters.date = dayjs().tz(timeZone.value).format('YYYY-MM-DD')
  } catch {
    shifts.value = []
    ElMessage.error('Ошибка загрузки смен: время в отчёте может быть показано неверно')
  }
}

const loadReport = async () => {
  loading.value = true
  try {
    await reportsStore.loadDailyReport({
      date: filters.date,
      shiftId: filters.shiftId || undefined,
      immId: filters.immId || undefined
    })
    reportData.value = reportsStore.dailyReport
    loadedFilters.value = { date: filters.date, shiftId: filters.shiftId, immId: filters.immId }
    saveAddress()
  } catch {
    ElMessage.error('Ошибка формирования отчёта')
  } finally {
    loading.value = false
  }
}

const exportExcel = async () => {
  exporting.value = true
  try {
    await reportsStore.exportToExcel('daily', {
      dateFrom: filters.date,
      dateTo: filters.date,
      immIds: filters.immId ? [filters.immId] : null,
      shiftId: filters.shiftId || undefined
    })
  } catch (error) {
    ElMessage.error('Ошибка экспорта')
  } finally {
    exporting.value = false
  }
}

const ganttTitle = computed(() => {
  const { date, shiftId } = loadedFilters.value
  if (!date) return 'График работы ТПА'
  const dateStr = dayjs(date).format('DD.MM.YYYY')
  if (shiftId) {
    const shift = shifts.value.find(s => s.id === shiftId)
    const shiftStr = shift ? `, Смена ${shift.number} (${shift.startTime}–${shift.endTime})` : ''
    return `График работы ТПА — ${dateStr}${shiftStr}`
  }
  return `График работы ТПА — ${dateStr}`
})

const goBack = () => {
  router.push('/reports')
}

const getEfficiencyType = (efficiency) => {
  if (efficiency >= 85) return 'success'
  if (efficiency >= 70) return 'warning'
  return 'danger'
}

const getSummaries = (param) => {
  const { columns, data } = param
  const sums = []
  
  columns.forEach((column, index) => {
    if (index === 0) {
      sums[index] = 'Итого:'
      return
    }
    
    if (['planQuantity', 'actualQuantity', 'cycleCount'].includes(column.property)) {
      const values = data.map(item => Number(item[column.property]))
      sums[index] = values.reduce((prev, curr) => prev + curr, 0)
    }
  })
  
  return sums
}
</script>