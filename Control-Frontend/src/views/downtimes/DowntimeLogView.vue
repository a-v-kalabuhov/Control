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
              v-for="imm in immOptions"
              :key="imm.id"
              :label="imm.isActive ? imm.name : `${imm.name} (архив)`"
              :value="imm.id"
            />
          </el-select>
        </el-form-item>
        <el-form-item>
          <el-checkbox v-model="filters.withoutReason">Без причины</el-checkbox>
        </el-form-item>
        <el-form-item>
          <el-button type="primary" @click="search">Найти</el-button>
        </el-form-item>
      </el-form>
      <template #description>История остановок оборудования с разбивкой по причинам</template>
    </PageToolbar>

    <!-- Таблица -->
    <el-card v-loading="loading">
      <el-table border ref="tableRef" :data="events" :row-class-name="rowClass" stripe style="width: 100%" empty-text="Простоев не найдено">
        <el-table-column prop="immName" label="ТПА" width="160" sortable :sort-method="sortBy.imm" />
        <el-table-column label="Начало" width="170" sortable :sort-method="sortBy.start">
          <template #default="{ row }">
            {{ formatDateTime(row.startTime) }}
          </template>
        </el-table-column>
        <el-table-column label="Конец" width="170" sortable :sort-method="sortBy.end">
          <template #default="{ row }">
            <span v-if="row.endTime">{{ formatDateTime(row.endTime) }}</span>
            <el-tag v-else type="warning" size="small">Активный</el-tag>
          </template>
        </el-table-column>
        <el-table-column label="Длительность" width="150" align="center" sortable :sort-method="sortBy.duration">
          <template #default="{ row }">
            {{ row.endTime ? formatDuration(row.durationSeconds) : '—' }}
          </template>
        </el-table-column>
        <el-table-column label="Причина" min-width="200" sortable :sort-method="sortBy.reason">
          <template #default="{ row }">
            {{ row.reasonName || '—' }}
          </template>
        </el-table-column>
        <el-table-column v-if="canEdit" label="Действия" width="160" fixed="right">
          <template #default="{ row }">
            <el-button size="small" @click="openEditDialog(row)">
              Изменить причину
            </el-button>
          </template>
        </el-table-column>
      </el-table>

      <div v-if="events.length" class="mt-3 text-sm text-gray-500">
        Записей: {{ events.length }}
      </div>
    </el-card>

    <!-- Диалог изменения причины -->
    <el-dialog v-model="editDialog.visible" title="Изменить причину простоя" width="440px">
      <el-form label-width="80px">
        <el-form-item label="ТПА">
          <span class="font-medium">{{ editDialog.event?.immName }}</span>
        </el-form-item>
        <el-form-item label="Начало">
          <span>{{ formatDateTime(editDialog.event?.startTime) }}</span>
        </el-form-item>
        <el-form-item label="Причина">
          <el-select v-model="editDialog.reasonId" placeholder="Выберите причину" class="w-full">
            <el-option
              v-for="reason in reasons"
              :key="reason.id"
              :label="reason.name"
              :value="reason.id"
            >
              <span>{{ reason.name }}</span>
              <el-tag
                :type="reason.type === 'Planned' ? 'success' : 'danger'"
                size="small"
                class="ml-2"
              >
                {{ reason.type === 'Planned' ? 'Плановый' : 'Аварийный' }}
              </el-tag>
            </el-option>
          </el-select>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="editDialog.visible = false">Отмена</el-button>
        <el-button type="primary" :loading="editDialog.saving" @click="saveReason">
          Сохранить
        </el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup>
import { ref, reactive, computed, nextTick, onMounted } from 'vue'
import PageToolbar from '@/components/common/PageToolbar.vue'
import { useRoute, onBeforeRouteUpdate } from 'vue-router'
import { ElMessage } from 'element-plus'
import dayjs from 'dayjs'
import { downtimeApi } from '@/api/downtime'
import { immApi } from '@/api/imm'
import { usePermissions } from '@/composables/usePermissions'
import { journalTarget } from '@/utils/journalLink'
import { parseDateRange } from '@/utils/reportFilters'

const route = useRoute()

// Observer — только чтение (BL-43); запись защищена на бэкенде
const { canAccess } = usePermissions()
const canEdit = computed(() => canAccess(['Admin', 'Manager']))

const loading = ref(false)
const events = ref([])
const allImms = ref([])
const reasons = ref([])

const today = () => dayjs().format('YYYY-MM-DD')

const filters = reactive({
  dateRange: [today(), today()],
  immId: null,
  withoutReason: false
})

// Архивный ТПА попадает в список, только если на него ведёт адрес
const addressImmId = ref(null)
const immOptions = computed(() => allImms.value.filter(i => i.isActive || i.id === addressImmId.value))

// Записи, к которым вёл адрес (из отчёта): подсвечены, первая прокручена в видимую область
const tableRef = ref(null)
const target = ref(null)
const rowClass = ({ row }) => (target.value?.(row) ? 'journal-target' : '')

const showTarget = async () => {
  if (!target.value) return
  if (!events.value.some(target.value)) {
    ElMessage.info('В журнале нет записи об этом простое')
    return
  }
  await nextTick()
  tableRef.value?.$el.querySelector('.journal-target')?.scrollIntoView({ block: 'center', behavior: 'smooth' })
}

const editDialog = reactive({
  visible: false,
  event: null,
  reasonId: null,
  saving: false
})

// null — список не загрузился: проверить ТПА из адреса нечем, он берётся как есть
let immsLoaded
let addressRequest = 0

const loadImms = async () => {
  try {
    const response = await immApi.getList()
    allImms.value = response.data
    return response.data
  } catch {
    ElMessage.error('Ошибка загрузки ТПА')
    return null
  }
}

// Фильтры берутся из адреса целиком: чего в нём нет, то сбрасывается на значение по умолчанию
const applyQuery = async (query) => {
  const request = ++addressRequest
  loading.value = true
  const imms = await immsLoaded
  if (request !== addressRequest) return
  const { immId } = query
  const known = typeof immId === 'string' && (!imms || imms.some(i => i.id === immId))
  addressImmId.value = known ? immId : null
  filters.immId = addressImmId.value
  filters.dateRange = parseDateRange(query) ?? [today(), today()]
  filters.withoutReason = query.withoutReason === 'true'
  target.value = journalTarget(query)
  if (await loadEvents()) await showTarget()
}

// Новый поиск — уже не про запись из отчёта
const search = () => {
  target.value = null
  return loadEvents()
}

onMounted(() => {
  immsLoaded = loadImms()
  applyQuery(route.query)
  // Причины нужны только диалогу правки
  if (canEdit.value) loadReasons()
})

// Не watch(route.query): он сработал бы и при уходе со страницы.
// Без await: переход не должен ждать загрузки.
onBeforeRouteUpdate((to) => {
  applyQuery(to.query)
})

const loadReasons = async () => {
  try {
    const response = await downtimeApi.getReasons({ isActive: true })
    reasons.value = response.data
  } catch {
    ElMessage.error('Ошибка загрузки причин простоев')
  }
}

// Ответы могут прийти не в порядке запросов: показывается только ответ на последний
let eventsRequest = 0
// «Без причины» того поиска, чей результат в таблице: флажок могли изменить и не нажать «Найти»
let shownWithoutReason = false

// true — показан ответ этого запроса
const loadEvents = async () => {
  const request = ++eventsRequest
  const { withoutReason } = filters
  loading.value = true
  try {
    const params = { eventType: 'Downtime' }
    if (filters.dateRange?.length === 2) {
      // Сутки — в поясе браузера: конец периода — начало дня после последнего
      const [from, to] = filters.dateRange
      params.from = dayjs(from).startOf('day').toISOString()
      params.to = dayjs(to).add(1, 'day').startOf('day').toISOString()
    }
    if (filters.immId) params.immId = filters.immId
    if (withoutReason) params.withoutReason = true

    const response = await downtimeApi.getEvents(params)
    if (request !== eventsRequest) return
    events.value = response.data
    shownWithoutReason = withoutReason
    return true
  } catch {
    if (request === eventsRequest) ElMessage.error('Ошибка загрузки журнала простоев')
  } finally {
    if (request === eventsRequest) loading.value = false
  }
}

const openEditDialog = (event) => {
  editDialog.event = event
  editDialog.reasonId = event.reasonId ?? null
  editDialog.visible = true
}

const saveReason = async () => {
  if (!editDialog.reasonId) {
    ElMessage.warning('Выберите причину')
    return
  }
  editDialog.saving = true
  try {
    const response = await downtimeApi.updateEvent(editDialog.event.id, { reasonId: editDialog.reasonId })
    const idx = events.value.findIndex(e => e.id === editDialog.event.id)
    if (idx !== -1) {
      if (shownWithoutReason && response.data.reasonId) events.value.splice(idx, 1)
      else events.value[idx] = response.data
    }
    editDialog.visible = false
    ElMessage.success('Причина обновлена')
  } catch {
    ElMessage.error('Ошибка сохранения')
  } finally {
    editDialog.saving = false
  }
}

// Сортировка на клиенте: сервер отдаёт журнал за период целиком.
// Незаконченный простой в «Конец» и «Длительность» считается самым большим.
const byText = (a, b) => (a ?? '').localeCompare(b ?? '', 'ru', { numeric: true })
const endOf = (row) => (row.endTime ? Date.parse(row.endTime) : Number.MAX_SAFE_INTEGER)
const durationOf = (row) => (row.endTime ? row.durationSeconds : Number.MAX_SAFE_INTEGER)
const sortBy = {
  imm: (a, b) => byText(a.immName, b.immName),
  start: (a, b) => Date.parse(a.startTime) - Date.parse(b.startTime),
  end: (a, b) => endOf(a) - endOf(b),
  duration: (a, b) => durationOf(a) - durationOf(b),
  reason: (a, b) => byText(a.reasonName, b.reasonName)
}

const formatDateTime = (dt) => {
  if (!dt) return '—'
  return dayjs(dt).format('DD.MM.YYYY HH:mm')
}

const formatDuration = (seconds) => {
  if (!seconds) return '0 мин'
  const h = Math.floor(seconds / 3600)
  const m = Math.floor((seconds % 3600) / 60)
  if (h > 0) return `${h} ч ${m} мин`
  return `${m} мин`
}
</script>

<style scoped>
/* !important: полоса stripe красит ячейки более точным селектором */
:deep(.journal-target > td.el-table__cell) {
  background-color: #fef3c7 !important;
}
</style>
