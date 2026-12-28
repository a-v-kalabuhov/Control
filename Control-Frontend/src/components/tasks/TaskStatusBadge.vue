<template>
  <el-tag size="small" class="task-status font-medium" :style="{ '--c': taskStatusHex(status) }">
    {{ label }}
  </el-tag>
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
</script>

<style scoped>
.task-status {
  border-color: color-mix(in srgb, var(--c) 60%, white);
  background: color-mix(in srgb, var(--c) 15%, white);
  color: color-mix(in srgb, var(--c) 45%, black);
}
</style>
