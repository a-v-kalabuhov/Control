<template>
  <div
    v-if="layout"
    :class="['pair', conflictKind && `pair--conflict-${conflictKind.toLowerCase()}`, highlighted && 'pair--highlighted', muted && 'pair--muted']"
    :data-task-id="muted ? undefined : item.task.id"
    :data-conflict="conflictKind || undefined"
    :style="{ left: layout.box.leftPct + '%', width: layout.box.widthPct + '%', '--c': color }"
    :title="title"
    @click="$emit('select', item.task)"
  >
    <div class="row row--plan">
      <div
        v-for="s in layout.plan"
        :key="s.kind"
        :class="['seg', `seg--plan-${s.kind}`]"
        :style="{ left: s.leftPct + '%', width: s.widthPct + '%' }"
        :data-kind="`plan-${s.kind}`"
      ></div>
      <span class="label">
        {{ label }} <span v-for="m in planMarks" :key="m.text" class="mark">{{ m.text }}</span>
      </span>
    </div>
    <div class="row row--fact">
      <div
        v-for="s in layout.fact"
        :key="s.kind"
        :class="['seg', `seg--fact-${s.kind}`]"
        :style="{ left: s.leftPct + '%', width: s.widthPct + '%' }"
        :data-kind="`fact-${s.kind}`"
      ></div>
      <span v-if="factMarks.length" class="label">
        <span v-for="m in factMarks" :key="m.text" class="mark">{{ m.text }}</span>
      </span>
    </div>
  </div>
</template>

<script setup>
import { computed } from 'vue'
import { worstKind } from '@/utils/planConflicts'
import { pairLayout, boardMarks, planLabel, tooltipLines } from '@/utils/planningBoard'
import { taskStatusHex } from '@/constants/taskStatus'

const props = defineProps({
  item: { type: Object, required: true },
  from: { type: Date, required: true },
  to: { type: Date, required: true },
  now: { type: Date, required: true },
  muted: { type: Boolean, default: false }, // задание другого заказа: показывает, что ТПА занят
  highlighted: { type: Boolean, default: false } // участник выбранного конфликта
})
defineEmits(['select'])

const layout = computed(() => pairLayout(props.item, props.from, props.to, props.now))
const color = computed(() => taskStatusHex(props.item.task.status))
const conflictKind = computed(() => worstKind(props.item.conflicts))
const marks = computed(() => boardMarks(props.item))
const planMarks = computed(() => marks.value.filter(m => m.row === 'plan'))
const factMarks = computed(() => marks.value.filter(m => m.row === 'fact'))
const label = computed(() => planLabel(props.item))
const title = computed(() => tooltipLines(props.item).join('\n'))
</script>

<style scoped src="./ganttMarks.css"></style>
<style scoped>
.pair {
  position: absolute;
  min-width: 3px;
  height: 40px;
  cursor: pointer;
}
.row {
  position: relative;
  height: 18px;
  margin-bottom: 2px;
  overflow: hidden;
}
.label {
  position: absolute;
  left: 4px;
  right: 4px;
  top: 1px;
  font-size: 11px;
  line-height: 16px;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  color: #303133;
  pointer-events: none;
}
.mark {
  margin-right: 4px;
  padding: 0 3px;
  border-radius: 2px;
  background: rgb(255 255 255 / 90%);
  color: #b91c1c;
  font-weight: 600;
}
</style>
