<template>
  <div v-if="loadFailed" class="mb-4 flex items-center justify-between gap-2 rounded-lg bg-gray-50 px-3 py-2">
    <span class="text-sm text-gray-500">Не удалось загрузить данные наладки</span>
    <el-button size="large" @click="loadSummary">Повторить</el-button>
  </div>
  <div v-else-if="summary?.parts > 0" class="mb-4 rounded-lg bg-gray-50 px-3 py-2">
    <div class="flex items-center justify-between gap-2">
      <span class="text-base">Наладка: годных {{ summary.goodQuantity }} из {{ summary.parts }}</span>
      <el-button v-if="summary.editable" size="large" :loading="saving" @click="edit">
        Изменить
      </el-button>
    </div>
    <div v-if="!summary.editable" class="text-sm text-gray-500">
      Изменить нельзя: смена с наладкой уже закрыта
    </div>
  </div>
</template>

<script setup>
import { ref, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { mobileApi } from '@/api/mobile'
import { apiErrorMessage } from '@/utils/apiError'

const props = defineProps({
  task: { type: Object, required: true },
  // Не emit: карточку могут закрыть, пока идёт сохранение, а события размонтированного компонента Vue отбрасывает.
  onChanged: { type: Function, default: null }
})

const summary = ref(null)
const saving = ref(false)
const loadFailed = ref(false)
let requestNo = 0

const loadSummary = async () => {
  const current = ++requestNo
  try {
    const { data } = await mobileApi.getSetupSummary(props.task.id)
    if (current !== requestNo) return
    summary.value = data
    loadFailed.value = false
  } catch {
    // нет связи — сообщение с повтором, остальная карточка работает
    if (current !== requestNo) return
    summary.value = null
    loadFailed.value = true
  }
}

watch(() => props.task.id, () => {
  summary.value = null
  loadFailed.value = false
  loadSummary()
}, { immediate: true })

const edit = async () => {
  const taskId = props.task.id
  const { parts, goodQuantity } = summary.value
  let value
  try {
    ({ value } = await ElMessageBox.prompt(`Сколько деталей годные (из ${parts})?`, 'Годные при наладке', {
      inputValue: String(goodQuantity),
      inputType: 'number',
      inputValidator: (v) => (/^\d+$/.test(v ?? '') && Number(v) <= parts) || `Введите число от 0 до ${parts}`,
      confirmButtonText: 'Сохранить',
      cancelButtonText: 'Отмена'
    }))
  } catch {
    return
  }

  saving.value = true
  try {
    await mobileApi.setSetupGood(taskId, Number(value))
    ElMessage.success('Число годных изменено')
    props.onChanged?.()
  } catch (error) {
    ElMessage.error(apiErrorMessage(error, 'Ошибка изменения числа годных'))
  } finally {
    saving.value = false
  }
  // и после отказа: смену могли закрыть, пока окно ввода было открыто
  await loadSummary()
}
</script>
