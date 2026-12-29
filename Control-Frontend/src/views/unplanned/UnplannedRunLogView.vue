<template>
  <div>
    <PageToolbar>
      <el-form :inline="true">
        <el-form-item label="Период">
          <el-date-picker
            v-model="filters.dateRange"
            type="daterange"
            start-placeholder="С"
            end-placeholder="По"
            value-format="YYYY-MM-DD"
            class="w-72"
          />
        </el-form-item>
        <el-form-item label="ТПА">
          <el-select v-model="filters.immId" placeholder="Все машины" clearable class="w-48">
            <el-option
              v-for="imm in imms"
              :key="imm.id"
              :label="imm.name"
              :value="imm.id"
            />
          </el-select>
        </el-form-item>
        <el-form-item>
          <el-button type="primary" @click="load">Найти</el-button>
        </el-form-item>
      </el-form>
    </PageToolbar>

    <el-table :data="runs" v-loading="loading" border stripe empty-text="Эпизодов не найдено">
      <el-table-column label="ТПА" prop="immName" min-width="140" sortable :sort-method="sortBy.imm" />
      <el-table-column label="Начало" min-width="160" sortable :sort-method="sortBy.start">
        <template #default="{ row }">{{ formatDt(row.startTime) }}</template>
      </el-table-column>
      <el-table-column label="Конец" min-width="160" sortable :sort-method="sortBy.end">
        <template #default="{ row }">{{ row.endTime ? formatDt(row.endTime) : '—' }}</template>
      </el-table-column>
      <el-table-column label="Циклов" prop="cycleCount" width="120" align="center" sortable />
      <el-table-column label="Статус" min-width="200" sortable :sort-method="sortBy.status">
        <template #default="{ row }">{{ formatRunStatus(row) }}</template>
      </el-table-column>
      <el-table-column label="Наладчик" prop="personnelName" min-width="160" sortable :sort-method="sortBy.personnel">
        <template #default="{ row }">{{ row.personnelName ?? '—' }}</template>
      </el-table-column>
      <el-table-column v-if="canEdit" label="Действие" width="160">
        <template #default="{ row }">
          <el-button size="small" type="primary" @click="openAssign(row)">Назначить</el-button>
        </template>
      </el-table-column>
    </el-table>

    <el-dialog v-model="assignVisible" title="Назначить задание эпизоду" width="520px">
      <el-select v-model="selectedTaskId" placeholder="Выберите задание" class="w-full">
        <el-option
          v-for="c in candidates"
          :key="c.taskId"
          :value="c.taskId"
          :label="(c.recommended ? '★ ' : '') + c.label + (c.personnelName ? ` · ${c.personnelName}` : '')"
        />
      </el-select>
      <p v-if="recommendedLabel" class="text-sm text-gray-500 mt-2">
        Рекомендуется: примыкает к заданию «{{ recommendedLabel }}»
      </p>
      <template #footer>
        <el-button @click="assignVisible = false">Отмена</el-button>
        <el-button type="primary" :disabled="!selectedTaskId" @click="confirmAssign">Назначить</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup>
import { ref, reactive, computed, onMounted } from 'vue'
import { useRoute, onBeforeRouteUpdate } from 'vue-router'
import PageToolbar from '@/components/common/PageToolbar.vue'
import { ElMessage } from 'element-plus'
import dayjs from 'dayjs'
import { unplannedRunsApi } from '@/api/unplannedRuns'
import { immApi } from '@/api/imm'
import { usePermissions } from '@/composables/usePermissions'
import { formatRunStatus } from './unplannedRunFormat'
import { sortText } from '@/utils/sortText'
import { parseDateRange } from '@/utils/reportFilters'

// Observer — только чтение (BL-43); запись защищена на бэкенде
const { canAccess } = usePermissions()
const canEdit = computed(() => canAccess(['Admin', 'Manager']))

const route = useRoute()
const runs = ref([])
const imms = ref([])
const today = () => dayjs().format('YYYY-MM-DD')
const filters = reactive({
  dateRange: [today(), today()],
  immId: null
})
const loading = ref(false)
const assignVisible = ref(false)
const candidates = ref([])
const selectedTaskId = ref(null)
const currentRun = ref(null)

const recommendedLabel = computed(() => candidates.value.find(c => c.recommended)?.label ?? '')

// Незаконченный эпизод в «Конец» считается самым поздним
const endOf = (row) => (row.endTime ? Date.parse(row.endTime) : Number.MAX_SAFE_INTEGER)
const sortBy = {
  imm: (a, b) => sortText(a.immName, b.immName),
  start: (a, b) => Date.parse(a.startTime) - Date.parse(b.startTime),
  end: (a, b) => endOf(a) - endOf(b),
  status: (a, b) => sortText(formatRunStatus(a), formatRunStatus(b)),
  personnel: (a, b) => sortText(a.personnelName, b.personnelName)
}

function formatDt(v) {
  return new Date(v).toLocaleString('ru-RU')
}

// Ответы могут прийти не в порядке запросов: показывается только ответ на последний
let runsRequest = 0

async function load() {
  const request = ++runsRequest
  loading.value = true
  try {
    const params = {}
    if (filters.dateRange?.length === 2) {
      // Сутки — в поясе браузера: строку даты сервер посчитал бы UTC
      params.from = dayjs(filters.dateRange[0]).startOf('day').toISOString()
      params.to = dayjs(filters.dateRange[1]).endOf('day').toISOString()
    }
    if (filters.immId) params.immId = filters.immId

    const { data } = await unplannedRunsApi.getList(params)
    if (request === runsRequest) runs.value = data
  } catch (e) {
    if (request === runsRequest) ElMessage.error('Не удалось загрузить журнал')
  } finally {
    if (request === runsRequest) loading.value = false
  }
}

async function openAssign(row) {
  currentRun.value = row
  selectedTaskId.value = null
  try {
    const { data } = await unplannedRunsApi.getCandidates(row.id)
    candidates.value = data
    selectedTaskId.value = data.find(c => c.recommended)?.taskId ?? null
    assignVisible.value = true
  } catch (e) {
    ElMessage.error('Не удалось загрузить кандидатов')
  }
}

async function confirmAssign() {
  try {
    await unplannedRunsApi.assign(currentRun.value.id, selectedTaskId.value)
    ElMessage.success('Задание назначено')
    assignVisible.value = false
    await load()
  } catch (e) {
    ElMessage.error(e.response?.data ?? 'Ошибка назначения')
  }
}

async function loadImms() {
  try {
    const { data } = await immApi.getList({ isActive: true })
    imms.value = data
  } catch (e) {
    ElMessage.error('Ошибка загрузки ТПА')
  }
}

// Период и ТПА берутся из адреса; чего в нём нет, то сбрасывается на значение по умолчанию
function applyQuery(query) {
  filters.dateRange = parseDateRange(query) ?? [today(), today()]
  filters.immId = typeof query.immId === 'string' && query.immId ? query.immId : null
  return load()
}

onMounted(() => Promise.all([loadImms(), applyQuery(route.query)]))

// Не watch(route.query): он сработал бы и при уходе со страницы.
// Без await: переход не должен ждать загрузки.
onBeforeRouteUpdate((to) => {
  applyQuery(to.query)
})
</script>
