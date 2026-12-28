<template>
  <div v-if="warnings.length" class="notice" :style="{ borderColor: COLOR }" data-test="order-warnings-banner">
    <div class="notice__title">
      <el-icon :color="COLOR"><WarningFilled /></el-icon>
      <span>{{ title }}</span>
      <el-button link type="primary" size="small" data-test="order-warnings-toggle" @click="expanded = !expanded">
        {{ expanded ? 'Скрыть' : 'Показать' }}
      </el-button>
    </div>
    <div v-if="expanded" class="notice__scroll">
      <table class="notice__table">
        <thead>
          <tr><th>Вид</th><th>Заказ</th><th>Заказчик</th><th>Изделие</th><th>Срок</th><th>Подробности</th></tr>
        </thead>
        <tbody>
          <tr
            v-for="w in warnings"
            :key="w.key"
            :class="{ 'notice__row--active': w.order.id === activeOrderId }"
            tabindex="0"
            :title="rowTitle"
            data-test="order-warning-row"
            @click="$emit('select', w.order.id)"
            @keydown.enter="$emit('select', w.order.id)"
          >
            <td :style="{ color: COLOR }">{{ w.kind }}</td>
            <td>{{ orderTitle(w.order) }}</td>
            <td>{{ w.order.customer ?? '—' }}</td>
            <td>{{ w.order.productArticle ?? '—' }}</td>
            <td>{{ dateLabel(w.order.dueDate) }}</td>
            <td>{{ w.details ?? `Позже срока на ${formatDuration(w.lateSeconds * 1000)}` }}</td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>
</template>

<script setup>
import { ref, computed } from 'vue'
import { WarningFilled } from '@element-plus/icons-vue'
import { dateLabel, orderTitle, orderWarnings } from '@/utils/ordersBoard'
import { formatDuration } from '@/utils/shiftTimeline'
import { CONFLICT_KIND_COLORS } from '@/utils/planConflicts'
import { plural } from '@/utils/plural'

// Предупреждения по активным заказам (PZP-07e) — по всем, а не только по видимому периоду
const props = defineProps({
  orders: { type: Array, required: true },
  activeOrderId: { type: String, default: null },
  rowTitle: { type: String, default: 'Показать заказ на диаграмме' } // что делает щелчок по строке
})
defineEmits(['select'])

const COLOR = CONFLICT_KIND_COLORS.Deviation
const expanded = ref(false)
const warnings = computed(() => orderWarnings(props.orders))

const title = computed(() => {
  const count = (test) => props.orders.filter(test).length
  const n = new Set(warnings.value.map(w => w.order.id)).size
  const shortage = count(o => o.shortageQuantity > 0)
  const late = count(o => o.lateSeconds != null)
  const parts = []
  if (shortage) parts.push(`не хватает заданий — ${shortage}`)
  if (late) parts.push(`выход за срок — ${late}`)
  return `${n} ${plural(n, 'заказ требует', 'заказа требуют', 'заказов требуют')} внимания: ${parts.join(', ')}`
})
</script>

<style scoped src="../common/noticeTable.css"></style>
<style scoped>
.notice__table tbody tr.notice__row--active { background: #ede9fe; }
</style>
