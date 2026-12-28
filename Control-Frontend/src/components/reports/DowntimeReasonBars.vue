<template>
  <div class="space-y-1">
    <button
      v-for="row in rows"
      :key="row.key"
      type="button"
      class="w-full flex items-center gap-3 px-2 py-1 rounded text-left text-sm hover:bg-gray-100"
      :class="{ 'bg-gray-100 font-semibold': row.key === activeKey }"
      :aria-expanded="row.key === activeKey"
      @click="$emit('select', row.reason)"
    >
      <span class="w-48 shrink-0 break-words" data-test="reason-name">{{ row.label }}</span>
      <span class="flex-1 min-w-0">
        <span
          class="block h-4 rounded-sm"
          :class="row.reason.reasonId === null ? 'bg-gray-400' : 'bg-blue-500'"
          :style="{ width: row.width }"
          :data-test="row.reason.reasonId === null ? 'bar-none' : 'bar'"
        />
      </span>
      <span class="w-16 shrink-0 text-right tabular-nums" data-test="reason-share">{{ row.share }}</span>
      <span class="w-48 shrink-0 tabular-nums">{{ row.value }}</span>
    </button>
  </div>
</template>

<script setup>
import { computed } from 'vue'
import { formatHours, formatShare, formatDowntimeCount, reasonKey, reasonLabel } from '@/utils/downtimeReport'

// Горизонтальные полосы причин простоев — разметкой: высота растёт сама, клик и клавиатура без обвязки.
const props = defineProps({
  // reasons из сводки отчёта, порядок задаёт бэкенд
  reasons: { type: Array, required: true },
  // reasonKey открытой причины
  activeKey: { type: String, default: null }
})
defineEmits(['select'])

const rows = computed(() => {
  const max = Math.max(...props.reasons.map(r => r.seconds), 1)
  const total = props.reasons.reduce((sum, r) => sum + r.seconds, 0)
  return props.reasons.map(reason => ({
    reason,
    key: reasonKey(reason),
    label: reasonLabel(reason),
    share: formatShare(reason.seconds, total),
    width: `${(reason.seconds / max) * 100}%`,
    value: `${formatHours(reason.seconds)} · ${formatDowntimeCount(reason.eventCount)}`
  }))
})
</script>
