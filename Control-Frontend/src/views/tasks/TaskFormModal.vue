<template>
  <el-dialog
    v-model="visible"
    :title="editingTask ? 'Редактирование задания' : 'Новое задание'"
    width="960px"
    :close-on-click-modal="false"
    @closed="onClosed"
  >
    <el-form 
      ref="formRef"
      :model="form" 
      :rules="rules" 
      label-width="140px"
      label-position="left"
    >
      <!-- Две колонки: поля попарно по смыслу, чтобы окно помещалось по высоте (FullHD) -->
      <div class="grid grid-cols-2 gap-x-6 items-start">
        <el-form-item label="Заказ">
          <el-select
            v-model="form.orderId"
            placeholder="Выберите заказ"
            class="w-full"
            filterable
            :clearable="!editingTask && !lockedOrder"
            :no-data-text="orderNoDataText"
            :disabled="isRestricted || !!lockedOrder"
            @focus="loadOrderOptions"
          >
            <el-option
              v-for="order in orderOptions"
              :key="order.id"
              :label="`${order.number}${order.productFullArticle ? ' (' + order.productFullArticle + ')' : ''}`"
              :value="order.id"
            />
          </el-select>
          <div class="text-xs text-gray-500 mt-1 min-h-4" data-test="order-plan-hint">{{ orderPlanHint }}</div>
        </el-form-item>
        <el-form-item label="Изделие" prop="productId">
          <el-select
            v-model="form.productId"
            placeholder="Выберите изделие"
            class="w-full"
            filterable
            :disabled="isProductLocked"
            @focus="loadProductTypes"
          >
            <el-option
              v-for="product in productOptions"
              :key="product.id"
              :label="[product.fullArticle, product.name].filter(Boolean).join(' — ')"
              :value="product.id"
              :disabled="!product.isActive"
            />
          </el-select>
        </el-form-item>
        <el-form-item v-if="selectedProductRecipe.length" label="Рецепт изделия" class="col-span-2">
          <div class="flex items-start gap-2">
            <span class="text-sm">{{ recipeText }}</span>
            <el-tooltip v-if="!recipeSumOk" :content="recipeSumHintText">
              <el-tag type="danger" size="small">≠ 100 %</el-tag>
            </el-tooltip>
          </div>
        </el-form-item>
        <el-form-item label="Пресс-форма" prop="moldId">
          <el-select
            v-model="form.moldId"
            placeholder="Выберите пресс-форму"
            class="w-full"
            @focus="loadMolds"
            :disabled="editingTask || !form.productId"
            :clearable="!editingTask"
            :no-data-text="moldNoDataText"
            filterable
          >
            <el-option
              v-for="mold in availableMolds"
              :key="mold.id"
              :label="`${mold.name} (${mold.cavities} гнёзд)`"
              :value="mold.id"
              :disabled="!mold.isActive"
            >
              <div class="flex justify-between items-center">
                <span>{{ mold.name }}</span>
                <el-tag size="small" type="info">{{ mold.cavities }} гнёзд</el-tag>
              </div>
            </el-option>
          </el-select>
        </el-form-item>
        <el-form-item label="План (шт.)" prop="planQuantity">
          <el-input-number
            v-model="form.planQuantity"
            data-test="plan-quantity"
            :min="form.orderId ? 0 : 1"
            :max="1000000"
            :disabled="isRestricted"
            class="w-full"
            controls-position="right"
          />
        </el-form-item>
        <el-form-item label="Плановая дата" prop="plannedDate">
          <el-date-picker
            v-model="form.plannedDate"
            type="date"
            placeholder="Выберите дату"
            format="DD.MM.YYYY"
            value-format="YYYY-MM-DD"
            :disabled-date="isPastDate"
            :disabled="isBufferOnlyEdit || isWeightOnlyEdit"
            class="w-full"
          />
        </el-form-item>
        <el-form-item label="Начало наладки" prop="plannedSetupStartTime">
          <el-time-picker
            v-model="form.plannedSetupStartTime"
            placeholder="Не задано"
            format="HH:mm"
            value-format="HH:mm:ss"
            clearable
            :disabled="isBufferOnlyEdit || isWeightOnlyEdit"
            class="w-full"
          />
          <div class="text-xs text-gray-500 mt-1">Пусто - наладка с начала смены</div>
        </el-form-item>
        <el-form-item label="ТПА" prop="immId">
          <el-select
            v-model="form.immId"
            placeholder="Выберите ТПА"
            class="w-full"
            @focus="loadImms"
            :disabled="editingTask || !form.moldId"
            :clearable="!editingTask"
          >
            <el-option
              v-for="imm in immOptions"
              :key="imm.id"
              :label="immLabel(imm)"
              :value="imm.id"
              :disabled="!imm.isActive"
            />
          </el-select>
        </el-form-item>
        <el-form-item label="Наладчик" prop="personnelId">
          <el-select
            v-model="form.personnelId"
            placeholder="Не назначен"
            :clearable="!isLimitedEdit"
            class="w-full"
            @focus="loadPersonnel"
            :disabled="isBufferOnlyEdit || isWeightOnlyEdit"
            filterable
          >
            <el-option
              v-for="person in personnelOptions"
              :key="person.id"
              :label="person.fullName"
              :value="person.id"
              :disabled="person.notInList"
            >
              <div class="flex justify-between items-center">
                <span>{{ person.fullName }}</span>
                <el-tag size="small">{{ person.qualification || 'Наладчик' }}</el-tag>
              </div>
            </el-option>
          </el-select>
        </el-form-item>
        <el-form-item label="Рабочий режим" prop="workMode">
          <el-select v-model="form.workMode" class="w-full" :disabled="isRestricted">
            <el-option label="Автомат" value="Auto" />
            <el-option label="Полуавтомат" value="SemiAuto" />
          </el-select>
        </el-form-item>
        <el-form-item label="Гнёзда" prop="cavities">
          <el-input-number
            v-model="form.cavities"
            data-test="task-cavities"
            :min="1"
            :max="cavitiesInputMax"
            :precision="0"
            @update:model-value="cavitiesCustomized = true"
            class="w-full"
            controls-position="right"
          />
        </el-form-item>
        <el-form-item label="Вес детали, г" prop="partWeightGrams">
          <el-input-number
            v-model="form.partWeightGrams"
            data-test="part-weight"
            :min="0" :precision="2" :step="0.1" :value-on-clear="0"
            @update:model-value="partWeightCustomized = true"
            class="w-full"
            controls-position="right"
          />
        </el-form-item>
        <el-form-item label="Вес литника, г" prop="runnerWeightGrams">
          <el-input-number
            v-model="form.runnerWeightGrams"
            data-test="runner-weight"
            :min="0" :precision="2" :step="0.1" :value-on-clear="0"
            @update:model-value="runnerWeightCustomized = true"
            class="w-full"
            controls-position="right"
          />
          <div v-if="runnerWeightHint" class="text-xs text-amber-600" data-test="runner-weight-hint">
            {{ runnerWeightHint }}
          </div>
        </el-form-item>
        <el-form-item label="Тарная единица, шт." prop="packagingUnit">
          <el-input-number
            v-model="form.packagingUnit"
            data-test="packaging-unit"
            :min="1" :max="1000000" :precision="0"
            @update:model-value="packagingUnitCustomized = true"
            class="w-full"
            controls-position="right"
          />
        </el-form-item>
        <el-form-item label="Полный цикл, с" prop="plannedFullCycleSeconds" :required="isFullCycleRequired">
          <el-input-number
            v-model="form.plannedFullCycleSeconds"
            :min="1"
            :max="86400"
            :disabled="isRestricted"
            class="w-full"
            controls-position="right"
          />
        </el-form-item>
        <el-form-item label="Цикл литья, с" prop="plannedInjectionCycleSeconds">
          <el-input-number
            v-model="form.plannedInjectionCycleSeconds"
            @update:model-value="injectionCycleCustomized = true"
            :min="1"
            :max="86400"
            :disabled="isRestricted"
            class="w-full"
            controls-position="right"
          />
        </el-form-item>
        <el-form-item label="Норматив наладки, мин" prop="plannedSetupMinutes">
          <el-input-number
            v-model="form.plannedSetupMinutes"
            data-test="setup-minutes" :value-on-clear="0"
            :min="0" :max="1440" :step="5"
            :disabled="isBufferOnlyEdit || isWeightOnlyEdit"
            class="w-full"
            controls-position="right"
          />
        </el-form-item>
        <el-form-item label="Буфер выпуска">
          <div class="flex items-center gap-2 w-full">
            <el-form-item prop="releaseBufferFixedMinutes" label-width="0" class="buffer-part">
              <el-input-number
                v-model="form.releaseBufferFixedMinutes"
                data-test="buffer-fixed-minutes" :value-on-clear="0"
                :min="0" :max="1440" :step="5" :disabled="isWeightOnlyEdit"
                class="!w-24"
                controls-position="right"
              />
            </el-form-item>
            <span class="text-gray-500">мин +</span>
            <el-form-item prop="releaseBufferPercent" label-width="0" class="buffer-part">
              <el-input-number
                v-model="form.releaseBufferPercent"
                data-test="buffer-percent" :value-on-clear="0"
                :min="0" :max="100" :disabled="isWeightOnlyEdit"
                class="!w-24"
                controls-position="right"
              />
            </el-form-item>
            <span class="text-gray-500">%</span>
          </div>
        </el-form-item>
        <div class="col-span-2 -mt-3 text-xs text-gray-500" data-test="plan-preview">{{ planPreview }}</div>
        <el-form-item label="Примечание" class="col-span-2">
          <el-input
            v-model="form.note"
            type="textarea"
            :rows="2"
            :disabled="isRestricted"
            placeholder="Дополнительная информация"
          />
        </el-form-item>
      </div>

      <!-- Параметры выбранной ПФ и изделия (справочно) -->
      <el-alert
        v-if="selectedMoldInfo"
        title="Информация о пресс-форме и изделии"
        type="info"
        :closable="false"
        class="mt-4"
      >
        <div class="grid grid-cols-2 gap-2 text-sm">
          <div><span class="text-gray-500">Гнёздность:</span> {{ selectedMoldInfo.cavities }}</div>
          <div><span class="text-gray-500">Вес литника:</span> {{ selectedProduct?.runnerWeightGrams ?? '—' }} г</div>
          <div><span class="text-gray-500">Ресурс:</span> {{ selectedMoldInfo.remainingResource }} / {{ selectedMoldInfo.maxResourceCycles }}</div>
        </div>
      </el-alert>
    </el-form>

    <template #footer>
      <el-button @click="visible = false">Отмена</el-button>
      <el-button type="primary" @click="handleSubmit" :loading="loading">
        Сохранить
      </el-button>
    </template>
  </el-dialog>
</template>

<script setup>
import { ref, reactive, computed, watch, nextTick } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { immApi } from '@/api/imm'
import { moldsApi } from '@/api/molds'
import { personnelApi } from '@/api/personnel'
import { tasksApi } from '@/api/tasks'
import { ordersApi } from '@/api/orders'
import { productTypesApi } from '@/api/productTypes'
import { activeProducts } from '@/utils/productLabel'
import { apiErrorMessage } from '@/utils/apiError'
import { usePlanConflictsStore } from '@/stores/planConflicts'
import { settingsApi } from '@/api/settings'
import { isMoldCompatibleWithImm } from '@/utils/moldCompatibility'
import { calcTaskPlan, formatDuration } from '@/utils/taskPlan'
import { formatRecipe, isRecipeSumOk, recipeSumHint, plasticSum, formatPercent } from '@/utils/recipe'

const props = defineProps({
  modelValue: {
    type: Boolean,
    default: false
  },
  task: {
    type: Object,
    default: null
  },
  // Заказ, из карточки которого открыли форму. Задан — заказ менять нельзя,
  // а изделие подставлено из заказа, список ПФ ограничен его типом изделия (см. спеку 2026-07-27, PZP-19).
  // Взаимоисключим с task: lockedOrder — только для создания нового задания,
  // при редактировании существующего (task задан) заказ через этот проп не подставляется.
  lockedOrder: {
    type: Object,
    default: null
  }
})

const emit = defineEmits(['update:modelValue', 'success'])

const visible = computed({
  get: () => props.modelValue,
  set: (value) => emit('update:modelValue', value)
})

const formRef = ref(null)
const loading = ref(false)
const editingTask = ref(null)
const imms = ref([])
const molds = ref([])
const productTypes = ref([])
const editingProductType = ref(null)
const personnel = ref([])
const orderOptions = ref([])
const initialOrderId = ref(null)
const orderRemainingQuantity = ref(null)
const orderedQuantity = ref(null)

function getDefaultPlannedDate() {
  const tomorrow = new Date()
  tomorrow.setDate(tomorrow.getDate() + 1)
  const pad = (value) => String(value).padStart(2, '0')
  return `${tomorrow.getFullYear()}-${pad(tomorrow.getMonth() + 1)}-${pad(tomorrow.getDate())}`
}

const form = reactive({
  immId: '',
  moldId: '',
  productId: null,
  personnelId: null,
  planQuantity: 1000,
  cavities: null,
  partWeightGrams: 0,
  runnerWeightGrams: 0,
  packagingUnit: null,
  plannedDate: getDefaultPlannedDate(),
  plannedSetupStartTime: null,
  note: '',
  orderId: null,
  workMode: 'Auto',
  plannedFullCycleSeconds: null,
  plannedInjectionCycleSeconds: null,
  plannedSetupMinutes: 0,
  releaseBufferFixedMinutes: 0,
  releaseBufferPercent: 0
})

const orderPlanHint = computed(() => {
  if (!form.orderId || orderRemainingQuantity.value === null || orderedQuantity.value === null) return ''
  return `Нужно выпустить ${orderRemainingQuantity.value} из ${orderedQuantity.value} шт.`
})

// Признаки ручного ввода отдельно от значения: 0 — валидный вес, null — валидный цикл или тарная единица.
const partWeightCustomized = ref(false)
const runnerWeightCustomized = ref(false)
const cavitiesCustomized = ref(false)
const injectionCycleCustomized = ref(false)
const packagingUnitCustomized = ref(false)

const rules = {
  plannedDate: [{ required: true, message: 'Укажите плановую дату', trigger: 'change' }],
  immId: [{ required: true, message: 'Выберите ТПА', trigger: 'change' }],
  moldId: [{ required: true, message: 'Выберите пресс-форму', trigger: 'change' }],
  productId: [{ required: true, message: 'Выберите изделие', trigger: 'change' }],
  planQuantity: [
    { required: true, message: 'Введите план', trigger: 'blur' },
    { type: 'number', min: 1, message: 'План должен быть больше 0', trigger: 'blur' }
  ],
  cavities: [{
    validator: (rule, value, callback) => {
      if (value === null || value === undefined) return callback(new Error('Укажите количество гнёзд'))
      if (!Number.isInteger(value) || value < 1) return callback(new Error('Гнёзда — целое число больше 0'))
      if (moldCavitiesMax.value && value > moldCavitiesMax.value) {
        return callback(new Error(`Не больше ${moldCavitiesMax.value} гнёзд по пресс-форме`))
      }
      callback()
    },
    trigger: 'blur'
  }],
  partWeightGrams: [
    { required: true, message: 'Укажите вес детали', trigger: 'blur' },
    { type: 'number', min: 0, message: 'Вес не может быть отрицательным', trigger: 'blur' }
  ],
  runnerWeightGrams: [
    { required: true, message: 'Укажите вес литника', trigger: 'blur' },
    { type: 'number', min: 0, message: 'Вес не может быть отрицательным', trigger: 'blur' }
  ],
  plannedFullCycleSeconds: [
    {
      // При создании эталон обязателен. При редактировании — как на бэкенде
      // (UpdateTask_LegacyTaskWithoutFullCycle_SavesWithoutRequiringCycle):
      // legacy-задания без эталона (null) сохраняются и дальше без него;
      // обязателен он только если в задании уже есть непустое значение.
      validator: (rule, value, callback) => {
        const required = !editingTask.value || (editingTask.value.plannedFullCycleSeconds ?? null) !== null
        if (value === null || value === undefined) {
          return required ? callback(new Error('Введите эталон полного цикла')) : callback()
        }
        if (value < 1) return callback(new Error('Эталон должен быть больше 0'))
        callback()
      },
      trigger: 'blur'
    }
  ],
  plannedInjectionCycleSeconds: [
    {
      validator: (rule, value, callback) => {
        if (value === null || value === undefined) return callback()
        if (value < 1) return callback(new Error('Эталон должен быть больше 0'))
        if (form.plannedFullCycleSeconds && value > form.plannedFullCycleSeconds)
          return callback(new Error('Цикл литья не может превышать полный цикл'))
        callback()
      },
      trigger: 'blur'
    }
  ]
}

// То же условие, что и в validator'е rules.plannedFullCycleSeconds, вынесено
// сюда для визуальной звёздочки обязательности на el-form-item.
const isFullCycleRequired = computed(() => {
  return !editingTask.value || (editingTask.value.plannedFullCycleSeconds ?? null) !== null
})

// PZP-13/14: в «Выдано» правятся плановое начало, наладчик, норматив наладки и буфер
const isLimitedEdit = computed(() => editingTask.value?.status === 'Issued')
// PZP-14: после начала наладки и до завершения выпуска правится только буфер выпуска
const isBufferOnlyEdit = computed(() => ['Setup', 'InProgress'].includes(editingTask.value?.status))
// PZP-24/29: после завершения менеджер может исправить вес детали и тарную единицу
const isWeightOnlyEdit = computed(() => ['Completed', 'Closed'].includes(editingTask.value?.status))
// Поля, закрытые во всех ограниченных режимах редактирования
const isRestricted = computed(() => isLimitedEdit.value || isBufferOnlyEdit.value || isWeightOnlyEdit.value)

const selectedMoldInfo = computed(() => {
  if (!form.moldId) return null
  return molds.value.find(m => m.id === form.moldId)
})

// PZP-14/PZP-36: живой предпросмотр плана по рабочей гнёздовости задания
const planPreview = computed(() => {
  const plan = calcTaskPlan({
    planQuantity: form.planQuantity,
    cavities: form.cavities,
    fullCycleSeconds: form.plannedFullCycleSeconds,
    setupMinutes: form.plannedSetupMinutes,
    bufferFixedMinutes: form.releaseBufferFixedMinutes,
    bufferPercent: form.releaseBufferPercent
  })
  return `Выпуск ≈ ${formatDuration(plan.releaseSeconds)} · буфер ≈ ${formatDuration(plan.bufferSeconds)}`
    + ` · всего с наладкой ≈ ${formatDuration(plan.totalSeconds)}`
})

// PZP-14: новое задание получает умолчания из настроек; менеджер может их поправить
const loadPlanningDefaults = async () => {
  try {
    const { data } = await settingsApi.getPlanningDefaults()
    form.plannedSetupMinutes = data.setupMinutes
    form.releaseBufferFixedMinutes = data.releaseBufferFixedMinutes
    form.releaseBufferPercent = data.releaseBufferPercent
  } catch (error) {
    // null → в запросе создания значения не заданы, сервер применит свои умолчания
    form.plannedSetupMinutes = null
    form.releaseBufferFixedMinutes = null
    form.releaseBufferPercent = null
    ElMessage.error('Ошибка загрузки умолчаний планирования')
  }
}

const selectedOrder = computed(() =>
  orderOptions.value.find(order => order.id === form.orderId)
  || (props.lockedOrder?.id === form.orderId ? props.lockedOrder : null))

const selectedProductTypeId = computed(() => {
  const type = [...productTypes.value, editingProductType.value]
    .find(item => item?.products?.some(product => product.id === form.productId))
  return type?.id
    || selectedOrder.value?.productTypeId
    || props.lockedOrder?.productTypeId
    || selectedMoldInfo.value?.productTypeId
    || null
})

// Опция-заглушка изделия, которого нет в активном списке (архивное у задания, изделие заказа до выбора ПФ),
// — иначе el-select выведет сырой GUID. source — задание или заказ с полями productId/productFullArticle.
const withFallbackProduct = (list, source, isActive) => {
  if (!source?.productId || list.some(p => p.id === source.productId)) return list
  const matchingProduct = [...productTypes.value, editingProductType.value]
    .flatMap(type => type?.products ?? [])
    .find(p => p.id === source.productId)
  return [...list, {
    id: source.productId,
    fullArticle: source.productFullArticle || source.productId,
    name: source.productName,
    isActive,
    cavities: matchingProduct?.cavities,
    partWeightGrams: matchingProduct?.partWeightGrams,
    runnerWeightGrams: matchingProduct?.runnerWeightGrams,
    plannedInjectionCycleSeconds: matchingProduct?.plannedInjectionCycleSeconds,
    recipe: matchingProduct?.recipe
  }]
}

// При создании доступны все активные изделия; ПФ подбирается после выбора изделия.
// При редактировании список по-прежнему ограничен типом неизменной ПФ задания.
const productOptions = computed(() => {
  const list = editingTask.value
    ? activeProducts(productTypes.value.find(t => t.id === selectedProductTypeId.value))
    : productTypes.value.flatMap(type => activeProducts(type))
  // Текущее (архивное) изделие редактируемого задания показываем по артикулу из задания
  if (editingTask.value) return withFallbackProduct(list, editingTask.value, false)
  // Изделие заказа известно сразу, даже до загрузки справочника изделий
  if (props.lockedOrder) return withFallbackProduct(list, props.lockedOrder, true)
  if (selectedOrder.value) return withFallbackProduct(list, selectedOrder.value, true)
  return list
})

// Изделие диктует выбранный заказ; без заказа в новом задании его можно выбрать самостоятельно.
const isProductLocked = computed(() =>
  !!props.lockedOrder || (!editingTask.value && !!form.orderId)
  || (!!editingTask.value && (editingTask.value.status !== 'Planned' || !!editingTask.value.orderId)))

const selectedProduct = computed(() => productOptions.value.find(p => p.id === form.productId) || null)
const defaultCavities = computed(() => selectedProduct.value?.cavities ?? selectedMoldInfo.value?.cavities ?? null)
const moldCavitiesMax = computed(() => selectedMoldInfo.value?.cavities ?? null)
// Компонент не должен обрезать исходный снапшот при уменьшении справочного умолчания.
// Валидатор выше ограничивает любое переданное значение гнёздностью выбранной ПФ.
const cavitiesInputMax = computed(() =>
  Math.max(moldCavitiesMax.value ?? 0, editingTask.value?.cavities ?? 0) || Number.MAX_SAFE_INTEGER)

// PZP-36: при поздней загрузке справочников подставляем умолчание только если менеджер
// ещё не изменил значение; снапшот редактируемого задания никогда не затираем.
watch(defaultCavities, (value, previous) => {
  if (revertingProduct) return
  if (editingTask.value && form.productId === editingTask.value.productId
    && form.cavities === editingTask.value.cavities) return
  if (form.cavities !== previous) cavitiesCustomized.value = true
  if (!cavitiesCustomized.value) form.cavities = value ?? null
})

// BL-55: заглушенные гнёзда перекрывают часть канала — литник мог стать легче. Пропорционально
// не пересчитываем: центральная часть литника остаётся.
const runnerWeightHint = computed(() => {
  const own = editingTask.value && form.productId === editingTask.value.productId
  const baseCavities = own ? editingTask.value.cavities : defaultCavities.value
  const baseRunner = (own ? editingTask.value.runnerWeightGrams : selectedProduct.value?.runnerWeightGrams) ?? 0
  if (!form.cavities || !baseCavities || form.cavities === baseCavities) return ''
  return baseRunner > 0 && form.runnerWeightGrams === baseRunner ? 'Гнёзда изменены — проверьте вес литника' : ''
})

// BL-36: рецепт выбранного изделия — только для чтения в форме.
const selectedProductRecipe = computed(() => selectedProduct.value?.recipe ?? [])
const recipeText = computed(() => formatRecipe(selectedProductRecipe.value) || '—')
const recipeSumOk = computed(() => isRecipeSumOk(selectedProductRecipe.value))
const recipeSumHintText = computed(() =>
  `Сумма пластиков: ${formatPercent(plasticSum(selectedProductRecipe.value))} % (должно быть 100 %)`)

// PZP-16: при создании выбор ПФ и ТПА фильтруется по совместимости (пустой список ПФ — любой ТПА).
// При редактировании ТПА и ПФ заблокированы — фильтр не применяем, иначе ПФ «несовместимого»
// задания выпала бы из опций и селект показал бы сырой ID.
const filterByCompatibility = computed(() => !editingTask.value)

const availableMolds = computed(() => {
  const productTypeId = !editingTask.value && (form.productId || props.lockedOrder)
    ? selectedProductTypeId.value
    : null
  let list = productTypeId
    ? molds.value.filter(m => m.productTypeId === productTypeId)
    : molds.value
  if (filterByCompatibility.value && form.immId) {
    list = list.filter(m => isMoldCompatibleWithImm(m, form.immId))
  }
  return list
})

const availableImms = computed(() => {
  if (!filterByCompatibility.value || !selectedMoldInfo.value) return imms.value
  return imms.value.filter(imm => isMoldCompatibleWithImm(selectedMoldInfo.value, imm.id))
})

// Текущее значение задания, которого нет в списке (архивный ТПА/наладчик или список ещё грузится),
// показываем по названию из задания — иначе el-select выводит голый id.
const immOptions = computed(() => {
  const task = editingTask.value
  if (!task?.immId || availableImms.value.some(i => i.id === task.immId)) return availableImms.value
  return [...availableImms.value, { id: task.immId, name: task.immName || task.immId, isActive: false }]
})

const personnelOptions = computed(() => {
  const task = editingTask.value
  if (!task?.personnelId || personnel.value.some(p => p.id === task.personnelId)) return personnel.value
  return [...personnel.value, { id: task.personnelId, fullName: task.personnelName || task.personnelId, notInList: true }]
})

const immLabel = (imm) => {
  const model = [imm.manufacturer, imm.model].filter(Boolean).join(' ')
  return model ? `${imm.name} (${model})` : imm.name
}

// Пустой список ПФ — не сбой: нет форм типа изделия заказа и/или совместимых с ТПА;
// без обоих условий остаётся стандартный текст Element Plus.
const moldNoDataText = computed(() => {
  const byImm = filterByCompatibility.value && !!form.immId
  if (props.lockedOrder) {
    if (byImm) return 'Нет пресс-форм этого типа изделия, совместимых с этим ТПА'
    const article = props.lockedOrder.productFullArticle
    return `Нет активных пресс-форм для изделия ${article || 'заказа'}`
  }
  return byImm ? 'Нет пресс-форм, совместимых с этим ТПА' : undefined
})

// В редактировании заказы ограничены изделием задания; при создании список общий.
const orderNoDataText = computed(() => {
  const article = editingTask.value ? selectedProduct.value?.fullArticle : null
  return article ? `Нет активных заказов на изделие ${article}` : 'Нет активных заказов'
})

const resetForm = () => {
  Object.assign(form, {
    immId: '',
    moldId: '',
    productId: props.lockedOrder?.productId ?? null,
    personnelId: null,
    planQuantity: 1000,
    cavities: null,
    partWeightGrams: 0,
    runnerWeightGrams: 0,
    packagingUnit: null,
    plannedDate: getDefaultPlannedDate(),
    plannedSetupStartTime: null,
    note: '',
    orderId: props.lockedOrder?.id ?? null,
    workMode: 'Auto',
    plannedFullCycleSeconds: null,
    plannedInjectionCycleSeconds: null,
    plannedSetupMinutes: 0,
    releaseBufferFixedMinutes: 0,
    releaseBufferPercent: 0
  })
  orderOptions.value = props.lockedOrder ? [props.lockedOrder] : []
  orderRemainingQuantity.value = null
  orderedQuantity.value = null
  partWeightCustomized.value = false
  runnerWeightCustomized.value = false
  cavitiesCustomized.value = false
  injectionCycleCustomized.value = false
  packagingUnitCustomized.value = false
  initialOrderId.value = null
  editingProductType.value = null
}

let orderLoadGeneration = 0
const loadOrdersForProduct = async (productId) => {
  const generation = ++orderLoadGeneration
  if (!productId) {
    orderOptions.value = []
    form.orderId = null
    return
  }
  try {
    const response = await ordersApi.getList({ status: 'Active', productId })
    // Применяем только последний запрос для всё ещё выбранного изделия.
    if (generation !== orderLoadGeneration || form.productId !== productId) return
    orderOptions.value = response.data
    if (form.orderId && !orderOptions.value.some(o => o.id === form.orderId)) {
      form.orderId = null
    }
  } catch (error) {
    if (generation !== orderLoadGeneration || form.productId !== productId) return
    ElMessage.error('Ошибка загрузки заказов')
  }
}

// При создании заказ выбирается первым, поэтому загружаем все активные заказы.
// В редактировании сохраняем прежнее ограничение изделием неизменной ПФ.
async function loadOrderOptions() {
  if (props.lockedOrder) return
  if (editingTask.value) return loadOrdersForProduct(form.productId)
  const generation = ++orderLoadGeneration
  try {
    const response = await ordersApi.getList({ status: 'Active' })
    if (generation !== orderLoadGeneration || editingTask.value) return
    orderOptions.value = response.data
  } catch (error) {
    if (generation !== orderLoadGeneration || editingTask.value) return
    ElMessage.error('Ошибка загрузки заказов')
  }
}

let orderPlanGeneration = 0
async function loadRemainingPlanForOrder(orderId) {
  const generation = ++orderPlanGeneration
  const fallbackQuantity = selectedOrder.value?.quantity
  try {
    const { data: details } = await ordersApi.getById(orderId)
    if (generation !== orderPlanGeneration || form.orderId !== orderId || editingTask.value) return
    const quantity = details.quantity ?? fallbackQuantity
    if (!Number.isFinite(quantity)) return
    const completedStatuses = ['Completed', 'Closed']
    const accountedQuantity = (details.tasks ?? []).reduce((sum, task) => sum + (
      completedStatuses.includes(task.status) ? task.actualQuantity ?? 0 : task.planQuantity ?? 0
    ), 0)
    form.planQuantity = Math.max(0, quantity - accountedQuantity)
    orderRemainingQuantity.value = form.planQuantity
    orderedQuantity.value = quantity
  } catch (error) {
    if (generation !== orderPlanGeneration || form.orderId !== orderId || editingTask.value) return
    ElMessage.error('Ошибка расчёта остатка заказа')
  }
}

let moldSelectionGeneration = 0
let productAutoSelectedByMold
async function selectMoldForProduct(productId) {
  const generation = ++moldSelectionGeneration
  if (!productId) {
    form.moldId = ''
    return
  }
  await Promise.all([loadMolds(), loadProductTypes()])
  if (generation !== moldSelectionGeneration || form.productId !== productId || editingTask.value) return
  const firstActiveMold = availableMolds.value.find(mold => mold.isActive !== false)
  form.moldId = firstActiveMold?.id ?? ''
}

watch(() => form.orderId, (orderId) => {
  // Для lockedOrder расчёт запускает applyLockedOrder — watcher не должен его отменять.
  if (!props.lockedOrder) orderPlanGeneration += 1
  orderRemainingQuantity.value = null
  orderedQuantity.value = null
  if (revertingProduct || editingTask.value || props.lockedOrder || !orderId) return
  const order = selectedOrder.value
  if (!order) return
  loadRemainingPlanForOrder(orderId)
  const productChanged = form.productId !== order.productId
  form.productId = order.productId
  // Если заказ сменился на другой с тем же изделием, watcher изделия не сработает.
  if (!productChanged) selectMoldForProduct(order.productId)
})

watch(() => form.productId, (productId) => {
  if (revertingProduct) return
  if (productAutoSelectedByMold !== undefined) {
    productAutoSelectedByMold = undefined
    return
  }
  if (editingTask.value) {
    loadOrdersForProduct(productId)
    return
  }
  if (form.orderId && selectedOrder.value?.productId !== productId) form.orderId = null
  selectMoldForProduct(productId)
})

// BL-36: у задания с правленой копией рецепта смена изделия очистит правку —
// спрашиваем подтверждение (проверяет только фронт, сервер перезаписывает молча).
let revertingProduct = false
watch(() => form.productId, async (newId, oldId) => {
  if (revertingProduct) return
  if (!props.task?.recipeEdited) return
  if (!newId || !oldId || newId === oldId) return
  const previousOrderId = form.orderId
  const previousOrderOptions = [...orderOptions.value]
  try {
    await ElMessageBox.confirm(
      'Рецепт в задании был изменён. При смене изделия изменения будут очищены. Хотите выбрать новое изделие?',
      'Смена изделия',
      { confirmButtonText: 'Да', cancelButtonText: 'Нет', type: 'warning' }
    )
  } catch {
    revertingProduct = true
    form.productId = oldId
    form.cavities = props.task.cavities ?? null
    cavitiesCustomized.value = false
    form.partWeightGrams = props.task.partWeightGrams ?? 0
    form.runnerWeightGrams = props.task.runnerWeightGrams ?? 0
    form.plannedInjectionCycleSeconds = props.task.plannedInjectionCycleSeconds ?? null
    partWeightCustomized.value = false
    runnerWeightCustomized.value = false
    injectionCycleCustomized.value = false
    form.orderId = previousOrderId
    orderOptions.value = previousOrderOptions
    await nextTick()
    revertingProduct = false
    if (!props.lockedOrder) loadOrdersForProduct(oldId)
  }
})

// PZP-24/PZP-36: изделие даёт вес, цикл и умолчание гнёзд только при выборе/смене.
// При открытии редактирования значения задания — снапшоты и не перезаписываются справочником.
watch(selectedProduct, (product, previousProduct) => {
  if (revertingProduct) return
  if (!product) {
    if (!editingTask.value) {
      form.cavities = selectedMoldInfo.value?.cavities ?? null
      cavitiesCustomized.value = false
      form.partWeightGrams = 0
      form.runnerWeightGrams = 0
      form.plannedInjectionCycleSeconds = null
      partWeightCustomized.value = false
      runnerWeightCustomized.value = false
      injectionCycleCustomized.value = false
    }
    return
  }
  if (editingTask.value && product.id === editingTask.value.productId) {
    if (previousProduct && previousProduct.id !== product.id) {
      form.cavities = editingTask.value.cavities ?? null
      cavitiesCustomized.value = false
      form.partWeightGrams = editingTask.value.partWeightGrams ?? 0
      form.runnerWeightGrams = editingTask.value.runnerWeightGrams ?? 0
      form.plannedInjectionCycleSeconds = editingTask.value.plannedInjectionCycleSeconds ?? null
      partWeightCustomized.value = false
      runnerWeightCustomized.value = false
      injectionCycleCustomized.value = false
    }
    return
  }
  if (previousProduct && previousProduct.id !== product.id) {
    form.cavities = product.cavities ?? selectedMoldInfo.value?.cavities ?? null
    cavitiesCustomized.value = false
    form.partWeightGrams = product.partWeightGrams ?? 0
    form.runnerWeightGrams = product.runnerWeightGrams ?? 0
    form.plannedInjectionCycleSeconds = product.plannedInjectionCycleSeconds ?? null
    partWeightCustomized.value = false
    runnerWeightCustomized.value = false
    injectionCycleCustomized.value = false
    return
  }
  // Первый/отложенный автовыбор не затирает значения, уже введённые менеджером.
  // Сравнение ловит и прямое присвоение form.* (без DOM-события), флаги — явный ввод 0/null.
  if (form.partWeightGrams !== (previousProduct?.partWeightGrams ?? 0)) partWeightCustomized.value = true
  if (form.runnerWeightGrams !== (previousProduct?.runnerWeightGrams ?? 0)) runnerWeightCustomized.value = true
  if (form.plannedInjectionCycleSeconds !== (previousProduct?.plannedInjectionCycleSeconds ?? null)) {
    injectionCycleCustomized.value = true
  }
  if (!cavitiesCustomized.value) form.cavities = defaultCavities.value ?? null
  if (!partWeightCustomized.value) form.partWeightGrams = product.partWeightGrams ?? 0
  if (!runnerWeightCustomized.value) form.runnerWeightGrams = product.runnerWeightGrams ?? 0
  if (!injectionCycleCustomized.value) {
    form.plannedInjectionCycleSeconds = product.plannedInjectionCycleSeconds ?? null
  }
})

// Реальный выбор ПФ (вручную или автоматически) обновляет рабочие параметры задания.
// Полный цикл справочного умолчания не имеет и остаётся как задал менеджер.
watch(() => form.moldId, (moldId, previousMoldId) => {
  if (!moldId || moldId === previousMoldId || editingTask.value || revertingProduct) return
  const product = selectedProduct.value
  form.cavities = product?.cavities ?? selectedMoldInfo.value?.cavities ?? null
  form.partWeightGrams = product?.partWeightGrams ?? 0
  form.runnerWeightGrams = product?.runnerWeightGrams ?? 0
  form.packagingUnit = productTypes.value.find(type => type.id === selectedProductTypeId.value)?.packagingUnit ?? null
  form.plannedInjectionCycleSeconds = product?.plannedInjectionCycleSeconds ?? null
  cavitiesCustomized.value = false
  partWeightCustomized.value = false
  runnerWeightCustomized.value = false
  packagingUnitCustomized.value = false
  injectionCycleCustomized.value = false
})

// Автоподстановка изделия по ПФ. Типы могут загрузиться позже ПФ — следим за обоими.
watch([selectedProductTypeId, productTypes], ([typeId], [previousTypeId]) => {
  // PZP-29: при реальной смене типа умолчание обновляется, а поздняя загрузка
  // справочника не затирает значение, уже введённое менеджером.
  if (!editingTask.value) {
    if (typeId !== previousTypeId) packagingUnitCustomized.value = false
    if (!packagingUnitCustomized.value) {
      form.packagingUnit = productTypes.value.find(t => t.id === typeId)?.packagingUnit ?? null
    }
  }
  if (props.lockedOrder) {
    form.productId = props.lockedOrder.productId
    return
  }
  // При редактировании изделие задания не трогаем
  if (editingTask.value) return
  if (typeId && productTypes.value.length === 0) {
    loadProductTypes()
    return
  }
  if (!productOptions.value.some(p => p.id === form.productId) && !form.moldId) {
    form.productId = null
  }
  // Обратный, необязательный путь остаётся удобным: если ПФ выбрали первой
  // и у её типа одно активное изделие, подставляем его как раньше.
  const typeProducts = activeProducts(productTypes.value.find(t => t.id === typeId))
  if (form.moldId && !typeProducts.some(p => p.id === form.productId)) {
    const productId = typeProducts.length === 1 ? typeProducts[0].id : null
    if (productId !== form.productId) {
      productAutoSelectedByMold = productId
      form.productId = productId
    }
  }
})

const loadMolds = async () => {
  if (molds.value.length > 0) return
  try {
    const response = await moldsApi.getList({ isActive: true })
    molds.value = response.data
  } catch (error) {
    ElMessage.error('Ошибка загрузки пресс-форм')
  }
}

async function loadProductTypes() {
  if (productTypes.value.length > 0) return
  try {
    const response = await productTypesApi.getList({ isActive: true })
    productTypes.value = response.data
  } catch (error) {
    ElMessage.error('Ошибка загрузки изделий')
  }
}

// У редактируемого задания тип может быть архивным и отсутствовать в активном списке.
// Держим его отдельно: в режиме создания архивный тип не становится источником новых опций.
async function loadEditingProductTypeFallback() {
  const typeId = selectedProductTypeId.value
  if (!editingTask.value || !typeId || productTypes.value.some(t => t.id === typeId)) return
  try {
    const response = await productTypesApi.getById(typeId)
    if (!editingTask.value || selectedProductTypeId.value !== typeId) return
    editingProductType.value = response.data
  } catch (error) {
    ElMessage.error('Ошибка загрузки изделий')
  }
}

// Единственная опция селекта — сам заказ: отдельный запрос не нужен,
// карточка заказа уже передала всё для отображения.
const applyLockedOrder = () => {
  if (!props.lockedOrder) return
  // Режимы взаимоисключимы: task — это редактирование, где заказ меняется
  // только через ordersApi.setTaskOrder, а не как побочный эффект открытия формы.
  if (props.task) return
  orderOptions.value = [props.lockedOrder]
  form.orderId = props.lockedOrder.id
  form.productId = props.lockedOrder.productId
  // ПФ подбирается по изделию заказа сразу, не дожидаясь @focus на селекте.
  selectMoldForProduct(props.lockedOrder.productId)
  loadRemainingPlanForOrder(props.lockedOrder.id)
}

watch(() => props.lockedOrder, applyLockedOrder, { immediate: true })

const isPastDate = (date) => {
  const today = new Date()
  today.setHours(0, 0, 0, 0)
  return date < today
}

const populateForm = (task) => {
  editingTask.value = task
  editingProductType.value = null
  Object.assign(form, {
    immId: task.immId,
    moldId: task.moldId,
    productId: task.productId ?? null,
    personnelId: task.personnelId ?? null,
    planQuantity: task.planQuantity,
    cavities: task.cavities ?? null,
    partWeightGrams: task.partWeightGrams ?? 0,
    runnerWeightGrams: task.runnerWeightGrams ?? 0,
    packagingUnit: task.packagingUnit ?? null,
    plannedDate: task.plannedDate,
    plannedSetupStartTime: task.plannedSetupStartTime ?? null,
    note: task.note || '',
    orderId: task.orderId || null,
    workMode: task.workMode || 'Auto',
    plannedFullCycleSeconds: task.plannedFullCycleSeconds ?? null,
    plannedInjectionCycleSeconds: task.plannedInjectionCycleSeconds ?? null,
    plannedSetupMinutes: task.plannedSetupMinutes ?? 0,
    releaseBufferFixedMinutes: task.releaseBufferFixedMinutes ?? 0,
    releaseBufferPercent: task.releaseBufferPercent ?? 0
  })
  initialOrderId.value = task.orderId || null
  partWeightCustomized.value = false
  runnerWeightCustomized.value = false
  cavitiesCustomized.value = false
  injectionCycleCustomized.value = false
  packagingUnitCustomized.value = false
  // В режиме редактирования селект ПФ задизейблен и никогда не получает
  // @focus, поэтому molds (а значит и productTypeId для фильтра заказов)
  // нужно подгрузить явно, иначе селект «Заказ» останется пустым/disabled.
  Promise.all([loadMolds(), loadProductTypes()]).then(loadEditingProductTypeFallback)
  // То же для ТПА (селект задизейблен) и наладчика: без списков селекты показывают id.
  loadImms()
  loadPersonnel()
}

watch(() => props.task, (newTask) => {
  if (newTask) {
    populateForm(newTask)
  } else {
    editingTask.value = null
    resetForm()
  }
}, { immediate: true })

watch(() => props.modelValue && !props.task, (creating) => {
  if (creating) loadPlanningDefaults()
}, { immediate: true })

// Перезаполняем при каждом открытии диалога, так как task может быть
// тем же объектом (та же ссылка) — watch выше не сработает повторно.
watch(() => props.modelValue, (isVisible) => {
  if (isVisible && props.task) {
    populateForm(props.task)
  }
  if (isVisible) {
    applyLockedOrder()
  }
})

// function, а не стрелка: populateForm вызывает её из watch(immediate) раньше этой строки
async function loadImms() {
  if (imms.value.length > 0) return
  try {
    const response = await immApi.getList({ isActive: true })
    imms.value = response.data
  } catch (error) {
    ElMessage.error('Ошибка загрузки ТПА')
  }
}

async function loadPersonnel() {
  if (personnel.value.length > 0) return
  try {
    const response = await personnelApi.getList({ isActive: true, role: 'Adjuster' })
    personnel.value = response.data
  } catch (error) {
    ElMessage.error('Ошибка загрузки персонала')
  }
}

const planConflicts = usePlanConflictsStore()

// PZP-07b: сохранение не блокируется; если у задания есть конфликты — предупредить и отправить на план-график
const notifySaved = async (taskId, successText) => {
  const refreshed = await planConflicts.load()
  // Не удалось обновить конфликты — не показываем возможно устаревшее предупреждение
  const count = refreshed && taskId ? planConflicts.forTask(taskId).length : 0
  if (count > 0) ElMessage.warning(`Задание сохранено. Конфликтов: ${count} — см. план-график цеха`)
  else ElMessage.success(successText)
}

// BL-55: гнёзда изменили после начала выпуска — пользователь решает, пересчитать ли накопленное.
// false — пользователь закрыл вопрос, задание не сохранено.
const updateTaskAskingRecalculation = async (taskId, payload) => {
  try {
    await tasksApi.update(taskId, payload)
    return true
  } catch (error) {
    const info = error?.response?.status === 409 ? error.response.data?.outputRecalculation : null
    if (!info) throw error
    const closedShifts = info.hasClosedShiftCycles ? ' Выпуск закрытых смен не изменится.' : ''
    // Выпуск может остаться прежним: у наладочных циклов меняются только отлитые детали (BL-21).
    const change = info.currentQuantity === info.recalculatedQuantity
      ? `Выпуск не изменится (${info.currentQuantity} шт.), но изменится число отлитых деталей, `
        + 'а с ним — расход материала и брак при наладке.'
      : `Сейчас ${info.currentQuantity} шт., после пересчёта — ${info.recalculatedQuantity} шт.`
    let recalculateOutput = true
    try {
      await ElMessageBox.confirm(
        `Количество гнёзд изменено, а у задания уже есть выпуск. Пересчитать его? ${change}${closedShifts}`,
        'Пересчёт выпуска',
        {
          type: 'warning', distinguishCancelAndClose: true,
          confirmButtonText: 'Пересчитать', cancelButtonText: 'Оставить как есть'
        }
      )
    } catch (action) {
      if (action !== 'cancel') return false
      recalculateOutput = false
    }
    await tasksApi.update(taskId, { ...payload, recalculateOutput })
    return true
  }
}

const handleSubmit = async () => {
  if (!formRef.value) return

  await formRef.value.validate(async (valid) => {
    if (!valid) return

    loading.value = true
    try {
      if (editingTask.value) {
        // orderId и personnelId не входят в тело update — у них отдельные endpoints
        // (ordersApi.setTaskOrder, tasksApi.setPersonnel).
        const { orderId, personnelId, ...updatePayload } = form
        updatePayload.clearPlannedSetupStartTime = !form.plannedSetupStartTime
        updatePayload.clearPlannedInjectionCycleSeconds = form.plannedInjectionCycleSeconds === null
          || form.plannedInjectionCycleSeconds === undefined
        updatePayload.clearPackagingUnit = form.packagingUnit === null || form.packagingUnit === undefined
        // Наладчика меняем первым: его отказ не должен оставить частично сохранённое задание.
        if ((personnelId || null) !== (editingTask.value.personnelId || null)) {
          await tasksApi.setPersonnel(editingTask.value.id, personnelId || null)
        }
        if (!await updateTaskAskingRecalculation(editingTask.value.id, updatePayload)) return
        if (form.orderId && form.orderId !== initialOrderId.value) {
          await ordersApi.setTaskOrder(editingTask.value.id, form.orderId)
        }
        await notifySaved(editingTask.value.id, 'Задание обновлено')
      } else {
        const { data: created } = await tasksApi.create({
          ...form,
          personnelId: form.personnelId || null,
          clearPackagingUnit: form.packagingUnit === null || form.packagingUnit === undefined
        })
        await notifySaved(created?.id,
          'Задание создано в статусе «Планируется». Чтобы наладчик его увидел, нажмите «Выдать»')
      }

      visible.value = false
      emit('success')
    } catch (error) {
      ElMessage.error(apiErrorMessage(error, 'Ошибка сохранения задания'))
    } finally {
      loading.value = false
    }
  })
}

const onClosed = () => {
  editingTask.value = null
  resetForm()
}
</script>
<style scoped>
/* Части поля «Буфер выпуска» — вложенные el-form-item ради проверки каждого числа, без своего отступа снизу */
.buffer-part {
  margin-bottom: 0;
}
</style>
