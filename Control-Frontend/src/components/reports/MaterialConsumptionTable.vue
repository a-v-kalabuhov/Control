<template>
  <el-card>
    <template #header>
      <span class="font-semibold">Расход за период</span>
    </template>

    <el-table border stripe :data="rows" row-key="key" :row-class-name="rowClass" style="width: 100%">
      <el-table-column label="Материал" min-width="220">
        <template #default="{ row }">
          <div>{{ row.label }}</div>
          <div v-if="row.article" class="text-xs text-gray-500" data-test="article">{{ row.article }}</div>
        </template>
      </el-table-column>
      <el-table-column label="План, кг" min-width="110" align="right">
        <template #default="{ row }">{{ formatKg(row.planGrams) }}</template>
      </el-table-column>
      <el-table-column label="Факт, кг" min-width="110" align="right">
        <template #default="{ row }">{{ formatKg(row.factGrams) }}</template>
      </el-table-column>
      <el-table-column label="в т. ч. предварительно, кг" min-width="150" align="right">
        <template #default="{ row }">{{ row.preliminaryGrams ? formatKg(row.preliminaryGrams) : '—' }}</template>
      </el-table-column>
      <el-table-column label="Отклонение, кг" min-width="130" align="right">
        <template #default="{ row }">{{ formatKg(row.deviationGrams, { signed: true }) }}</template>
      </el-table-column>
      <el-table-column label="Отклонение, %" min-width="130" align="right">
        <template #default="{ row }">{{ formatPercent(row.deviationPercent) }}</template>
      </el-table-column>
    </el-table>
  </el-card>
</template>

<script setup>
import { computed } from 'vue'
import { formatKg, formatPercent, materialLabel } from '@/utils/materialReport'

// Часть 1 отчёта о расходе (BL-57): материалы по типам с промежуточными итогами.
const props = defineProps({
  groups: { type: Array, default: () => [] }
})

// У «Материал не указан» строка одна: заголовок и итог повторили бы её.
const GROUP_TITLES = { plastic: 'Пластики', colorant: 'Красители' }

const rows = computed(() => props.groups.flatMap(group => {
  const materials = group.materials.map(m => ({
    ...m,
    key: `material:${m.materialId ?? 'none'}`,
    label: materialLabel(m)
  }))
  const title = GROUP_TITLES[group.type]
  return title
    ? [{ ...group.total, key: `group:${group.type}`, label: title, isGroup: true }, ...materials]
    : materials
}))

const rowClass = ({ row }) => row.isGroup ? 'font-semibold' : ''
</script>
