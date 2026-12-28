<template>
  <span class="task-status inline-flex items-center px-3 py-1.5 rounded-full text-sm font-bold" :style="{ '--c': taskStatusHex(status) }">
    <span class="task-status__dot w-2.5 h-2.5 mr-2 rounded-full" :class="{ 'animate-pulse': active }"></span>
    {{ label }}
  </span>
</template>

<script setup>
import { computed } from 'vue'
import { TASK_STATUS_LABELS, taskStatusHex } from '@/constants/taskStatus'

const props = defineProps({
  status: {
    type: String,
    required: true,
    validator: (value) => ['Planned', 'Issued', 'Setup', 'InProgress', 'Completed', 'Closed'].includes(value)
  }
})

const label = computed(() => TASK_STATUS_LABELS[props.status] ?? props.status)
const active = computed(() => props.status === 'Setup' || props.status === 'InProgress')
</script>

<style scoped>
.task-status {
  background: color-mix(in srgb, var(--c) 15%, white);
  color: color-mix(in srgb, var(--c) 45%, black);
}
.task-status__dot { background: var(--c); }
</style>
