<template>
  <div class="legend">
    <div v-for="group in GROUPS" :key="group.title" class="legend__group">
      <span class="legend__title">{{ group.title }}:</span>
      <span v-for="item in group.items" :key="item.label" class="legend__item" data-test="legend-item">
        <span class="legend__swatch" :class="item.frame" :style="{ '--c': item.color ?? SAMPLE_COLOR }">
          <span :class="item.now ? 'legend__now' : ['seg', item.seg]"></span>
        </span>
        {{ item.label }}
      </span>
    </div>
  </div>
</template>

<script setup>
import { GANTT_STATUS_COLORS } from '@/utils/planningBoard'
import { TASK_STATUS_LABELS } from '@/constants/taskStatus'

// Образцы участков — цветом, которого нет среди статусов: вид участка от статуса не зависит
const SAMPLE_COLOR = '#606266'

const GROUPS = [
  {
    title: 'Цвет — статус задания',
    items: Object.entries(GANTT_STATUS_COLORS)
      .map(([status, color]) => ({ label: TASK_STATUS_LABELS[status], color, seg: 'seg--fact-release' }))
  },
  {
    title: 'План (верхняя полоса)',
    items: [
      { label: 'наладка', seg: 'seg--plan-setup' },
      { label: 'выпуск', seg: 'seg--plan-release' },
      { label: 'буфер', seg: 'seg--plan-buffer' }
    ]
  },
  {
    title: 'Факт (нижняя полоса)',
    items: [
      { label: 'наладка', seg: 'seg--fact-setup' },
      { label: 'выпуск', seg: 'seg--fact-release' },
      { label: 'прогноз', seg: 'seg--fact-forecast' },
      { label: 'остаток буфера', seg: 'seg--fact-remaining' },
      { label: 'перерасход', seg: 'seg--fact-overrun' }
    ]
  },
  {
    title: 'Отметки',
    items: [
      { label: 'конфликт плана', frame: 'pair--conflict-plan' },
      { label: 'конфликт отклонения', frame: 'pair--conflict-deviation' },
      { label: 'текущее время', now: true }
    ]
  }
]
</script>

<style scoped src="./ganttMarks.css"></style>
<style scoped>
.legend {
  display: flex;
  flex-wrap: wrap;
  gap: 6px 24px;
  font-size: 12px;
  color: #606266;
}
.legend__group { display: flex; flex-wrap: wrap; align-items: center; gap: 4px 12px; }
.legend__title { font-weight: 600; }
.legend__item { display: inline-flex; align-items: center; gap: 6px; white-space: nowrap; }
.legend__swatch { position: relative; flex: none; width: 24px; height: 12px; }
.legend__swatch .seg { left: 0; right: 0; }
.legend__now { position: absolute; top: 0; bottom: 0; left: 11px; border-left: 2px solid #f56c6c; }
</style>
