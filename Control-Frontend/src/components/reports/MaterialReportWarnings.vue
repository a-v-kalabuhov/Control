<template>
  <div
    v-if="warnings.length"
    class="notice"
    :style="{ borderColor: WARNING_COLOR }"
    data-test="material-warnings"
  >
    <div class="notice__title">
      <el-icon :color="WARNING_COLOR"><WarningFilled /></el-icon>
      <span>{{ title }}</span>
      <el-button link type="primary" size="small" data-test="warnings-toggle" @click="expanded = !expanded">
        {{ expanded ? 'Скрыть' : 'Показать' }}
      </el-button>
    </div>
    <div v-if="expanded" class="notice__scroll">
      <table class="notice__table">
        <thead>
          <tr><th>ТПА</th><th>Изделие</th><th>Предупреждение</th></tr>
        </thead>
        <tbody>
          <tr
            v-for="(warning, index) in warnings"
            :key="index"
            tabindex="0"
            title="Открыть задание"
            data-test="warning-item"
            @click="emit('open-task', warning.taskId)"
            @keydown.enter="emit('open-task', warning.taskId)"
          >
            <td>{{ warning.immName }}</td>
            <td>{{ warning.productFullArticle }}</td>
            <td>{{ warningText(warning) }}</td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>
</template>

<script setup>
import { computed, ref } from 'vue'
import { WarningFilled } from '@element-plus/icons-vue'
import { warningsTitle, warningText } from '@/utils/materialReport'
import { CONFLICT_KIND_COLORS } from '@/utils/planConflicts'

// Предупреждения «Расхода материалов» (BL-57) и «Потребности в сырье» (BL-54); клик по строке открывает задание.
// Вид — как у списка конфликтов на план-графике.
const props = defineProps({
  warnings: { type: Array, default: () => [] }
})

const emit = defineEmits(['open-task'])

const WARNING_COLOR = CONFLICT_KIND_COLORS.Deviation
const expanded = ref(false)
const title = computed(() => warningsTitle(props.warnings))
</script>

<style scoped src="../common/noticeTable.css"></style>
