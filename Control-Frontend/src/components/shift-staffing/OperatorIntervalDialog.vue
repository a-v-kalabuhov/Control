<template>
  <el-dialog
    v-if="modelValue"
    v-model="visible"
    :title="title"
    width="min(480px, calc(100vw - 32px))"
    :teleported="false"
    :close-on-click-modal="false"
    destroy-on-close
  >
    <div v-if="assignment" class="mb-3 text-sm text-gray-600">
      {{ assignment.operatorName }}
    </div>
    <el-form label-position="top" @submit.prevent="submit">
      <el-form-item v-if="mode === 'create'" label="Литейщик">
        <el-select
          v-model="selectedOperatorId"
          data-test="operator-select"
          class="w-full"
          filterable
          placeholder="Выберите литейщика"
          :loading="operatorsLoading"
          :disabled="controlsDisabled || operatorsLoading"
        >
          <el-option
            v-for="operator in operators"
            :key="operator.id"
            :value="operator.id"
            :label="operatorLabel(operator)"
          />
        </el-select>
      </el-form-item>

      <el-form-item v-if="mode !== 'finish'" label="Начало работы">
        <input
          v-model="assignedAt"
          data-test="assigned-at"
          type="datetime-local"
          step="1"
          class="w-full rounded border border-gray-300 px-3 py-2"
          :disabled="controlsDisabled"
          @input="assignedAtDirty = true"
        >
      </el-form-item>

      <el-form-item label="Окончание работы">
        <input
          v-model="unassignedAt"
          data-test="unassigned-at"
          type="datetime-local"
          step="1"
          class="w-full rounded border border-gray-300 px-3 py-2"
          :disabled="controlsDisabled"
          @input="unassignedAtDirty = true"
        >
        <p v-if="endHint" class="mt-1 text-xs text-gray-500">
          {{ endHint }}
        </p>
      </el-form-item>
    </el-form>

    <template #footer>
      <el-button :disabled="store.saving" @click="visible = false">Отмена</el-button>
      <el-button
        type="primary"
        data-test="submit-interval"
        :disabled="!canSubmit"
        :loading="store.saving"
        @click="submit"
      >
        {{ submitLabel }}
      </el-button>
    </template>
  </el-dialog>
</template>

<script setup>
import { computed, ref, watch } from 'vue'
import dayjs from 'dayjs'
import { useShiftStaffingStore } from '@/stores/shiftStaffing'

defineOptions({ name: 'OperatorIntervalDialog' })

const props = defineProps({
  modelValue: { type: Boolean, default: false },
  mode: {
    type: String,
    default: 'create',
    validator: value => ['create', 'finish', 'edit'].includes(value)
  },
  itemId: { type: String, required: true },
  immId: { type: String, default: null },
  assignment: { type: Object, default: null },
  initialInterval: { type: Object, default: null },
  operators: { type: Array, default: () => [] },
  operatorsLoading: { type: Boolean, default: false },
  canEdit: { type: Boolean, default: true }
})

const emit = defineEmits(['update:modelValue', 'saved', 'reload'])
const store = useShiftStaffingStore()
const selectedOperatorId = ref(null)
const assignedAt = ref('')
const unassignedAt = ref('')
const originalAssignedAt = ref(null)
const originalUnassignedAt = ref(null)
const assignedAtDirty = ref(false)
const unassignedAtDirty = ref(false)

const visible = computed({
  get: () => props.modelValue,
  set: value => emit('update:modelValue', value)
})
const controlsDisabled = computed(() => !props.canEdit || store.saving)
const title = computed(() => ({
  create: 'Назначить литейщика',
  finish: 'Завершить работу',
  edit: 'Изменить время работы'
}[props.mode]))
const submitLabel = computed(() => ({
  create: 'Назначить', finish: 'Завершить', edit: 'Сохранить'
}[props.mode]))
const endHint = computed(() => {
  if (props.mode === 'finish') return ''
  if (props.mode === 'create') return 'Если пусто — до конца смены'
  return 'Если пусто, интервал продолжается до окончания смены'
})
const canSubmit = computed(() => {
  if (controlsDisabled.value || props.operatorsLoading || !props.modelValue) return false
  if (props.mode === 'create') return !!selectedOperatorId.value && !!assignedAt.value
  if (props.mode === 'finish') return !!unassignedAt.value
  return !!assignedAt.value
})

watch(() => [
  props.modelValue,
  props.mode,
  props.itemId,
  props.immId,
  props.assignment?.id,
  props.initialInterval?.assignedAt,
  props.initialInterval?.unassignedAt
], resetForm, { immediate: true })

function resetForm() {
  selectedOperatorId.value = props.mode === 'create' ? null : props.assignment?.operatorId ?? null
  const start = props.mode === 'create'
    ? props.initialInterval?.assignedAt
    : props.assignment?.assignedAt
  const end = props.mode === 'edit'
    ? props.assignment?.unassignedAt
    : props.initialInterval?.unassignedAt
  originalAssignedAt.value = start ?? null
  originalUnassignedAt.value = end ?? null
  assignedAtDirty.value = false
  unassignedAtDirty.value = false
  assignedAt.value = toInput(start)
  unassignedAt.value = toInput(end)
}

function toInput(value) {
  return value ? dayjs(value).format('YYYY-MM-DDTHH:mm:ss') : ''
}

function toUtc(value, original, dirty) {
  if (!value) return null
  // datetime-local показывает секунды, но не должен обнулять fractional seconds
  // у неизменённой серверной границы. После input используется видимое значение.
  if (!dirty && original) return original
  return dayjs(value).toISOString()
}

function operatorLabel(operator) {
  return operator.employeeId ? `${operator.fullName} (${operator.employeeId})` : operator.fullName
}

async function submit() {
  if (!canSubmit.value) return
  let result
  if (props.mode === 'create') {
    result = await store.assignOperator(props.itemId, {
      immId: props.immId,
      operatorId: selectedOperatorId.value,
      assignedAt: toUtc(assignedAt.value, originalAssignedAt.value, assignedAtDirty.value),
      unassignedAt: toUtc(unassignedAt.value, originalUnassignedAt.value, unassignedAtDirty.value)
    })
  } else if (props.mode === 'finish') {
    result = await store.finishOperatorWork(props.assignment.id, {
      finishedAt: toUtc(unassignedAt.value, originalUnassignedAt.value, unassignedAtDirty.value)
    })
  } else {
    result = await store.updateOperatorInterval(props.assignment.id, {
      assignedAt: toUtc(assignedAt.value, originalAssignedAt.value, assignedAtDirty.value),
      unassignedAt: toUtc(unassignedAt.value, originalUnassignedAt.value, unassignedAtDirty.value)
    })
  }

  if (result.pending || result.stale) return
  emit('reload')
  if (result.success) {
    emit('saved', result.data)
    visible.value = false
  } else if (props.mode !== 'create' &&
    ([404, 409].includes(result.status) || (props.mode === 'finish' && !isStillOpen()))) {
    // Старые границы нельзя повторно отправить: item уже перезагружен,
    // а следующее открытие получит свежий assignment.
    visible.value = false
  }
}

function isStillOpen() {
  const current = store.currentItem?.imms
    ?.flatMap(imm => imm.assignments)
    .find(item => item.id === props.assignment.id)
  return !!current && !current.unassignedAt
}
</script>
