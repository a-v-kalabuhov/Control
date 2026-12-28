<template>
  <div class="gantt">
    <div class="gantt__head">
      <div class="gantt__name"></div>
      <div ref="axis" class="gantt__axis">
        <span v-for="t in ticks" :key="t.at.getTime()" class="tick" :style="{ left: t.pct + '%' }">{{ t.label }}</span>
        <div v-if="nowPct != null" class="line now-mark" :style="{ left: nowPct + '%' }" data-test="axis-now"></div>
      </div>
    </div>
    <section
      v-for="group in groups"
      :key="group.key"
      :class="['bundle', group.key === activeOrderId && 'bundle--active']"
      :data-order-id="group.key"
    >
      <div class="bundle__head" :style="{ minHeight: group.labelsHeight + 'px' }">
        <div class="bundle__title">
          <template v-if="group.order">
            <div class="bundle__number">
              <button
                type="button" class="bundle__link" title="Открыть карточку заказа" data-test="open-order"
                @click="$emit('open-order', group.order.id)"
              >{{ orderTitle(group.order) }}</button>
              <el-tag v-if="group.order.status !== 'Active'" size="small" type="info">{{ STATUS_LABELS[group.order.status] }}</el-tag>
            </div>
            <div>{{ [group.order.productArticle, group.order.customer].filter(Boolean).join(' · ') }}</div>
            <div>Срок {{ dateLabel(group.order.dueDate) }}</div>
            <div
              v-if="group.order.forecastDate"
              :class="{ 'bundle__warn': new Date(group.order.forecastAt) > new Date(group.order.dueAt) }"
              title="Прогнозная дата завершения заказа" data-test="forecast"
            >Прогноз {{ dateLabel(group.order.forecastDate) }}</div>
            <div :class="{ 'bundle__warn': group.order.shortageQuantity > 0 }" data-test="coverage">{{ coverageLabel(group.order) }}</div>
          </template>
          <div v-else class="bundle__number">Без заказа</div>
        </div>
        <div class="bundle__labels">
          <span
            v-for="m in group.marks"
            :key="m.key"
            :class="['mark-label', `mark-label--${m.kind}`, m.late && 'mark-label--late', m.flipped && 'mark-label--flipped']"
            :style="{ left: m.pct + '%', top: m.level * LABEL_HEIGHT + 2 + 'px' }"
            :title="m.late ? `${m.text} — позже срока` : m.text"
            data-test="mark-label"
          >{{ m.text }}</span>
        </div>
      </div>
      <div v-for="row in group.rows" :key="row.imm.id" class="gantt__row" data-test="bundle-row">
        <div class="gantt__name">
          <div class="gantt__imm">
            {{ row.imm.name }}
            <el-tag v-if="!row.imm.isActive" size="small" type="info">в архиве</el-tag>
          </div>
          <div class="gantt__kinds">
            <div v-for="lane in row.laneCount" :key="lane" class="gantt__kind-pair"><span>План</span><span>Факт</span></div>
          </div>
        </div>
        <div class="gantt__track" :style="{ height: row.laneCount * LANE_HEIGHT + 'px' }">
          <div v-for="lane in row.laneCount" :key="`bg-${lane}`" class="lane-bg" :style="{ top: (lane - 1) * LANE_HEIGHT + 'px' }"></div>
          <div v-for="t in ticks" :key="t.at.getTime()" class="grid" :style="{ left: t.pct + '%' }"></div>
          <div
            v-for="(item, i) in row.tasks" :key="item.task.id" class="pair-lane"
            :style="{ top: row.lanes[i] * LANE_HEIGHT + 'px' }"
          >
            <GanttTaskPair
              :item="item" :from="from" :to="to" :now="now"
              :muted="(item.task.orderId ?? null) !== group.orderId"
              :highlighted="highlightIds.includes(item.task.id)"
              @select="$emit('select', $event)"
            />
          </div>
        </div>
      </div>
      <div v-if="group.rows.length === 0" class="bundle__empty" data-test="bundle-empty">{{ emptyText(group.order) }}</div>
      <div class="bundle__lines">
        <div v-if="nowPct != null" class="line now-mark" :style="{ left: nowPct + '%' }"></div>
        <div
          v-for="m in group.marks" :key="m.key"
          :class="['line', m.kind === 'due' ? 'due-mark' : 'end-mark']"
          :style="{ left: m.pct + '%' }" :data-test="`line-${m.kind}`"
        ></div>
      </div>
    </section>
    <el-empty v-if="groups.length === 0" description="Нет заказов" />
    <GanttCursor :from="from" :to="to" :axis="axis" />
  </div>
</template>

<script setup>
import { ref, computed, onMounted, onUnmounted } from 'vue'
import GanttCursor from './GanttCursor.vue'
import GanttTaskPair from './GanttTaskPair.vue'
import { rowLanes } from '@/utils/planningBoard'
import { coverageLabel, dateLabel, filterGroups, orderGroups, orderMarks, orderTitle, placeLabels } from '@/utils/ordersBoard'

const LANE_HEIGHT = 44
const LABEL_HEIGHT = 16
const STATUS_LABELS = { Completed: 'выполнен', Cancelled: 'отменён' }

const props = defineProps({
  board: { type: Object, required: true },
  orders: { type: Array, required: true },
  from: { type: Date, required: true },
  to: { type: Date, required: true },
  now: { type: Date, required: true },
  ticks: { type: Array, default: () => [] },
  highlightIds: { type: Array, default: () => [] },
  filter: { type: String, default: 'all' }, // ORDER_FILTERS
  activeOrderId: { type: String, default: null },
  onlyTaskIds: { type: Array, default: null } // фокус на конфликте: только заказы его заданий; null — все
})
defineEmits(['select', 'open-order'])

// Ширина дорожки нужна, чтобы развести подписи по уровням; до измерения — типичная
const axis = ref(null)
const trackWidth = ref(900)
const measure = () => { trackWidth.value = axis.value?.clientWidth || trackWidth.value }
let observer = null
onMounted(() => {
  measure()
  if (typeof ResizeObserver === 'undefined') return
  observer = new ResizeObserver(measure)
  observer.observe(axis.value)
})
onUnmounted(() => observer?.disconnect())

const rows = computed(() => new Map(props.board.rows.map(r => {
  const lanes = rowLanes(r.tasks, props.now)
  return [r.imm.id, { ...r, lanes, laneCount: lanes.length ? Math.max(...lanes) + 1 : 1 }]
})))

// Фокус на конфликте важнее фильтра: его задания могут быть в скрытых заказах
const groups = computed(() => filterGroups(orderGroups(props.board, props.orders), props.onlyTaskIds ? 'all' : props.filter)
  .filter(g => !props.onlyTaskIds || g.rows.some(r => r.tasks.some(t =>
    (t.task.orderId ?? null) === g.orderId && props.onlyTaskIds.includes(t.task.id))))
  .map(g => {
    const marks = placeLabels(orderMarks(g.order, props.from, props.to), trackWidth.value)
    return {
      ...g,
      rows: g.rows.map(r => rows.value.get(r.imm.id)),
      marks,
      labelsHeight: marks.length ? (Math.max(...marks.map(m => m.level)) + 1) * LABEL_HEIGHT + 4 : 0
    }
  }))

const emptyText = (order) => order.tasks.length === 0 ? 'Нет заданий' : `Заданий вне показанного периода: ${order.tasks.length}`

const nowPct = computed(() => {
  const f = props.from.getTime()
  const pct = (props.now.getTime() - f) / (props.to.getTime() - f) * 100
  return pct >= 0 && pct < 100 ? pct : null
})
</script>

<style scoped src="./ganttMarks.css"></style>
<style scoped src="./ganttGrid.css"></style>
<style scoped>
.gantt { position: relative; }
.bundle { position: relative; border-top: 2px solid #909399; }
.bundle--active { background: #f5f3ff; }
.bundle__head { display: flex; background: #f5f7fa; }
.bundle--active .bundle__head { background: #ede9fe; }
.bundle__title { box-sizing: border-box; border-right: 2px solid #4b5563; flex: 0 0 200px; padding: 4px 8px; font-size: 11px; line-height: 15px; color: #606266; overflow-wrap: anywhere; }
.bundle__number { font-size: 13px; font-weight: 600; color: #303133; }
.bundle__link { padding: 0; border: 0; background: none; font: inherit; color: var(--el-color-primary); text-align: left; cursor: pointer; }
.bundle__link:hover { text-decoration: underline; }
.bundle__warn { color: #c2410c; font-weight: 600; }
.bundle__labels { position: relative; flex: 1; }
/* У пустого пучка нет колонки названий — границу колонки рисует псевдоэлемент */
.bundle__empty::before { content: ''; position: absolute; top: 0; bottom: 0; left: 0; width: 200px; box-sizing: border-box; border-right: 2px solid #4b5563; }
.bundle__empty { position: relative; padding: 6px 8px 6px 208px; border-top: 1px solid #ebeef5; font-size: 12px; color: #606266; }
/* Линии — на всю высоту пучка поверх дорожек; щелчки проходят к барам */
.bundle__lines { position: absolute; top: 0; bottom: 0; left: 200px; right: 0; overflow: hidden; pointer-events: none; }
.line { position: absolute; top: 0; bottom: 0; }
/* Непрозрачный фон: чужие линии не перечёркивают текст */
.mark-label { position: absolute; z-index: 1; margin-left: 3px; padding: 0 3px; background: #f5f7fa; font-size: 11px; line-height: 15px; white-space: nowrap; color: #0f766e; }
.mark-label--due { color: #1e3a8a; font-weight: 600; }
.mark-label--late { color: #b91c1c; font-weight: 600; }
.mark-label--flipped { margin-left: 0; transform: translateX(-100%); }
</style>
