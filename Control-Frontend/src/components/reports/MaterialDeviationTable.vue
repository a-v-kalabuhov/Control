<template>
  <el-card>
    <template #header>
      <div class="font-semibold">Отклонение от нормы</div>
      <div class="text-sm text-gray-500">
        По закрытым сменам. Не закрыто смен за период: {{ unclosedShiftCount }}
      </div>
    </template>

    <el-table border stripe
      :data="rows"
      row-key="key"
      :row-class-name="rowClass"
      style="width: 100%"
      @row-click="openTask"
    >
      <el-table-column label="Материал / изделие / задание" min-width="300" class-name="tree-column">
        <template #default="{ row }">
          <template v-if="row.level === 'empty'">—</template>
          <span v-else class="min-w-0">
            <span class="block">{{ row.label }}</span>
            <span v-if="row.article" class="block text-xs text-gray-500">{{ row.article }}</span>
            <span v-if="row.hasManualOutput" class="block text-xs text-yellow-600" data-test="manual-output">
              Ручной выпуск: {{ formatPieces(row.factQuantity) }} шт,
              автоматический: {{ formatPieces(row.automaticQuantity) }} шт
            </span>
          </span>
        </template>
      </el-table-column>
      <el-table-column
        v-for="column in columns"
        :key="column.label"
        :label="column.label"
        min-width="120"
        align="right"
      >
        <template #default="{ row }">{{ cellText(row, column) }}</template>
      </el-table-column>
    </el-table>
  </el-card>
</template>

<script setup>
import { computed } from 'vue'
import {
  deviationRows, formatKg, formatPercent, formatGramsPerPart, formatPieces
} from '@/utils/materialReport'

// Часть 2 отчёта о расходе (BL-57): дерево «материал → изделие → задание» по закрытым сменам.
const props = defineProps({
  deviations: { type: Array, default: () => [] },
  unclosedShiftCount: { type: Number, default: 0 }
})

const emit = defineEmits(['open-task'])

// perPart: в строке материала пусто — среднее по разным изделиям ничего не значит.
const columns = [
  { label: 'План, шт', field: 'planQuantity', format: formatPieces, perPart: true },
  { label: 'Факт, шт', field: 'factQuantity', format: formatPieces, perPart: true },
  { label: 'Норма, г/дет.', field: 'normGramsPerPart', format: formatGramsPerPart, perPart: true },
  { label: 'Факт, г/дет.', field: 'factGramsPerPart', format: formatGramsPerPart, perPart: true },
  { label: 'Перерасход, кг', field: 'overrunGrams', format: (v) => formatKg(v, { signed: true }) },
  { label: '%', field: 'overrunPercent', format: formatPercent }
]

const rows = computed(() => deviationRows(props.deviations))

const cellText = (row, column) =>
  column.perPart && row.level === 'material' ? '' : column.format(row[column.field])

const rowClass = ({ row }) => {
  if (row.level === 'material') return 'font-semibold'
  return row.level === 'task' ? 'cursor-pointer' : ''
}

const openTask = (row) => {
  if (row.level === 'task') emit('open-task', row.taskId)
}
</script>

<style scoped>
/* Отступ, стрелка и подпись — в один ряд: длинная подпись переносится внутри своей колонки, а не под отступ */
:deep(td.tree-column .cell) {
  display: flex;
  align-items: flex-start;
}

:deep(td.tree-column .el-table__indent),
:deep(td.tree-column .el-table__placeholder),
:deep(td.tree-column .el-table__expand-icon) {
  flex-shrink: 0;
}
</style>
