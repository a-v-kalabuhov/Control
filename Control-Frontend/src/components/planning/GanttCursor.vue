<template>
  <div ref="root" class="cursor">
    <template v-if="cursor">
      <div class="cursor__line" :style="{ left: cursor.x + 'px' }" data-test="cursor-line"></div>
      <div
        :class="['cursor__label', cursor.flipped && 'cursor__label--flipped']"
        :style="{ left: cursor.x + 'px', top: cursor.top + 'px' }"
        data-test="cursor-label"
      >{{ cursor.text }}</div>
    </template>
  </div>
</template>

<script setup>
import { ref, watch, onMounted, onUnmounted } from 'vue'
import { formatClock } from '@/utils/shiftTimeline'

// Линия под мышью с датой и временем. Слушает родителя сама и хранит положение у себя:
// движение мыши не должно перерисовывать всю диаграмму.
const props = defineProps({
  from: { type: Date, required: true },
  to: { type: Date, required: true },
  axis: { type: Object, default: null } // элемент оси дат: его левый край и ширина — это [from, to)
})

const LABEL_WIDTH = 110
const LABEL_OFFSET = 24

const root = ref(null)
const cursor = ref(null)
let host = null

function onMove(e) {
  const axis = props.axis?.getBoundingClientRect()
  const share = axis?.width ? (e.clientX - axis.left) / axis.width : -1
  if (share < 0 || share > 1) {
    cursor.value = null
    return
  }
  const box = root.value.getBoundingClientRect()
  const y = e.clientY - box.top
  const at = new Date(props.from.getTime() + share * (props.to.getTime() - props.from.getTime()))
  cursor.value = {
    x: e.clientX - box.left,
    top: y >= LABEL_OFFSET ? y - LABEL_OFFSET : y + LABEL_OFFSET,
    flipped: e.clientX + LABEL_WIDTH > axis.left + axis.width,
    text: `${at.toLocaleDateString('ru-RU', { day: '2-digit', month: '2-digit', year: 'numeric' })} ${formatClock(at)}`
  }
}
const hide = () => { cursor.value = null }

// Другой период под неподвижной мышью — прежнее время неверно
watch(() => [props.from.getTime(), props.to.getTime()], hide)

onMounted(() => {
  host = root.value.parentElement
  host.addEventListener('mousemove', onMove)
  host.addEventListener('mouseleave', hide)
})
onUnmounted(() => {
  host?.removeEventListener('mousemove', onMove)
  host?.removeEventListener('mouseleave', hide)
})
</script>

<style scoped>
/* Выше закреплённой шапки (z-index 3); щелчки и подсказки баров проходят насквозь */
.cursor { position: absolute; inset: 0; z-index: 4; pointer-events: none; }
.cursor__line { position: absolute; top: 0; bottom: 0; border-left: 1px solid #303133; }
.cursor__label {
  position: absolute;
  margin-left: 6px;
  padding: 0 5px;
  border-radius: 2px;
  background: #303133;
  color: #fff;
  font-size: 11px;
  line-height: 18px;
  white-space: nowrap;
}
.cursor__label--flipped { margin-left: -6px; transform: translateX(-100%); }
</style>
