<template>
  <div class="gantt">
    <div class="gantt__head">
      <div class="gantt__name"></div>
      <div class="gantt__axis">
        <span v-for="t in ticks" :key="t.at.getTime()" class="tick" :style="{ left: t.pct + '%' }">{{ t.label }}</span>
      </div>
    </div>
    <div v-for="row in rows" :key="row.imm.id" class="gantt__row">
      <div class="gantt__name">
        <div class="gantt__imm">
          <div>{{ row.imm.name }}</div>
          <el-tag v-if="!row.imm.isActive" size="small" type="info">в архиве</el-tag>
          <div v-if="row.conflicts.length" class="gantt__conflicts" :style="{ color: CONFLICT_KIND_COLORS[worstKind(row.conflicts)] }">
            <button
              v-if="row.earlier" type="button" title="К более раннему конфликту" aria-label="К более раннему конфликту"
              data-test="conflict-earlier" @click="$emit('show-conflict', row.earlier, row.imm.id)"
            >←</button>
            <button
              type="button" :title="conflictsTitle(row)" :aria-label="`Конфликты: ${row.conflicts.length}, показать на диаграмме`"
              data-test="conflict-icon" @click="$emit('show-conflict', nextConflict(row.conflicts, activeConflictKey, from, to), row.imm.id)"
            ><el-icon><WarningFilled /></el-icon></button>
            <button
              v-if="row.later" type="button" title="К более позднему конфликту" aria-label="К более позднему конфликту"
              data-test="conflict-later" @click="$emit('show-conflict', row.later, row.imm.id)"
            >→</button>
          </div>
        </div>
        <div class="gantt__kinds">
          <div v-for="lane in laneCount(row)" :key="lane" class="gantt__kind-pair" data-test="lane-kinds">
            <span>План</span><span>Факт</span>
          </div>
        </div>
      </div>
      <div class="gantt__track" :style="{ height: trackHeight(row) + 'px' }">
        <div v-for="lane in laneCount(row)" :key="`bg-${lane}`" class="lane-bg" :style="{ top: (lane - 1) * LANE_HEIGHT + 'px' }"></div>
        <div v-for="t in ticks" :key="t.at.getTime()" class="grid" :style="{ left: t.pct + '%' }"></div>
        <div v-if="nowPct != null" class="now-line now-mark" :style="{ left: nowPct + '%' }"></div>
        <div
          v-for="(item, i) in row.tasks"
          :key="item.task.id"
          class="pair-lane"
          :style="{ top: lanes.get(row.imm.id)[i] * LANE_HEIGHT + 'px' }"
        >
          <GanttTaskPair
            :item="item" :from="from" :to="to" :now="now"
            :highlighted="highlightIds.includes(item.task.id)"
            @select="$emit('select', $event)"
          />
        </div>
      </div>
    </div>
    <el-empty v-if="rows.length === 0" description="Нет ТПА" />
  </div>
</template>

<script setup>
import { computed } from 'vue'
import { WarningFilled } from '@element-plus/icons-vue'
import GanttTaskPair from './GanttTaskPair.vue'
import { rowLanes } from '@/utils/planningBoard'
import { CONFLICT_KIND_COLORS, conflictsOfImm, conflictTimeLine, nearestOnSide, nextConflict, worstKind } from '@/utils/planConflicts'

const LANE_HEIGHT = 44

const props = defineProps({
  board: { type: Object, required: true },
  from: { type: Date, required: true },
  to: { type: Date, required: true },
  now: { type: Date, required: true },
  ticks: { type: Array, default: () => [] },
  // Конфликты всех незавершённых заданий: у ТПА бывают и вне выбранного периода
  conflicts: { type: Array, default: () => [] },
  activeConflictKey: { type: String, default: null },
  highlightIds: { type: Array, default: () => [] },
  onlyImmIds: { type: Array, default: null } // фокус на конфликте; null — все ТПА
})
defineEmits(['select', 'show-conflict'])

const rows = computed(() => props.board.rows
  .filter(r => !props.onlyImmIds || props.onlyImmIds.includes(r.imm.id))
  .map(r => {
    const conflicts = conflictsOfImm(props.conflicts, r.imm.id)
    return {
      ...r,
      conflicts,
      earlier: nearestOnSide(conflicts, props.from, props.to, -1),
      later: nearestOnSide(conflicts, props.from, props.to, 1)
    }
  }))

const conflictsTitle = (row) => row.conflicts.map(conflictTimeLine).join('\n')

const lanes = computed(() => new Map(props.board.rows.map(r => [r.imm.id, rowLanes(r.tasks, props.now)])))

function laneCount(row) {
  const used = lanes.value.get(row.imm.id)
  return used.length ? Math.max(...used) + 1 : 1
}
const trackHeight = (row) => laneCount(row) * LANE_HEIGHT

const nowPct = computed(() => {
  const n = props.now.getTime()
  const f = props.from.getTime()
  const t = props.to.getTime()
  return n >= f && n < t ? (n - f) / (t - f) * 100 : null
})
</script>

<style scoped src="./ganttMarks.css"></style>
<style scoped src="./ganttGrid.css"></style>
<style scoped>
.gantt__conflicts { display: flex; align-items: center; gap: 2px; }
.gantt__conflicts button { padding: 0 3px; line-height: 16px; cursor: pointer; }
.gantt__conflicts button:hover { background: #f3f4f6; }
.now-line { position: absolute; top: 0; bottom: 0; z-index: 2; pointer-events: none; }
</style>
