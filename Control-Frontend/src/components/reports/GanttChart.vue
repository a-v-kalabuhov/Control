<template>
  <div>
    <div ref="chartRef" class="w-full h-96"></div>
    <div class="flex flex-wrap gap-5 justify-center mt-3 text-sm text-gray-600">
      <div v-for="item in legend" :key="item.type" data-test="legend-item" class="flex items-center gap-1.5">
        <span class="inline-block w-4 h-4 rounded" :style="{ background: item.color }"></span>
        {{ item.label }}
      </div>
    </div>
  </div>
</template>

<script setup>
import { ref, onMounted, onUnmounted, watch } from 'vue'
import * as echarts from 'echarts'
import dayjs from 'dayjs'
import { REPORT_STATUS, REPORT_STATUS_KEYS } from '@/constants/effectiveStatus'
import { NO_REASON_LABEL } from '@/utils/statusRows'
import { escapeHtml } from '@/utils/escapeHtml'
import { utcOffsetMinutes } from '@/utils/factoryTime' // подключает и плагин dayjs.tz

const props = defineProps({
  data: {
    type: Array,
    default: () => []
  },
  shifts: {
    type: Array,
    default: () => []
  },
  // Период отчёта с сервера (смена или сутки завода), UTC
  periodStart: {
    type: String,
    required: true
  },
  periodEnd: {
    type: String,
    required: true
  },
  // Пояс завода: в нём сервер считает сутки и смены, в нём же показываем время
  timeZone: {
    type: String,
    required: true
  },
  // Отчёт за смену: сервер отдаёт хронологию с полями ±30 мин
  shiftSelected: {
    type: Boolean,
    default: false
  }
})

const emit = defineEmits(['segment-click'])

const chartRef = ref(null)
let chart = null

// Цвета и подписи — общая палитра эффективных состояний (как карточка ТПА и «Производительность»).
const statusMeta = (type) => REPORT_STATUS[type] ?? REPORT_STATUS.NoData

const legend = REPORT_STATUS_KEYS.map(type => ({ type, color: REPORT_STATUS[type].hex, label: REPORT_STATUS[type].label }))

const HOUR = 60 * 60 * 1000

// ECharts умеет только пояс браузера или UTC, поэтому ось — «стенные часы» завода, записанные как UTC
// (useUTC). Смещение одно на весь отчёт (на его начало): при переводе часов внутри суток ось остаётся
// непрерывной, а подсказка и ползунок показывают точное время.
const axisShift = () => utcOffsetMinutes(props.periodStart, props.timeZone) * 60 * 1000
const toAxis = (ts) => ts + axisShift()
const fromAxis = (value) => value - axisShift()

const formatTime = (ts) => dayjs(ts).tz(props.timeZone).format('HH:mm:ss')

const computeAxisBounds = () => {
  const margin = props.shiftSelected ? HOUR / 2 : 0
  return {
    min: toAxis(dayjs(props.periodStart).valueOf() - margin),
    max: toAxis(dayjs(props.periodEnd).valueOf() + margin)
  }
}

// Строим список markLine: тонкая серая сетка по целым часам и чёткие линии границ смен.
const buildMarkLines = (axisMin, axisMax) => {
  // Дата отчёта — сутки завода, в которые начинается период
  const dateStr = dayjs(props.periodStart).tz(props.timeZone).format('YYYY-MM-DD')

  // Собираем отметки оси всех границ смен (start + end)
  const shiftBoundaryMap = new Map() // отметка оси -> label
  props.shifts.forEach(s => {
    const start = dayjs.tz(`${dateStr} ${s.startTime}`, s.timeZoneId || props.timeZone).valueOf()
    const startTs = toAxis(start)
    const endTs   = toAxis(start + s.durationMinutes * 60 * 1000)
    // Метку ставим только для начала смены
    shiftBoundaryMap.set(startTs, `Смена ${s.number ?? ''} ${s.startTime}`.trim())
    if (!shiftBoundaryMap.has(endTs)) {
      shiftBoundaryMap.set(endTs, '')
    }
  })

  const markLines = []

  // Часовая сетка — с первой целой отметки >= axisMin; на границе смены её линия вместо серой
  for (let ts = Math.ceil(axisMin / HOUR) * HOUR; ts <= axisMax; ts += HOUR) {
    if (shiftBoundaryMap.has(ts)) continue
    markLines.push({
      name: '',
      xAxis: ts,
      lineStyle: { color: '#d1d5db', type: 'solid', width: 0.8 },
      label: { show: false }
    })
  }

  // Границы смен — отдельно от сетки: смена может начинаться не в целый час
  shiftBoundaryMap.forEach((label, ts) => {
    if (ts < axisMin || ts > axisMax) return
    markLines.push({
      name: label,
      xAxis: ts,
      lineStyle: { color: '#374151', type: 'dashed', width: 1.5 },
      label: label
        ? { show: true, position: 'insideStartTop', formatter: label, color: '#374151', fontSize: 11 }
        : { show: false }
    })
  })

  return markLines
}

// Линия «Сейчас»: идущий период сервер обрывает на текущем моменте, одинаково для всех ТПА. Берём этот
// момент из хронологии, а не из часов ПК: линия совпадает с концом полос, даже если отчёт давно открыт.
const buildNowLine = (seriesData, axisMax) => {
  if (!seriesData.length) return null
  const now = seriesData.reduce((max, [, , end]) => Math.max(max, end), -Infinity)
  if (toAxis(now) >= axisMax) return null

  const label = `Сейчас ${dayjs(now).tz(props.timeZone).format('HH:mm')}`
  return {
    name: label,
    xAxis: toAxis(now),
    lineStyle: { color: '#7c3aed', type: 'solid', width: 2 },
    // Цвет — как у «сейчас» в план-графике. Над диаграммой: подписи смен стоят внизу, у оси
    label: { show: true, position: 'end', formatter: label, color: '#7c3aed', fontSize: 11 }
  }
}

const initChart = () => {
  if (!chartRef.value || !props.data.length) return

  chart?.dispose()
  chart = echarts.init(chartRef.value)

  // Клик по сегменту — показать его эпизод в таблице статусов (вкладка отчёта).
  chart.on('click', (params) => {
    if (params.seriesType !== 'custom') return
    const [, start, end, , immId] = params.value
    emit('segment-click', { immId, start, end })
  })

  const immNames = props.data.map(i => i.immName)

  const seriesData = []
  props.data.forEach((imm) => {
    (imm.timeline ?? []).forEach(t => {
      seriesData.push([
        imm.immName,
        dayjs(t.start).valueOf(),
        dayjs(t.end).valueOf(),
        t.type,
        imm.immId,
        t.reasonName ?? null
      ])
    })
  })

  const { min: axisMin, max: axisMax } = computeAxisBounds()
  const markLines = buildMarkLines(axisMin, axisMax)
  const nowLine = buildNowLine(seriesData, axisMax)
  if (nowLine) markLines.push(nowLine)

  const option = {
    useUTC: true, // ось уже в «стенных часах» завода, см. toAxis
    tooltip: {
      formatter: (params) => {
        const [name, start, end, type, , reasonName] = params.value
        // Причину вводят в справочнике, а подсказка — HTML.
        const reason = type === 'Downtime' ? `: ${escapeHtml(reasonName || NO_REASON_LABEL)}` : ''
        const totalSec = Math.round((end - start) / 1000)
        const h = Math.floor(totalSec / 3600)
        const m = Math.floor((totalSec % 3600) / 60)
        const s = totalSec % 60
        const duration = [h && `${h} ч.`, m && `${m} мин.`, (!h && !m) || s ? `${s} сек.` : ''].filter(Boolean).join(' ')
        return `${name}<br/>${statusMeta(type).label}${reason}<br/>${formatTime(start)} — ${formatTime(end)} (${duration})<br/><span style="color:#9ca3af">Клик — показать в таблице</span>`
      }
    },
    grid: {
      left: '3%',
      right: '4%',
      bottom: 48, // место под ползунок масштаба
      top: '5%',
      containLabel: true
    },
    // Масштаб по времени: ползунок под осью + колесо мыши/перетаскивание по диаграмме.
    // filterMode 'none' — сегмент, частично попавший в окно, не пропадает (его обрезает renderItem).
    dataZoom: [
      {
        type: 'slider', xAxisIndex: 0, filterMode: 'none', minValueSpan: 60 * 1000,
        bottom: 8, height: 20, labelFormatter: (value) => formatTime(fromAxis(value))
      },
      { type: 'inside', xAxisIndex: 0, filterMode: 'none', minValueSpan: 60 * 1000 }
    ],
    xAxis: {
      type: 'time',
      min: axisMin,
      max: axisMax,
      axisLabel: {
        // Подпись по уровню деления: при сильном приближении — до секунд, полночь — время, не дата.
        formatter: {
          year: '{HH}:{mm}', month: '{HH}:{mm}', day: '{HH}:{mm}',
          hour: '{HH}:{mm}', minute: '{HH}:{mm}', second: '{HH}:{mm}:{ss}', millisecond: '{HH}:{mm}:{ss}'
        }
      },
      splitLine: { show: false }
    },
    yAxis: {
      type: 'category',
      data: immNames
    },
    series: [
      {
        type: 'custom',
        renderItem: (params, api) => {
          const categoryIndex = api.value(0)
          const start = api.coord([toAxis(api.value(1)), categoryIndex])
          const end   = api.coord([toAxis(api.value(2)), categoryIndex])
          const height = api.size([0, 1])[1] * 0.6
          const type = api.value(3)

          // custom-серия сама не обрезается по сетке: сегмент, вышедший за границы оси,
          // рисовался бы поверх осей — клипуем прямоугольник вручную.
          const shape = echarts.graphic.clipRectByRect(
            {
              x: start[0],
              y: start[1] - height / 2,
              width: Math.max(end[0] - start[0], 1),
              height
            },
            {
              x: params.coordSys.x,
              y: params.coordSys.y,
              width: params.coordSys.width,
              height: params.coordSys.height
            }
          )
          if (!shape) return null

          return {
            type: 'rect',
            cursor: 'pointer',
            shape,
            style: api.style({
              fill: statusMeta(type).hex
            })
          }
        },
        encode: { x: [1, 2], y: 0 },
        data: seriesData,
        markLine: markLines.length ? {
          silent: true,
          symbol: ['none', 'none'],
          data: markLines
        } : undefined
      }
    ]
  }

  chart.setOption(option)
}

// Одна и та же функция для add/removeEventListener — иначе обработчик не снимается.
const onResize = () => chart?.resize()

// Сброс масштаба к полному периоду (кнопка «Сбросить масштаб» в отчёте).
const resetZoom = () => chart?.dispatchAction({ type: 'dataZoom', start: 0, end: 100 })

defineExpose({ resetZoom, resize: onResize })

onMounted(() => {
  initChart()
  window.addEventListener('resize', onResize)
})

onUnmounted(() => {
  chart?.dispose()
  window.removeEventListener('resize', onResize)
})

// Смены и пояс могут загрузиться позже отчёта
watch(() => [props.data, props.shifts, props.timeZone, props.periodStart, props.periodEnd, props.shiftSelected], () => {
  initChart()
}, { deep: true })
</script>
