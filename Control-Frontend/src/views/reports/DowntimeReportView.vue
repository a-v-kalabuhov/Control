<template>
  <div>
    <!-- Заголовок -->
    <div class="mb-6 flex items-center justify-between">
      <div>
        <h2 class="text-2xl font-bold text-gray-800">Анализ простоев</h2>
        <p class="text-gray-600 mt-1">Часы и число простоев за период</p>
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
        <el-form-item v-if="hasArchived" label="Архивные ТПА" data-test="archive-filter">
          <!-- @change, а не watch: watch затёр бы ТПА, прочитанные из адреса -->
          <el-radio-group v-model="archiveMode" @change="selectAll">
            <el-radio-button value="exclude">Нет</el-radio-button>
            <el-radio-button value="include">Да</el-radio-button>
            <el-radio-button value="only">Только</el-radio-button>
          </el-radio-group>
        </el-form-item>
        <el-form-item label="ТПА">
          <el-select
            v-model="selectedImmIds"
            multiple
            collapse-tags
            collapse-tags-tooltip
            filterable
            placeholder="Выберите ТПА"
            class="w-72"
          >
            <el-option
              v-for="imm in immOptions"
              :key="imm.id"
              :label="imm.isActive ? imm.name : `${imm.name} (архив)`"
              :value="imm.id"
            />
          </el-select>
        </el-form-item>
        <el-form-item label="Литейщики">
          <el-select
            v-model="selectedOperators"
            multiple
            collapse-tags
            collapse-tags-tooltip
            filterable
            clearable
            placeholder="Все"
            class="w-64"
            data-test="operator-filter"
          >
            <el-option label="Не назначен" :value="NO_OPERATOR" />
            <el-option
              v-for="o in operators"
              :key="o.id"
              :label="o.isActive ? o.fullName : `${o.fullName} (архив)`"
              :value="o.id"
            />
          </el-select>
        </el-form-item>
        <el-form-item>
          <el-tooltip :disabled="selectedImmIds.length > 0" content="Выберите ТПА" placement="top">
            <el-button type="primary" @click="loadReport()" :disabled="!canLoad" data-test="load-report">Сформировать</el-button>
          </el-tooltip>
        </el-form-item>
      </el-form>
    </el-card>

    <!-- Отчёт сформирован с другими фильтрами -->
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
      <template v-if="summary">
        <el-card class="mb-4">
          <p class="text-lg font-semibold">
            Всего {{ formatHours(summary.seconds) }} · {{ formatDowntimeCount(summary.eventCount) }}
          </p>
          <p class="text-sm text-gray-500 mb-3">
            Часы взяты из журнала простоев и могут отличаться от «Производительности оборудования»
            <span v-if="byOperator" class="block" data-test="operator-note">
              Засчитано только время, когда на ТПА были назначены выбранные литейщики
            </span>
          </p>
          <el-empty v-if="summary.reasons.length === 0" description="Нет простоев за период" />
          <DowntimeReasonBars v-else :reasons="summary.reasons" :active-key="activeKey" @select="selectReason" />
        </el-card>

        <el-card v-if="activeReason" v-loading="detailsLoading" class="min-h-[120px]">
          <div v-if="detailsError" class="flex items-center gap-3">
            <span class="text-red-600">Не удалось загрузить простои</span>
            <el-button size="small" @click="loadDetails" data-test="retry-details">Повторить</el-button>
          </div>
          <DowntimeReasonDetails
            v-else-if="details"
            :key="activeKey"
            :reason="activeReason"
            :details="details"
            :period="period"
            :by-operator="byOperator"
          />
        </el-card>
      </template>
    </div>
  </div>
</template>

<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue'
import { useRoute, useRouter, onBeforeRouteLeave } from 'vue-router'
import { ElMessage } from 'element-plus'
import { useReportsStore } from '@/stores/reports'
import { immApi } from '@/api/imm'
import { reportsApi } from '@/api/reports'
import DowntimeReasonBars from '@/components/reports/DowntimeReasonBars.vue'
import DowntimeReasonDetails from '@/components/reports/DowntimeReasonDetails.vue'
import { selectedIdsParam } from '@/utils/equipmentReport'
import { immOptionsFor, parseReportFilters, reportFiltersQuery } from '@/utils/reportFilters'
import { formatHours, formatDowntimeCount, reasonKey } from '@/utils/downtimeReport'

const route = useRoute()
const router = useRouter()
const reportsStore = useReportsStore()

// Фильтры формы; начальные значения берутся из адреса после загрузки списка ТПА.
const dateRange = ref(null)
const archiveMode = ref('exclude')
const allImms = ref([])
const selectedImmIds = ref([])

// Литейщики: пусто — без отбора. «Не назначен» — время, когда на ТПА никого не было.
const NO_OPERATOR = 'none'
const operators = ref([])
const selectedOperators = ref([])
const operatorParams = () => ({
  operatorIds: selectedOperators.value.filter(id => id !== NO_OPERATOR),
  withoutOperator: selectedOperators.value.includes(NO_OPERATOR)
})

const hasArchived = computed(() => allImms.value.some(i => !i.isActive))
const immOptions = computed(() => immOptionsFor(allImms.value, archiveMode.value))
const selectAll = () => {
  selectedImmIds.value = immOptions.value.map(i => i.id)
}

const canLoad = computed(() => !!dateRange.value && selectedImmIds.value.length > 0)

const requestParams = () => ({
  dateFrom: dateRange.value[0],
  dateTo: dateRange.value[1],
  immIds: selectedIdsParam(selectedImmIds.value, immOptions.value),
  archive: archiveMode.value,
  ...(operatorParams().operatorIds.length && { operatorIds: operatorParams().operatorIds }),
  ...(operatorParams().withoutOperator && { withoutOperator: true })
})

const filtersKey = () => JSON.stringify({
  dateRange: dateRange.value,
  archive: archiveMode.value,
  immIds: [...selectedImmIds.value].sort(),
  operators: [...selectedOperators.value].sort()
})

const loading = ref(false)
const summary = ref(null)
// Фильтры сформированного отчёта: по ним берутся детали и ссылка в журнал, а не по форме.
const appliedParams = ref(null)
const appliedFiltersKey = ref(null)
const isStale = computed(() => summary.value !== null && appliedFiltersKey.value !== filtersKey())
const period = computed(() => ({ dateFrom: appliedParams.value.dateFrom, dateTo: appliedParams.value.dateTo }))

const byOperator = computed(() => !!(appliedParams.value?.operatorIds || appliedParams.value?.withoutOperator))

const activeReason = ref(null)
const activeKey = computed(() => (activeReason.value ? reasonKey(activeReason.value) : null))
const details = ref(null)
const detailsLoading = ref(false)
const detailsError = ref(false)

// Ответы могут прийти не в порядке запросов: показывается только ответ на последний.
let reportRequest = 0
let detailsRequest = 0
// Уход начинается раньше размонтирования: пока грузится чанк следующей страницы, компонент ещё жив
let left = false
onBeforeRouteLeave(() => {
  left = true
})

onUnmounted(() => {
  left = true
  reportRequest++
  detailsRequest++
})

// Адрес повторяет отчёт и раскрытую причину: «Назад» из журнала возвращает их же
const saveAddress = (params) => router.replace({
  query: { ...reportFiltersQuery(params), ...(activeKey.value && { reason: activeKey.value }) }
})

const closeDetails = () => {
  detailsRequest++
  activeReason.value = null
  details.value = null
  detailsLoading.value = false
  detailsError.value = false
}

// openReason — ключ причины, которую раскрыть после загрузки (из адреса)
const loadReport = async (openReason = null) => {
  if (!canLoad.value) return
  const request = ++reportRequest
  const params = requestParams()
  const key = filtersKey()
  closeDetails()
  if (!openReason) saveAddress(params)
  summary.value = null
  loading.value = true
  try {
    const { data } = await reportsApi.getDowntimes(params)
    if (request !== reportRequest) return
    appliedParams.value = params
    appliedFiltersKey.value = key
    summary.value = data
    const reason = openReason && data.reasons.find(r => reasonKey(r) === openReason)
    if (reason) selectReason(reason)
    else if (openReason) saveAddress(params)
  } catch {
    if (request === reportRequest) ElMessage.error('Ошибка загрузки отчёта')
  } finally {
    if (request === reportRequest) loading.value = false
  }
}

const loadDetails = async () => {
  const request = ++detailsRequest
  const { reasonId } = activeReason.value
  details.value = null
  detailsError.value = false
  detailsLoading.value = true
  try {
    const { data } = await reportsApi.getDowntimeDetails({
      ...appliedParams.value,
      // Строкой, как пришла: Date потерял бы точность момента расчёта
      asOf: summary.value.asOf,
      ...(reasonId === null ? { withoutReason: true } : { reasonId })
    })
    if (request === detailsRequest) details.value = data
  } catch {
    if (request === detailsRequest) detailsError.value = true
  } finally {
    if (request === detailsRequest) detailsLoading.value = false
  }
}

const selectReason = (reason) => {
  if (reasonKey(reason) === activeKey.value) closeDetails()
  else {
    activeReason.value = reason
    loadDetails()
  }
  saveAddress(appliedParams.value)
}

onMounted(async () => {
  const operatorsLoaded = reportsApi.getDowntimeOperators().then(r => r.data).catch(() => null)
  let imms
  try {
    const { data } = await immApi.getList()
    imms = [...data].sort((a, b) => a.name.localeCompare(b.name))
  } catch {
    if (!left) ElMessage.error('Ошибка загрузки списка ТПА')
    return
  }
  const loadedOperators = await operatorsLoaded
  // Пользователь ушёл, пока грузился список: запись адреса вернула бы его назад
  if (left) return
  allImms.value = imms
  const filters = parseReportFilters(route.query, imms)
  dateRange.value = filters.dateRange
  archiveMode.value = filters.archive
  selectedImmIds.value = filters.immIds
  if (!loadedOperators) ElMessage.error('Ошибка загрузки списка литейщиков')
  operators.value = loadedOperators ?? []
  selectedOperators.value = parseOperators(route.query, operators.value)
  await loadReport(typeof route.query.reason === 'string' ? route.query.reason : null)
})

const parseOperators = (query, list) => [
  ...(query.withoutOperator === 'true' ? [NO_OPERATOR] : []),
  ...[query.operatorIds].flat().filter(id => list.some(o => o.id === id))
]

const exporting = ref(false)

const exportExcel = async () => {
  exporting.value = true
  try {
    await reportsStore.exportToExcel('downtimes', requestParams())
  } finally {
    exporting.value = false
  }
}

const goBack = () => {
  router.push('/reports')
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
