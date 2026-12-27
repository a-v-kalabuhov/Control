<template>
  <el-alert v-if="warnings.length" type="warning" show-icon :closable="false" title="Предупреждения">
    <ul class="max-h-[240px] overflow-y-auto">
      <li v-for="(warning, index) in warnings" :key="index">
        <button
          type="button"
          class="text-left py-0.5 hover:underline"
          data-test="warning-item"
          @click="emit('open-task', warning.taskId)"
        >
          <span class="font-semibold">{{ warning.immName }}, {{ warning.productFullArticle }}</span>:
          {{ warningText(warning) }}
        </button>
      </li>
    </ul>
  </el-alert>
</template>

<script setup>
import { warningText } from '@/utils/materialReport'

// Предупреждения отчёта о расходе материалов (BL-57); клик по строке открывает задание.
defineProps({
  warnings: { type: Array, default: () => [] }
})

const emit = defineEmits(['open-task'])
</script>
