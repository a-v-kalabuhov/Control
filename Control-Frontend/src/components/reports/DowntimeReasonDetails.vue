<template>
  <div>
    <h3 class="text-lg font-semibold mb-2">
      {{ reasonLabel(reason) }} — {{ formatHours(details.seconds) }} · {{ formatDowntimeCount(details.eventCount) }}
    </h3>

    <!-- Причину могли указать, пока отчёт был открыт -->
    <p v-if="details.imms.length === 0" class="text-gray-500">
      Простоев с этой причиной больше нет. Нажмите «Сформировать», чтобы обновить отчёт
    </p>

    <div v-for="imm in details.imms" :key="imm.immId" class="mb-3">
      <div class="flex items-center gap-4">
        <button
          type="button"
          class="font-medium text-left"
          data-test="imm-toggle"
          :aria-expanded="!collapsed.has(imm.immId)"
          @click="toggle(imm.immId)"
        >
          {{ collapsed.has(imm.immId) ? '▶' : '▼' }}
          {{ imm.immName }}{{ imm.isActive ? '' : ' (архив)' }} — {{ formatHours(imm.seconds) }} · {{ formatDowntimeCount(imm.eventCount) }}
        </button>
        <router-link v-if="details.reasonId === null" :to="journalLink(imm.immId)" class="text-sm text-blue-600 hover:underline">
          Открыть в журнале
        </router-link>
      </div>

      <!-- Обычная таблица: в группе бывают тысячи строк, el-table на них медленный -->
      <table v-if="!collapsed.has(imm.immId)" class="page-sticky-head w-full text-sm mt-1">
        <thead>
          <tr class="text-left text-gray-500 border-b">
            <th class="py-1 pr-4 font-medium w-32">Начало</th>
            <th class="py-1 pr-4 font-medium w-32">Конец</th>
            <th
              class="py-1 pr-4 font-medium w-32 cursor-help"
              :title="periodPartHint"
            >В периоде</th>
            <th class="py-1 font-medium">Литейщики</th>
          </tr>
        </thead>
        <tbody>
          <tr
            v-for="e in imm.events"
            :key="e.id"
            class="border-b border-gray-100 cursor-pointer hover:bg-blue-50 focus:bg-blue-50"
            role="link"
            tabindex="0"
            title="Открыть в журнале простоев"
            data-test="downtime-row"
            @click="openJournal(imm.immId, e)"
            @keydown.enter="openJournal(imm.immId, e)"
          >
            <td class="py-1 pr-4 tabular-nums">{{ formatTime(e.startTime) }}</td>
            <td class="py-1 pr-4 tabular-nums">{{ e.endTime ? formatTime(e.endTime) : 'Идёт' }}</td>
            <td class="py-1 pr-4 tabular-nums">{{ formatPeriodPart(e.seconds) }}</td>
            <td class="py-1">{{ e.operators.join(', ') || 'Не назначен' }}</td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>
</template>

<script setup>
import { ref, computed, watch } from 'vue'
import { useRouter } from 'vue-router'
import dayjs from 'dayjs'
import { journalEventLink } from '@/utils/journalLink'
import { formatHours, formatPeriodPart, formatDowntimeCount, reasonLabel } from '@/utils/downtimeReport'

const props = defineProps({
  // строка сводки: отсюда только название причины, числа берутся из details
  reason: { type: Object, required: true },
  // ответ API деталей причины
  details: { type: Object, required: true },
  // { dateFrom, dateTo } сформированного отчёта
  period: { type: Object, required: true },
  // отчёт отобран по литейщикам: время — только их
  byOperator: { type: Boolean, default: false }
})

const router = useRouter()
const openJournal = (immId, event) => router.push(journalEventLink(immId, event))

const periodPartHint = computed(() =>
  'Часть простоя внутри периода. Время, занятое другой записью журнала, не повторяется' +
  (props.byOperator ? '. Засчитано только время выбранных литейщиков' : ''))

// Все ТПА раскрыты, пока их не свернули
const collapsed = ref(new Set())
watch(() => props.details, () => collapsed.value.clear())

const toggle = (immId) => {
  if (!collapsed.value.delete(immId)) collapsed.value.add(immId)
}

const formatTime = (value) => dayjs(value).format('DD.MM HH:mm')

const journalLink = (immId) => ({
  path: '/downtimes',
  query: { dateFrom: props.period.dateFrom, dateTo: props.period.dateTo, immId, withoutReason: 'true' }
})
</script>
