<template>
  <div class="legend">
    <div v-for="group in GROUPS" :key="group.title" class="legend__group">
      <span class="legend__title">{{ group.title }}</span>
      <div class="legend__items">
        <span v-for="item in group.items" :key="item.label" class="legend__item" data-test="legend-item">
          <span class="legend__swatch" :class="item.frame" :style="{ '--c': item.color ?? SAMPLE_COLOR }">
            <span :class="item.now ? 'legend__now now-mark' : ['seg', item.seg]"></span>
          </span>
          {{ item.label }}
        </span>
      </div>
    </div>
  </div>
</template>

<script setup>
import { TASK_STATUS_LABELS, TASK_STATUS_HEX } from '@/constants/taskStatus'

// Образцы участков — цветом задания «В работе»: выглядят так же, как на диаграмме
const SAMPLE_COLOR = TASK_STATUS_HEX.InProgress

const GROUPS = [
  {
    title: 'Цвет — статус задания',
    items: Object.entries(TASK_STATUS_HEX)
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
  display: grid;
  gap: 4px;
  font-size: 12px;
  color: #606266;
}
.legend__group { display: grid; grid-template-columns: 160px 1fr; align-items: baseline; }
.legend__title { font-weight: 600; }
.legend__items { display: flex; flex-wrap: wrap; gap: 4px 16px; }
.legend__item { display: inline-flex; align-items: center; gap: 6px; white-space: nowrap; }
.legend__swatch { position: relative; flex: none; width: 24px; height: 12px; }
.legend__swatch .seg { left: 0; right: 0; }
.legend__now { position: absolute; top: 0; bottom: 0; left: 11px; }
</style>
