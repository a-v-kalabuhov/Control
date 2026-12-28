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
<style scoped>
.gantt { min-width: 720px; }
.gantt__head, .gantt__row { display: flex; }
.gantt__head { position: sticky; top: var(--page-sticky-top); z-index: 3; background: #fff; }
.gantt__row { border-top: 1px solid #ebeef5; }
.gantt__name {
  display: flex;
  flex: 0 0 200px;
  font-size: 13px;
  font-weight: 500;
  color: #303133;
}
.gantt__imm { flex: 1; min-width: 0; padding: 4px 8px; line-height: 16px; overflow-wrap: anywhere; }
.gantt__conflicts { display: flex; align-items: center; gap: 2px; }
.gantt__conflicts button { padding: 0 3px; line-height: 16px; cursor: pointer; }
.gantt__conflicts button:hover { background: #f3f4f6; }
/* Подписи и фон строк повторяют высоты дорожки: план 0–21, факт 21–44 */
.gantt__kinds { flex: 0 0 40px; font-size: 10px; font-weight: 400; color: #606266; }
.gantt__kind-pair { height: 44px; border-bottom: 1px solid #dcdfe6; }
.gantt__kind-pair:last-child { border-bottom: 0; }
.gantt__kind-pair span { display: block; height: 22px; padding-left: 6px; line-height: 21px; }
.gantt__kind-pair span:last-child { height: 21px; background: #eef1f5; }
.lane-bg {
  position: absolute;
  left: 0;
  right: 0;
  height: 44px;
  background: linear-gradient(to bottom, #fff 21px, #dcdfe6 21px 22px, #eef1f5 22px);
}
.lane-bg + .lane-bg { border-top: 1px solid #dcdfe6; }
.gantt__axis { position: relative; flex: 1; height: 24px; }
.tick {
  position: absolute;
  transform: translateX(2px);
  font-size: 11px;
  color: #909399;
  white-space: nowrap;
}
.gantt__track { position: relative; flex: 1; }
.grid { position: absolute; top: 0; bottom: 0; border-left: 1px solid #ebeef5; }
.now-line { position: absolute; top: 0; bottom: 0; z-index: 2; pointer-events: none; }
.pair-lane { position: absolute; left: 0; right: 0; height: 40px; margin-top: 2px; pointer-events: none; }
.pair-lane :deep(.pair) { pointer-events: auto; }
</style>
