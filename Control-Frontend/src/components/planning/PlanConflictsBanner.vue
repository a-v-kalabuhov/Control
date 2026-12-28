<template>
  <div
    v-if="store.taskCount > 0"
    class="notice"
    :style="{ borderColor: CONFLICT_KIND_COLORS[store.planCount > 0 ? 'Plan' : 'Deviation'] }"
    data-test="plan-conflicts-banner"
  >
    <div class="notice__title">
      <el-icon :color="CONFLICT_KIND_COLORS[store.planCount > 0 ? 'Plan' : 'Deviation']"><WarningFilled /></el-icon>
      <span>{{ title }}</span>
      <el-button link type="primary" size="small" data-test="plan-conflicts-toggle" @click="expanded = !expanded">
        {{ expanded ? 'Скрыть' : 'Показать' }}
      </el-button>
    </div>
    <div v-if="expanded" class="notice__scroll">
      <table class="notice__table">
        <thead>
          <tr>
            <th>Фокус</th><th>Вид</th><th>Ресурс</th><th>Задание 1</th><th>Задание 2</th><th>Начало пересечения</th><th>Длительность</th>
          </tr>
        </thead>
        <tbody>
          <tr
            v-for="c in store.items"
            :key="conflictKey(c)"
            :class="{ 'notice__row--active': conflictKey(c) === activeKey }"
            tabindex="0"
            title="Показать конфликт на диаграмме"
            data-test="plan-conflict-row"
            @click="$emit('select', c)"
            @keydown.enter.self="$emit('select', c)"
          >
            <td @click.stop>
              <el-checkbox
                size="small"
                :model-value="conflictKey(c) === focusKey"
                aria-label="Фокус на конфликте"
                data-test="plan-conflict-focus"
                @change="$emit('focus', $event ? c : null)"
              />
            </td>
            <td :style="{ color: CONFLICT_KIND_COLORS[c.kind] }">{{ CONFLICT_KIND_LABELS[c.kind] ?? c.kind }}</td>
            <td>{{ resourceLabel(c) }}</td>
            <td>{{ taskRefLabel(c.task) }}</td>
            <td>{{ taskRefLabel(c.other) }}</td>
            <td>{{ overlapStartLabel(c) }}</td>
            <td>{{ formatDuration(c.overlapSeconds * 1000) }}</td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>
</template>

<script setup>
import { ref, computed } from 'vue'
import { WarningFilled } from '@element-plus/icons-vue'
import { usePlanConflictsStore } from '@/stores/planConflicts'
import { CONFLICT_KIND_COLORS, CONFLICT_KIND_LABELS, conflictKey, overlapStartLabel, resourceLabel, taskRefLabel } from '@/utils/planConflicts'
import { formatDuration } from '@/utils/shiftTimeline'
import { plural } from '@/utils/plural'

// «N заданий требуют корректировки» над Гантом (PZP-07b): клик по строке показывает конфликт на диаграмме,
// галочка «Фокус» оставляет на ней только ТПА-участники.
defineProps({
  activeKey: { type: String, default: null },
  focusKey: { type: String, default: null }
})
defineEmits(['select', 'focus'])

const store = usePlanConflictsStore()
const expanded = ref(false)

const title = computed(() => {
  const n = store.taskCount
  const parts = []
  if (store.planCount) parts.push(`${store.planCount} ${plural(store.planCount, 'конфликт плана', 'конфликта плана', 'конфликтов плана')}`)
  if (store.deviationCount) parts.push(`${store.deviationCount} ${plural(store.deviationCount, 'конфликт отклонения', 'конфликта отклонения', 'конфликтов отклонения')}`)
  const verb = plural(n, 'требует', 'требуют', 'требуют')
  return `${n} ${plural(n, 'задание', 'задания', 'заданий')} ${verb} корректировки: ${parts.join(', ')}`
})
</script>

<style scoped src="../common/noticeTable.css"></style>
<style scoped>
.notice__table tbody tr.notice__row--active { background: #ede9fe; }
.notice__table .el-checkbox { height: 18px; }
</style>
