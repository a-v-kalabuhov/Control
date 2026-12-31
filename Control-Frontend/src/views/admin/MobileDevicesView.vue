<template>
  <div v-loading="loading">
    <PageToolbar>
      <template #description>Доступ к мобильному приложению: подтверждение и блокировка устройств</template>
    </PageToolbar>

    <el-empty v-if="loaded && !devices.length" description="Устройств пока нет" />

    <section
      v-for="section in sections"
      :key="section.key"
      :data-test="`section-${section.key}`"
      class="mb-6"
    >
      <h3 class="mb-2 font-semibold">{{ section.title }} ({{ section.rows.length }})</h3>
      <el-table border stripe :data="section.rows" row-key="id" style="width: 100%">
        <el-table-column label="Устройство" min-width="280">
          <template #default="{ row }">
            <div data-test="device-title">{{ deviceTitle(row) }}</div>
            <div v-if="deviceInfo(row)" data-test="device-info" class="text-xs text-gray-500">{{ deviceInfo(row) }}</div>
            <div class="flex items-center gap-2 text-xs">
              <span v-if="row.note" data-test="device-note">{{ row.note }}</span>
              <el-button
                link
                type="primary"
                size="small"
                data-test="edit-note"
                :disabled="busy.has(row.id)"
                @click="editNote(row)"
              >
                {{ row.note ? 'Изменить' : 'Добавить примечание' }}
              </el-button>
            </div>
          </template>
        </el-table-column>

        <el-table-column :label="section.key === 'pending' ? 'Запросил' : 'Сотрудник'" min-width="160">
          <template #default="{ row }">
            <template v-if="section.key === 'pending'">{{ row.requestedBy }}</template>
            <template v-else>
              {{ row.lastUser }}<span v-if="section.key === 'approved' && !row.isSignedIn"> (вышел)</span>
            </template>
          </template>
        </el-table-column>

        <el-table-column :label="section.key === 'pending' ? 'Когда' : 'На связи'" width="170">
          <template #default="{ row }">
            {{ section.key === 'pending' ? formatDate(row.createdAt) : formatLastSeen(row.lastSeenAt) }}
          </template>
        </el-table-column>

        <el-table-column
          v-if="section.key !== 'pending'"
          :label="section.key === 'approved' ? 'Подтвердил' : 'Заблокировал'"
          prop="statusChangedBy"
          min-width="160"
        />

        <el-table-column label="Действия" width="270">
          <template #default="{ row }">
            <template v-if="section.key === 'pending'">
              <el-button size="small" type="primary" data-test="approve" :disabled="busy.has(row.id)" @click="approve(row)">
                Подтвердить
              </el-button>
              <el-button size="small" type="danger" data-test="reject" :disabled="busy.has(row.id)" @click="reject(row)">
                Отклонить
              </el-button>
            </template>
            <template v-else>
              <el-button
                v-if="section.key === 'approved'"
                size="small"
                type="warning"
                data-test="block"
                :disabled="busy.has(row.id)"
                @click="block(row)"
              >
                Заблокировать
              </el-button>
              <el-button v-else size="small" data-test="unblock" :disabled="busy.has(row.id)" @click="approve(row)">
                Разблокировать
              </el-button>
              <el-button size="small" type="danger" data-test="remove" :disabled="busy.has(row.id)" @click="remove(row)">
                Удалить
              </el-button>
            </template>
          </template>
        </el-table-column>
      </el-table>
    </section>
  </div>
</template>

<script setup>
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import dayjs from 'dayjs'
import PageToolbar from '@/components/common/PageToolbar.vue'
import { mobileDevicesApi } from '@/api/mobileDevices'
import { useMobileDevicesStore } from '@/stores/mobileDevices'
import { formatLastSeen } from '@/utils/lastSeen'

const REFRESH_MS = 30_000
const NOTE_MAX = 200

const store = useMobileDevicesStore()
const devices = ref([])
const loading = ref(true)
const loaded = ref(false)
const busy = ref(new Set())
let timer = null
let lastRequest = 0

const byStatus = status => devices.value.filter(d => d.status === status)

const sections = computed(() => [
  {
    key: 'pending',
    title: 'Ожидают подтверждения',
    rows: byStatus('Pending').sort((a, b) => dayjs(a.createdAt).diff(b.createdAt))
  },
  { key: 'approved', title: 'Подтверждённые', rows: byStatus('Approved') },
  { key: 'blocked', title: 'Заблокированные', rows: byStatus('Blocked') }
].filter(s => s.rows.length))

// Применяется только ответ на последний запрос: поздний ответ опроса не должен вернуть прежнее состояние
async function load({ silent = false } = {}) {
  const request = ++lastRequest
  try {
    const { data } = await mobileDevicesApi.getList()
    if (request !== lastRequest) return
    devices.value = data
    loaded.value = true
  } catch {
    if (request !== lastRequest) return
    if (!silent) ElMessage.error('Не удалось загрузить список устройств')
  }
  loading.value = false
}

const deviceTitle = d => d.model || d.name || 'Неизвестное устройство'

const deviceInfo = d => [
  d.model && d.name,
  d.osVersion && `Android ${d.osVersion}`,
  d.appVersion && `приложение ${d.appVersion}`
].filter(Boolean).join(' · ')

// Название в диалогах: по примечанию и сотруднику различают одинаковые планшеты
function dialogName(d) {
  const title = [deviceTitle(d), d.note].filter(Boolean).join(', ')
  const user = d.lastUser || d.requestedBy
  return user ? `${title} (${user})` : title
}

const formatDate = iso =>
  dayjs(iso).format(dayjs(iso).isSame(dayjs(), 'year') ? 'DD.MM HH:mm' : 'DD.MM.YYYY HH:mm')

const refresh = () => Promise.all([load(), store.load()])

// ask — диалог перед запросом; его отмена не считается ошибкой
async function runAction(row, request, ask) {
  if (busy.value.has(row.id)) return
  busy.value.add(row.id)
  try {
    let answer
    if (ask) {
      try {
        answer = await ask()
      } catch {
        return
      }
    }
    try {
      await request(answer)
    } catch (error) {
      if (error?.response?.status !== 404) {
        ElMessage.error(error?.response?.data?.message || 'Не удалось выполнить действие')
        return
      }
      ElMessage.warning('Устройство уже удалено')
    }
    await refresh()
  } finally {
    busy.value.delete(row.id)
  }
}

const confirmAction = (text, button) => () =>
  ElMessageBox.confirm(text, 'Подтверждение', {
    type: 'warning',
    confirmButtonText: button,
    cancelButtonText: 'Отмена'
  })

const approve = row => runAction(row, () => mobileDevicesApi.approve(row.id))

const reject = row => runAction(row, () => mobileDevicesApi.block(row.id), confirmAction(
  `Отклонить запрос: ${dialogName(row)}? Устройство попадёт в заблокированные и не сможет запросить доступ снова.`,
  'Отклонить'))

const block = row => runAction(row, () => mobileDevicesApi.block(row.id), confirmAction(
  `Заблокировать ${dialogName(row)}? Доступ с устройства прекратится сразу.`,
  'Заблокировать'))

const remove = row => runAction(row, () => mobileDevicesApi.remove(row.id), confirmAction(
  `Удалить ${dialogName(row)}? При новом входе устройство снова запросит доступ. Потерянный телефон следует блокировать, а не удалять.`,
  'Удалить'))

const editNote = row => runAction(
  row,
  ({ value }) => mobileDevicesApi.setNote(row.id, value ?? ''),
  () => ElMessageBox.prompt(`Примечание к устройству ${dialogName(row)}`, 'Примечание', {
    inputValue: row.note,
    inputValidator: v => (v ?? '').length <= NOTE_MAX || `Не длиннее ${NOTE_MAX} символов`,
    confirmButtonText: 'Сохранить',
    cancelButtonText: 'Отмена'
  }))

onMounted(() => {
  load()
  timer = setInterval(() => load({ silent: true }), REFRESH_MS)
})

onUnmounted(() => clearInterval(timer))
</script>
