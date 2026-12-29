<template>
  <el-dialog
    :model-value="modelValue"
    title="Завершение наладки"
    :width="width"
    :close-on-click-modal="false"
    :append-to-body="appendToBody"
    @update:model-value="$emit('update:modelValue', $event)"
  >
    <el-form label-position="top">
      <el-form-item label="Наладка завершена">
        <el-date-picker
          :model-value="completedAt"
          type="datetime"
          format="DD.MM.YYYY HH:mm"
          size="large"
          class="!w-full"
          :clearable="false"
          :disabled-date="isFutureDate"
          @update:model-value="changeTime"
        />
        <div v-if="futureRejected" class="text-sm text-amber-600">
          Это время ещё не наступило — будет взято текущее
        </div>
      </el-form-item>

      <div v-loading="loading">
        <template v-if="summary?.parts > 0">
          <p class="mb-3 text-base">
            В наладке: {{ summary.cycles }} {{ plural(summary.cycles, 'цикл', 'цикла', 'циклов') }},
            {{ summary.parts }} {{ plural(summary.parts, 'деталь', 'детали', 'деталей') }}
          </p>
          <el-form-item label="Годных деталей">
            <el-input-number
              v-model="goodQuantity"
              @change="goodEdited = true"
              :min="0"
              :max="summary.parts"
              :precision="0"
              size="large"
              class="!w-full"
            />
          </el-form-item>
          <p v-if="hasGood" class="text-sm text-gray-500">Брак: {{ summary.parts - goodQuantity }}</p>
        </template>
      </div>
    </el-form>

    <template #footer>
      <div class="flex gap-2">
        <el-button size="large" class="flex-1 h-12" @click="$emit('update:modelValue', false)">
          Отмена
        </el-button>
        <el-button
          type="primary"
          size="large"
          class="flex-1 h-12"
          :loading="submitting"
          :disabled="!canSubmit"
          @click="submit"
        >
          Завершить
        </el-button>
      </div>
    </template>
  </el-dialog>
</template>

<script setup>
import { ref, computed, watch } from 'vue'
import { ElMessage } from 'element-plus'
import dayjs from 'dayjs'
import { mobileApi } from '@/api/mobile'
import { apiErrorMessage } from '@/utils/apiError'
import { plural } from '@/utils/plural'

const props = defineProps({
  modelValue: { type: Boolean, default: false },
  task: { type: Object, default: null },
  width: { type: String, default: '95%' },
  // Открыт из карточки задания — вложенный el-dialog должен рендериться в body
  appendToBody: { type: Boolean, default: false }
})

const emit = defineEmits(['update:modelValue', 'done', 'failed'])

const completedAt = ref(new Date())
// Пока время не меняли, оно не отправляется: сервер берёт «сейчас» на момент нажатия.
const timeEdited = ref(false)
const summary = ref(null)
const goodQuantity = ref(0)
// Пока число не меняли, оно не отправляется: сервер берёт все детали, включая цикл,
// закрывшийся после открытия диалога.
const goodEdited = ref(false)
const futureRejected = ref(false)
const loading = ref(false)
// Номер открытия диалога: ответ на отправку из прежнего открытия не должен трогать новое.
const session = ref(0)
const sendingSession = ref(null)
const submitting = computed(() => sendingSession.value === session.value)
let requestNo = 0

const hasGood = computed(() => typeof goodQuantity.value === 'number')
const canSubmit = computed(() =>
  !loading.value && summary.value !== null && (summary.value.parts === 0 || hasGood.value))

const isFutureDate = (date) => dayjs(date).isAfter(dayjs(), 'day')

const editedTime = () => (timeEdited.value ? completedAt.value.toISOString() : undefined)

const loadSummary = async () => {
  const current = ++requestNo
  summary.value = null
  loading.value = true
  try {
    const { data } = await mobileApi.getSetupSummary(props.task.id, editedTime())
    if (current !== requestNo) return
    summary.value = data
    goodQuantity.value = data.parts
    goodEdited.value = false
  } catch (error) {
    if (current !== requestNo) return
    ElMessage.error(apiErrorMessage(error, 'Не удалось получить данные наладки'))
  } finally {
    if (current === requestNo) loading.value = false
  }
}

const changeTime = (value) => {
  if (!value) return // стёртое поле Element Plus отдаёт как null
  // Календарь запрещает будущие дни, но не будущие часы сегодняшнего.
  timeEdited.value = value.getTime() <= Date.now()
  futureRejected.value = !timeEdited.value
  completedAt.value = timeEdited.value ? value : new Date()
  loadSummary()
}

watch(() => props.modelValue, (open) => {
  if (!open) return
  session.value++
  completedAt.value = new Date()
  timeEdited.value = false
  futureRejected.value = false
  loadSummary()
}, { immediate: true })

const submit = async () => {
  if (submitting.value || !canSubmit.value) return
  const current = session.value
  const taskId = props.task.id
  sendingSession.value = current

  const body = {}
  if (timeEdited.value) body.completedAt = editedTime()
  if (summary.value.parts > 0 && goodEdited.value) body.goodQuantity = goodQuantity.value

  try {
    await mobileApi.completeSetup(taskId, body)
    ElMessage.success('Наладка завершена, задание в работе')
    if (current === session.value) emit('update:modelValue', false)
    emit('done', taskId)
  } catch (error) {
    ElMessage.error(apiErrorMessage(error, 'Ошибка завершения наладки'))
    emit('failed', taskId)
  } finally {
    if (sendingSession.value === current) sendingSession.value = null
  }
}
</script>
