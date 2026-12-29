<template>
  <el-card class="mb-6" data-test="connector-licenses">
    <template #header><span class="font-semibold">Лицензии коннекторов</span></template>

    <div v-loading="loading">
      <div v-if="overview" class="space-y-4">
        <div class="text-sm">
          ID установки:
          <code data-test="installation-id">{{ overview.installationId }}</code>
          <el-button size="small" link @click="copyId">Копировать</el-button>
        </div>
        <ConnectorLicenseBlock v-for="c in overview.connectors" :key="c.connectorType" :connector="c"
                               @updated="replace" />
      </div>
    </div>
  </el-card>
</template>

<script setup>
import { ref, onMounted } from 'vue'
import { ElMessage } from 'element-plus'
import { licensingApi } from '@/api/licensing'
import ConnectorLicenseBlock from './ConnectorLicenseBlock.vue'

const loading = ref(false)
const overview = ref(null)

async function load() {
  loading.value = true
  try { overview.value = (await licensingApi.get()).data }
  catch { ElMessage.error('Не удалось загрузить состояние лицензий') }
  finally { loading.value = false }
}

// Меняется только блок своего типа: открытые предпросмотры других типов остаются
function replace(state) {
  overview.value.connectors = overview.value.connectors.map(c => c.connectorType === state.connectorType ? state : c)
}

async function copyId() {
  try { await navigator.clipboard.writeText(overview.value.installationId); ElMessage.success('Скопировано') }
  catch { ElMessage.error('Не удалось скопировать') }
}

onMounted(load)
</script>
