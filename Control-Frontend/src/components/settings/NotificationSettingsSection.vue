<template>
  <el-card v-loading="loading">
    <template #header>
      <span class="font-semibold">Уведомления</span>
    </template>
    <el-form :model="settings" label-width="340px" label-position="left">
      <el-form-item label="Срок хранения уведомлений, дней">
        <el-input-number
          v-model="settings.retentionDays"
          data-test="retention-days" :value-on-clear="90"
          :min="1" :max="365" :precision="0"
          controls-position="right"
        />
      </el-form-item>
      <el-form-item label="Порог выпуска в наладке, минут">
        <el-input-number
          v-model="settings.setupOutputThresholdMinutes"
          data-test="setup-output-threshold" :value-on-clear="30"
          :min="5" :max="240" :step="5" :precision="0"
          controls-position="right"
        />
      </el-form-item>
    </el-form>
    <div class="flex justify-end">
      <el-button
        type="primary" data-test="notification-save"
        :loading="saving" :disabled="!loaded" @click="save"
      >
        Сохранить
      </el-button>
    </div>
  </el-card>
</template>

<script setup>
import { onMounted, reactive, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { settingsApi } from '@/api/settings'
import { apiErrorMessage } from '@/utils/apiError'

const loading = ref(false)
const saving = ref(false)
// Без загрузки сохранять нечего: в полях не значения сервера
const loaded = ref(false)
const settings = reactive({ retentionDays: 90, setupOutputThresholdMinutes: 30 })

const load = async () => {
  loading.value = true
  try {
    const { data } = await settingsApi.getNotificationSettings()
    settings.retentionDays = data.retentionDays
    settings.setupOutputThresholdMinutes = data.setupOutputThresholdMinutes
    loaded.value = true
  } catch (error) {
    ElMessage.error(apiErrorMessage(error, 'Ошибка загрузки настроек уведомлений'))
  } finally {
    loading.value = false
  }
}

const save = async () => {
  saving.value = true
  try {
    await settingsApi.updateNotificationSettings({
      retentionDays: settings.retentionDays,
      setupOutputThresholdMinutes: settings.setupOutputThresholdMinutes
    })
    ElMessage.success('Настройки уведомлений сохранены')
  } catch (error) {
    ElMessage.error(apiErrorMessage(error, 'Ошибка сохранения настроек уведомлений'))
  } finally {
    saving.value = false
  }
}

onMounted(load)
</script>
