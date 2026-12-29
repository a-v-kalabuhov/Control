<template>
  <div class="mobile-tasks-view">
    <!-- Заголовок -->
    <div class="mb-4">
      <h2 class="text-xl font-bold text-gray-800">Мои задания</h2>
    </div>

    <!-- Поиск -->
    <el-input
      v-model="searchInput"
      placeholder="Поиск по ТПА или пресс-форме"
      clearable
      size="large"
      prefix-icon="Search"
      class="mb-4"
      @input="onSearchInput"
      @clear="onSearchInput"
    />

    <div
      v-loading="mobileStore.loading"
      element-loading-text="Загрузка заданий..."
      class="min-h-[120px]"
    >
      <!-- ─── В работе ─── -->
      <section class="mb-6">
        <h3 class="section-title">
          В работе
          <span v-if="mobileStore.activeTasks.length" class="section-count">
            {{ mobileStore.activeTasks.length }}
          </span>
        </h3>

        <div v-if="mobileStore.activeTasks.length" class="space-y-3">
          <MobileTaskCard
            v-for="task in mobileStore.activeTasks"
            :key="task.id"
            :task="task"
            @click="openTaskDetail(task)"
            @start="startTask(task)"
            @complete-setup="completeSetup(task)"
            @cancel-setup="cancelSetup(task)"
            @complete="completeTask(task)"
          />
        </div>
        <el-empty v-else description="Нет заданий в работе" :image-size="80" />
      </section>

      <!-- ─── Очередь (по плановому началу) ─── -->
      <section class="mb-6">
        <h3 class="section-title">
          Очередь
          <span v-if="mobileStore.queueTasks.length" class="section-count">
            {{ mobileStore.queueTasks.length }}
          </span>
        </h3>

        <div v-if="mobileStore.queueTasks.length" class="space-y-3">
          <MobileTaskCard
            v-for="task in mobileStore.queueTasks"
            :key="task.id"
            :task="task"
            @click="openTaskDetail(task)"
            @start="startTask(task)"
            @complete-setup="completeSetup(task)"
            @cancel-setup="cancelSetup(task)"
            @complete="completeTask(task)"
          />
        </div>
        <el-empty v-else description="Очередь пуста" :image-size="80" />
      </section>

      <!-- ─── Архив заданий ─── -->
      <section class="mb-6">
        <h3 class="section-title">
          Архив заданий
          <span v-if="mobileStore.archiveTotal" class="section-count">
            {{ mobileStore.archiveTotal }}
          </span>
        </h3>

        <template v-if="mobileStore.archiveTasks.length">
          <div class="space-y-3">
            <MobileTaskCard
              v-for="task in mobileStore.archiveTasks"
              :key="task.id"
              :task="task"
              @click="openTaskDetail(task)"
            />
          </div>

          <el-pagination
            v-if="mobileStore.archiveTotal > mobileStore.archivePageSize"
            class="mt-4 justify-center"
            background
            layout="prev, pager, next"
            :pager-count="5"
            :total="mobileStore.archiveTotal"
            :page-size="mobileStore.archivePageSize"
            :current-page="mobileStore.archivePage"
            @current-change="mobileStore.setArchivePage"
          />
        </template>
        <el-empty v-else description="Архив пуст" :image-size="80" />
      </section>
    </div>

    <!-- Кнопка сканера -->
    <el-button
      type="primary"
      size="large"
      class="fixed bottom-6 right-6 w-16 h-16 rounded-full shadow-lg text-2xl"
      @click="openScanner"
    >
      <el-icon><Scan /></el-icon>
    </el-button>

    <!-- Модальное окно деталей -->
    <MobileTaskDetailView
      v-model="detailVisible"
      :task="selectedTask"
      @start="startTask"
      @complete-setup="completeSetup"
      @cancel-setup="cancelSetup"
      @complete="completeTask"
      @add-quantity="continueProduction"
      @close="closeTask"
      @setup-good-changed="refreshSelectedTask"
    />

    <!-- Диалог завершения наладки -->
    <CompleteSetupDialog
      v-model="setupDialogVisible"
      :task="setupDialogTask"
      @done="onSetupCompleted"
      @failed="refreshSelectedTask"
    />

    <!-- Диалог завершения задания -->
    <el-dialog
      v-model="completeVisible"
      title="Завершение задания"
      width="95%"
      :close-on-click-modal="false"
    >
      <el-form label-position="top">
        <el-form-item label="Фактическое количество">
          <el-input-number
            v-model="completeForm.actualQuantity"
            @change="actualEdited = true"
            :min="0"
            class="w-full"
            size="large"
          />
        </el-form-item>
        <el-form-item label="Брак">
          <el-input-number
            v-model="completeForm.defectQuantity"
            :min="0"
            :max="completeForm.actualQuantity || 0"
            class="w-full complete-defect-input"
            size="large"
          />
        </el-form-item>
        <el-form-item
          v-if="completeForm.actualQuantity < (completingTask?.planQuantity || 0)"
          label="Причина невыполнения плана"
        >
          <el-input
            v-model="completeForm.completionReason"
            type="textarea"
            :rows="2"
          />
        </el-form-item>
      </el-form>

      <template #footer>
        <el-button
          type="primary"
          size="large"
          class="w-full h-12"
          :loading="confirming"
          @click="confirmComplete"
        >
          Завершить
        </el-button>
      </template>
    </el-dialog>

    <!-- Модальное окно сканера -->
    <el-dialog
      v-model="scannerVisible"
      title="Сканирование QR-кода"
      width="90%"
      :close-on-click-modal="false"
      @closed="scanResult = null"
    >
      <!-- Результат сканирования -->
      <div v-if="scanResult" class="py-4 text-center space-y-4">
        <el-icon
          :size="56"
          :color="scanResult.matched === true ? '#67c23a' : scanResult.matched === false ? '#f56c6c' : '#409eff'"
        >
          <CircleCheck v-if="scanResult.matched === true" />
          <CircleClose v-else-if="scanResult.matched === false" />
          <InfoFilled v-else />
        </el-icon>
        <div class="space-y-1">
          <p
            v-for="(line, i) in scanResult.lines"
            :key="i"
            :class="i === 0 ? 'text-base font-semibold text-gray-800' : 'text-sm text-gray-500'"
          >{{ line }}</p>
        </div>
        <div class="flex gap-2 pt-2">
          <el-button class="flex-1" @click="scanResult = null">Сканировать ещё</el-button>
          <el-button class="flex-1" type="primary" @click="scannerVisible = false">Закрыть</el-button>
        </div>
      </div>

      <!-- Сам сканер -->
      <QrScanner
        v-else
        @confirm="handleScanConfirm"
        @cancel="scannerVisible = false"
        @error="handleScanError"
      />
    </el-dialog>
  </div>
</template>

<script setup>
import { ref, onMounted, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import { useMobileStore } from '@/stores/mobile'
import { mobileApi } from '@/api/mobile'
import { apiErrorMessage } from '@/utils/apiError'
import MobileTaskCard from '@/components/mobile/MobileTaskCard.vue'
import CompleteSetupDialog from '@/components/mobile/CompleteSetupDialog.vue'
import MobileTaskDetailView from './MobileTaskDetailView.vue'
import QrScanner from '@/components/mobile/QrScanner.vue'

const mobileStore = useMobileStore()
const route = useRoute()
const router = useRouter()

const detailVisible = ref(false)
const scannerVisible = ref(false)
const selectedTask = ref(null)
const scanResult = ref(null)

const setupDialogVisible = ref(false)
const setupDialogTask = ref(null)

const completeVisible = ref(false)
const completingTask = ref(null)
const completeForm = ref({ actualQuantity: 0, defectQuantity: 0, completionReason: '' })
// Предзаполненный факт без правок не отправляется: цикл мог закрыться, пока диалог открыт (BL-21).
const actualEdited = ref(false)
const confirming = ref(false)

const searchInput = ref('')
let searchTimer = null

onMounted(async () => {
  await loadTasks()
  await mobileStore.loadDowntimeReasons()
})

const loadTasks = async () => {
  await mobileStore.loadMyTasks()
}

const onSearchInput = () => {
  clearTimeout(searchTimer)
  searchTimer = setTimeout(() => {
    mobileStore.applySearch(searchInput.value.trim())
  }, 350)
}

const openTaskDetail = (task) => {
  selectedTask.value = task
  detailVisible.value = true
}

// Переход из уведомления: ?task=<id>. Параметр убирается, чтобы повторный клик сработал.
const openFromAddress = async (id) => {
  if (typeof id !== 'string' || !id) return
  let task = null
  try {
    task = (await mobileApi.getTaskById(id)).data
  } catch (error) {
    ElMessage.error(error?.response?.status === 404 ? 'Задание не найдено' : 'Не удалось открыть задание')
  }
  // пока шёл запрос, могли перейти к другому заданию или уйти со страницы
  if (route.query.task !== id) return
  if (task) openTaskDetail(task)
  const { task: _, ...query } = route.query
  router.replace({ query })
}

watch(() => route.query.task, openFromAddress, { immediate: true })

// PZP-07b: ПФ занята на другом ТПА — предупреждение с подтверждением, не запрет
const startSetupConfirmingMold = async (taskId) => {
  try {
    await mobileApi.startSetup(taskId)
  } catch (error) {
    const data = error?.response?.status === 409 ? error.response.data : null
    if (!data?.moldBusy) throw error
    await ElMessageBox.confirm(`${data.message}. Всё равно начать наладку?`, 'Пресс-форма занята', {
      type: 'warning', confirmButtonText: 'Начать', cancelButtonText: 'Отмена'
    })
    await mobileApi.startSetup(taskId, true)
  }
}

const startTask = async (task) => {
  try {
    await startSetupConfirmingMold(task.id)
    ElMessage.success('Наладка начата')
    await loadTasks()
    detailVisible.value = false
  } catch (error) {
    if (error === 'cancel') return
    ElMessage.error(apiErrorMessage(error, 'Ошибка начала наладки'))
  }
}

const completeSetup = async (task) => {
  try {
    if (!task.moldVerifiedAt) {
      await ElMessageBox.confirm(
        'Пресс-форма не была отсканирована. Завершить наладку без верификации?',
        'Предупреждение',
        { type: 'warning', confirmButtonText: 'Завершить', cancelButtonText: 'Отмена' }
      )
    }

    setupDialogTask.value = task
    setupDialogVisible.value = true
  } catch {
    // наладчик отменил подтверждение
  }
}

const onSetupCompleted = async (taskId) => {
  await loadTasks()
  // пока шёл запрос, могли открыть карточку другого задания — её не закрываем
  if (selectedTask.value?.id === taskId) detailVisible.value = false
}

// После правки годных обновляем факт в списке и в открытой карточке
const refreshSelectedTask = async () => {
  const id = selectedTask.value?.id
  await loadTasks()
  if (!id) return
  try {
    const { data } = await mobileApi.getTaskById(id)
    if (selectedTask.value?.id === id) selectedTask.value = data
  } catch {
    // нет связи — карточка обновится при следующем открытии
  }
}

const cancelSetup = async (task) => {
  try {
    await ElMessageBox.confirm(
      'Отменить наладку? Задание вернётся в статус «Выдано».',
      'Подтверждение',
      { type: 'warning', confirmButtonText: 'Отменить наладку', cancelButtonText: 'Назад' }
    )

    await mobileApi.cancelSetup(task.id)
    ElMessage.info('Наладка отменена')
    await loadTasks()
    detailVisible.value = false
  } catch (error) {
    if (error !== 'cancel') {
      ElMessage.error('Ошибка отмены наладки')
    }
  }
}

const completeTask = async (task) => {
  // Факт по умолчанию — выпуск, посчитанный системой. Берём свежий с сервера:
  // в списке заданий он мог устареть, пока ТПА продолжал работать.
  let actualQuantity = task.actualQuantity ?? 0
  try {
    const { data } = await mobileApi.getTaskById(task.id)
    actualQuantity = data.actualQuantity ?? actualQuantity
  } catch {
    // нет связи — остаётся значение из списка, наладчик проверит его в форме
  }

  completingTask.value = task
  completeForm.value = {
    actualQuantity,
    defectQuantity: 0,
    completionReason: ''
  }
  actualEdited.value = false
  completeVisible.value = true
}

// Нетронутый факт мог устареть, пока открыт диалог, а причина и брак проверяются по нему.
// false — отправлять нельзя: прочитать не удалось или число изменилось и его надо подтвердить.
const isActualCurrent = async (task) => {
  let fresh
  try {
    fresh = (await mobileApi.getTaskById(task.id)).data.actualQuantity
  } catch (error) {
    ElMessage.error(apiErrorMessage(error, 'Не удалось проверить выпуск. Задание не завершено'))
    return false
  }
  // пока шёл запрос, диалог могли закрыть или открыть для другого задания
  if (!completeVisible.value || completingTask.value !== task) return false
  if (fresh === completeForm.value.actualQuantity) return true
  completeForm.value.actualQuantity = fresh
  ElMessage.warning(`Выпуск изменился: ${fresh} шт. Проверьте и подтвердите ещё раз`)
  return false
}

const confirmComplete = async () => {
  if (confirming.value) return
  confirming.value = true
  try {
    await submitComplete()
  } finally {
    confirming.value = false
  }
}

const submitComplete = async () => {
  const task = completingTask.value
  if (!task) return
  if (!actualEdited.value && !(await isActualCurrent(task))) return

  const { actualQuantity, defectQuantity, completionReason } = completeForm.value

  if (actualQuantity < task.planQuantity && !completionReason) {
    ElMessage.warning('Укажите причину невыполнения плана')
    return
  }

  try {
    await mobileApi.completeTask(task.id, {
      actualQuantity: actualEdited.value ? actualQuantity : undefined,
      defectQuantity,
      completionReason: actualQuantity < task.planQuantity ? completionReason : ''
    })

    ElMessage.success('Задание завершено')
    completeVisible.value = false
    await loadTasks()
    detailVisible.value = false
  } catch (error) {
    ElMessage.error(error.response?.data?.message ?? error.response?.data ?? 'Ошибка завершения задания')
  }
}

const continueProduction = async (task) => {
  try {
    const { value } = await ElMessageBox.prompt(
      'Сколько деталей добавить к плану?',
      'Продолжить выпуск',
      {
        inputPattern: /^\d+$/,
        inputErrorMessage: 'Введите число',
        inputValue: ''
      }
    )

    const delta = parseInt(value)
    if (!delta || delta <= 0) {
      ElMessage.warning('Количество должно быть больше нуля')
      return
    }

    const { data } = await mobileApi.addQuantity(task.id, { delta })
    await loadTasks()
    // Обновляем открытую карточку, чтобы отразить новый план
    const { data: fresh } = await mobileApi.getTaskById(task.id)
    selectedTask.value = fresh
    ElMessage.success(`План увеличен до ${data.planQuantity} шт`)
  } catch (error) {
    if (error !== 'cancel') {
      ElMessage.error(error.response?.data ?? 'Ошибка увеличения плана')
    }
  }
}

const closeTask = async (task) => {
  try {
    await ElMessageBox.confirm('Закрыть задание?', 'Подтверждение', {
      type: 'warning'
    })

    await mobileApi.closeTask(task.id, {})
    ElMessage.success('Задание закрыто')
    await loadTasks()
    detailVisible.value = false
  } catch (error) {
    if (error !== 'cancel') {
      ElMessage.error('Ошибка закрытия задания')
    }
  }
}

const openScanner = () => {
  scanResult.value = null
  scannerVisible.value = true
}

const handleScanConfirm = async (qrData) => {
  try {
    const parsed = JSON.parse(qrData)
    const setupTask = mobileStore.setupTask

    if (parsed.entity === 'mold') {
      if (setupTask && parsed.id === setupTask.moldId) {
        await mobileApi.verifyMold(setupTask.id)
        await loadTasks()
        if (selectedTask.value?.id === setupTask.id) {
          selectedTask.value = mobileStore.tasks.find(t => t.id === setupTask.id) ?? selectedTask.value
        }
        scanResult.value = { matched: true, lines: ['Пресс-форма из задания обнаружена', setupTask.moldName] }
      } else if (setupTask) {
        scanResult.value = {
          matched: false,
          lines: [
            'Пресс-форма не совпадает с заданием',
            `Отсканировано: ${parsed.name || parsed.id}`,
            `Ожидалась: ${setupTask.moldName}`
          ]
        }
      } else {
        scanResult.value = { matched: null, lines: [`Пресс-форма: ${parsed.name || parsed.id}`] }
      }
    } else if (parsed.entity === 'machine') {
      scanResult.value = { matched: null, lines: [`ТПА: ${parsed.name || parsed.id}`] }
    } else {
      scanResult.value = { matched: null, lines: [`Объект: ${parsed.name || parsed.id || qrData}`] }
    }
  } catch {
    scanResult.value = { matched: false, lines: ['Ошибка обработки QR-кода'] }
  }
}

const handleScanError = (error) => {
  ElMessage.error('Ошибка сканирования: ' + error.message)
}
</script>

<style scoped>
.mobile-tasks-view {
  @apply p-4 pb-24;
}

.section-title {
  @apply flex items-center gap-2 text-base font-bold text-gray-700 mb-3;
}

.section-count {
  @apply inline-flex items-center justify-center min-w-[1.5rem] h-6 px-2
         text-sm font-semibold rounded-full bg-gray-200 text-gray-600;
}

/* Крупнее для пальца на планшете */
.mobile-tasks-view :deep(.el-pagination.is-background .el-pager li),
.mobile-tasks-view :deep(.el-pagination.is-background .btn-prev),
.mobile-tasks-view :deep(.el-pagination.is-background .btn-next) {
  min-width: 40px;
  height: 40px;
  line-height: 40px;
  font-size: 16px;
}
</style>
