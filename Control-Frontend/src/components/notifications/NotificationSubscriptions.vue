<template>
  <el-card v-loading="loading" data-test="notification-subscriptions">
    <template #header>
      <span class="font-semibold">Подписка на уведомления</span>
    </template>
    <div class="flex flex-wrap gap-x-6 gap-y-2">
      <el-checkbox
        v-for="subscription in subscriptions"
        :key="subscription.type"
        :model-value="subscription.isEnabled"
        :disabled="saving.has(subscription.type)"
        :data-test="`subscription-${subscription.type}`"
        size="large"
        @change="value => toggle(subscription, value)"
      >
        {{ NOTIFICATION_TYPE_LABELS[subscription.type] }}
      </el-checkbox>
    </div>
    <p class="text-sm text-gray-500 mt-2">
      Уведомления о случаях, начавшихся раньше включения, не приходят
    </p>
  </el-card>
</template>

<script setup>
import { onMounted, reactive, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { notificationsApi } from '@/api/notifications'
import { NOTIFICATION_TYPE_LABELS } from '@/constants/notifications'
import { apiErrorMessage } from '@/utils/apiError'

const loading = ref(false)
const subscriptions = ref([])
const saving = reactive(new Set())

const load = async () => {
  loading.value = true
  try {
    subscriptions.value = (await notificationsApi.getSubscriptions()).data
  } catch (error) {
    ElMessage.error(apiErrorMessage(error, 'Ошибка загрузки подписки'))
  } finally {
    loading.value = false
  }
}

const toggle = async (subscription, isEnabled) => {
  subscription.isEnabled = isEnabled
  saving.add(subscription.type)
  try {
    await notificationsApi.setSubscription(subscription.type, isEnabled)
  } catch (error) {
    subscription.isEnabled = !isEnabled
    ElMessage.error(apiErrorMessage(error, 'Ошибка сохранения подписки'))
  } finally {
    saving.delete(subscription.type)
  }
}

onMounted(load)
</script>
