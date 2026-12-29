<template>
  <div class="border-t pt-4 text-sm space-y-2" :data-test="`license-block-${connector.connectorType}`">
    <div class="flex items-center justify-between gap-2">
      <div class="flex items-center gap-2">
        <span class="font-semibold">{{ connectorTypeName(connector.connectorType) }}</span>
        <el-tag :type="tagType" size="small">{{ tagText }}</el-tag>
      </div>
      <input ref="fileInput" type="file" accept=".jwt,.txt" class="hidden" data-test="file-input"
             @change="e => onFileSelected(e.target.files[0])">
      <el-button data-test="choose-file" @click="fileInput.click()">Загрузить лицензию…</el-button>
    </div>

    <template v-if="connector.claims">
      <div>Заказчик: {{ connector.claims.customerName || '—' }} · ID лицензии: {{ connector.claims.jti }}</div>
      <div data-test="expires-on">
        <template v-if="connector.reason === 'Expired'">Действовала по {{ formatDate(connector.claims.expiresOn) }}</template>
        <template v-else>
          Действует по {{ formatDate(connector.claims.expiresOn) }} включительно ({{ connector.claims.timeZone }})
        </template>
        <el-tag v-if="connector.expiringSoon" data-test="expiring-soon-mark" type="warning" size="small">скоро истекает</el-tag>
      </div>
      <div class="text-gray-500">Окончание (exp): {{ formatMoment(connector.claims.expiresAtUtc) }}</div>
      <div data-test="licensed-count">Лицензировано ТПА: {{ connector.claims.maxImms }}</div>
      <div class="text-gray-500 break-all">ID в лицензии: {{ connector.claims.licensedImmIds.join(', ') }}</div>
    </template>
    <div v-if="!unused" data-test="configured-count">Активных ТПА в Control: {{ connector.configuredImmCount }}</div>
    <div v-if="connector.unlicensedImms.length">
      Вне лицензии: {{ connector.unlicensedImms.map(i => i.name).join(', ') }}
    </div>
    <div v-if="connector.inactiveLicensedImmIds.length" class="text-gray-500 break-all">
      В лицензии, но нет активного ТПА: {{ connector.inactiveLicensedImmIds.join(', ') }}
    </div>

    <el-alert v-if="conflictMessage" type="error" :closable="false" :title="conflictMessage" />

    <div v-if="pv" class="border rounded p-4 space-y-2" data-test="preview">
      <!-- Полный путь браузер странице не отдаёт, только имя файла -->
      <div>
        Файл: <span class="font-semibold break-all" data-test="file-name">{{ file?.name }}</span>
        <el-button class="ml-2" size="small" link type="primary" data-test="choose-another" :disabled="confirming"
                   @click="fileInput.click()">Выбрать другой</el-button>
      </div>
      <div>
        Статус:
        <el-tag :type="pv.status === 'Valid' ? 'success' : 'danger'" size="small">{{ statusText(pv.status) }}</el-tag>
        <span v-if="pv.reason" class="ml-2 text-gray-600">{{ pv.reason }}</span>
      </div>
      <el-alert v-if="pv.status === 'Valid' && pv.expiringSoon" data-test="short-term-warning" type="warning"
                :closable="false" title="Лицензия скоро истекает — подтверждение возможно" />
      <template v-if="pv.diff">
        <div>Заказчик: {{ pv.diff.oldCustomerName || '—' }} → {{ pv.diff.newCustomerName || '—' }}</div>
        <div>ID лицензии: {{ pv.diff.oldJti || '—' }} → {{ pv.diff.newJti }}</div>
        <div>
          Действует по: {{ pv.diff.oldExpiresOn ? formatDate(pv.diff.oldExpiresOn) : '—' }} ({{ pv.diff.oldTimeZone || '—' }})
          → {{ formatDate(pv.diff.newExpiresOn) }} ({{ pv.diff.newTimeZone }})
          <el-tag v-if="pv.diff.shortensTerm" type="warning" size="small" data-test="shortens-term">срок сокращается</el-tag>
        </div>
        <div v-if="pv.diff.addedImms.length">Добавлены: {{ pv.diff.addedImms.map(label).join(', ') }}</div>
        <div v-if="pv.diff.removedImms.length">
          Удалены: {{ pv.diff.removedImms.map(label).join(', ') }}
          <el-tag type="warning" size="small" data-test="reduces-imms">состав сокращается</el-tag>
        </div>
      </template>
      <div v-if="pv.unlicensedImms.length">Останутся без лицензии: {{ pv.unlicensedImms.map(i => i.name).join(', ') }}</div>
      <div v-if="pv.inactiveLicensedImmIds.length" data-test="pending-config">
        Ожидают конфигурации: {{ pv.inactiveLicensedImmIds.join(', ') }}
      </div>
      <div class="flex gap-2 pt-2">
        <el-button v-if="!needsNewPreview" type="primary" data-test="confirm" :disabled="pv.status !== 'Valid'"
                   :loading="confirming" @click="confirm">Подтвердить</el-button>
        <el-button data-test="cancel" @click="cancel">Отмена</el-button>
      </div>
    </div>
  </div>
</template>

<script setup>
import { ref, computed } from 'vue'
import dayjs from 'dayjs'
import { ElMessage } from 'element-plus'
import { licensingApi } from '@/api/licensing'
import { connectorTypeName } from '@/constants/connectorTypes'

const props = defineProps({
  // Состояние лицензии одного типа (ConnectorLicenseStateDto)
  connector: { type: Object, required: true }
})
const emit = defineEmits(['updated'])

const pv = ref(null)
const file = ref(null)
const fileInput = ref(null)
const confirming = ref(false)
const conflictMessage = ref('')
const needsNewPreview = ref(false)

// Лицензии нет и ставить её не на что — не проблема, а неиспользуемый тип
const unused = computed(() => props.connector.reason === 'Missing' && props.connector.configuredImmCount === 0)
const reasonText = r => ({ Missing: 'Нет лицензии', Invalid: 'Недействительна', Expired: 'Истекла' }[r] || r)
const tagText = computed(() => {
  if (unused.value) return 'не используется'
  return props.connector.state === 'Valid' ? 'Действует' : reasonText(props.connector.reason)
})
const tagType = computed(() => {
  if (unused.value) return 'info'
  return props.connector.state === 'Valid' ? 'success' : 'danger'
})
const statusText = s => ({ Valid: 'Действует', Invalid: 'Недействительна', Expired: 'Истекла' }[s] || s)
// Календарная дата — как в лицензии (без пересчёта зон); моменты — в поясе браузера.
const formatDate = d => dayjs(d).format('DD.MM.YYYY')
const formatMoment = m => dayjs(m).format('DD.MM.YYYY HH:mm')
const label = i => (i.name ? `${i.name} (${i.id})` : i.id)

async function onFileSelected(f) {
  if (!f) return
  file.value = f
  conflictMessage.value = ''
  needsNewPreview.value = false
  pv.value = null
  try { pv.value = (await licensingApi.preview(props.connector.connectorType, f)).data }
  catch (e) { ElMessage.error(e?.response?.data?.message || 'Ошибка предпросмотра') }
  if (fileInput.value) fileInput.value.value = ''
}

async function confirm() {
  confirming.value = true
  try {
    const { data } = await licensingApi.confirm(
      props.connector.connectorType, file.value, pv.value.candidateTokenSha256, pv.value.baseTokenSha256)
    emit('updated', data)
    pv.value = null
    file.value = null
    ElMessage.success('Лицензия сохранена')
  } catch (e) {
    if (e?.response?.status === 409) {
      conflictMessage.value = 'Файл или текущая лицензия изменились — выполните предпросмотр заново.'
      needsNewPreview.value = true
    } else {
      ElMessage.error(e?.response?.data?.message || 'Не удалось сохранить лицензию')
    }
  } finally {
    confirming.value = false
  }
}

function cancel() { pv.value = null; file.value = null; conflictMessage.value = '' }

defineExpose({ onFileSelected })
</script>
