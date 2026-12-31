<template>
  <div class="min-h-screen bg-gray-50">
    <!-- Боковое меню -->
    <aside
      class="fixed left-0 top-0 h-full w-64 bg-white shadow-lg z-50 transition-transform duration-300 flex flex-col"
      :class="sidebarCollapsed ? '-translate-x-full' : 'translate-x-0'"
    >
      <!-- Логотип -->
      <div class="h-16 flex-shrink-0 flex flex-col items-center justify-center border-b border-gray-200">
        <div class="text-xl font-bold text-primary-700 leading-tight">CONTROL</div>
        <div class="text-xs text-gray-400 leading-tight" :title="appVersion.tooltip">{{ appVersion.label }}</div>
      </div>

      <!-- Меню навигации -->
      <nav class="p-4 flex-1 overflow-y-auto">
        <el-menu
          :default-active="activeMenu"
          class="border-none"
          background-color="transparent"
          text-color="#4b5563"
          active-text-color="#2563eb"
          router
        >
          <!-- Дашборд -->
          <el-menu-item index="/">
            <el-icon><Monitor /></el-icon>
            <span>Дашборд</span>
          </el-menu-item>

          <!-- Мониторинг телеметрии ТПА (Manager, Admin; Observer — только чтение) -->
          <el-menu-item v-if="canAccess(['Admin', 'Manager', 'Observer'])" index="/monitoring">
            <el-icon><TrendCharts /></el-icon>
            <span>Мониторинг</span>
          </el-menu-item>

          <!-- Планирование: заказы, задания, план-график (Manager, Admin; Observer — только чтение) -->
          <el-sub-menu
            v-if="canAccess(['Admin', 'Manager', 'Observer'])"
            index="planning"
          >
            <template #title>
              <el-icon><Calendar /></el-icon>
              <span>Планирование</span>
              <PlanConflictsBadge />
            </template>
            <el-menu-item index="/orders">Заказы</el-menu-item>
            <el-menu-item index="/tasks">Задания</el-menu-item>
            <el-menu-item
              v-if="canAccess(['Admin', 'Manager'])"
              index="/planning/shift-work-plan"
            >План работ на смену</el-menu-item>
            <el-menu-item
              v-if="canAccess(['Admin', 'Manager'])"
              index="/planning/shift-plan"
            >График смен</el-menu-item>
            <el-menu-item index="/planning/gantt">План-график цеха <PlanConflictsBadge /></el-menu-item>
            <el-menu-item index="/planning/material-demand">Потребность в сырье</el-menu-item>
          </el-sub-menu>

          <!-- Журналы: простои и работа без задания (Manager, Admin; Observer — только чтение) -->
          <el-sub-menu
            v-if="canAccess(['Admin', 'Manager', 'Observer'])"
            index="journals"
          >
            <template #title>
              <el-icon><Notebook /></el-icon>
              <span>Журналы</span>
            </template>
            <el-menu-item index="/downtimes">Журнал простоев</el-menu-item>
            <el-menu-item index="/unplanned-runs">Работа без задания</el-menu-item>
          </el-sub-menu>

          <!-- Отчёты (Manager, Admin, Observer) -->
          <el-menu-item
            v-if="canAccess(['Admin', 'Manager', 'Observer'])"
            index="/reports"
          >
            <el-icon><DataLine /></el-icon>
            <span>Отчёты</span>
          </el-menu-item>
          <!-- Справочники (для Admin, Manager) -->
          <el-sub-menu 
            v-if="canAccess(['Admin', 'Manager'])" 
            index="dictionary"
          >
            <template #title>
              <el-icon><Setting /></el-icon>
              <span>Справочники</span>
            </template>
            <el-menu-item index="/dictionary/imm">ТПА</el-menu-item>
            <el-menu-item index="/dictionary/molds">Пресс-формы</el-menu-item>
            <el-menu-item index="/dictionary/product-types">Типы изделий</el-menu-item>
            <el-menu-item index="/dictionary/plastics">Пластики</el-menu-item>
            <el-menu-item index="/dictionary/colorants">Красители</el-menu-item>
            <el-menu-item index="/dictionary/personnel">Персонал</el-menu-item>
            <el-menu-item index="/dictionary/shifts">Смены</el-menu-item>
            <el-menu-item index="/dictionary/downtime-reasons">Причины простоев</el-menu-item>
          </el-sub-menu>
          <!-- Смены отдельно для Observer (для Admin/Manager — внутри Справочников) -->
          <el-menu-item
            v-if="canAccess(['Observer'])"
            index="/dictionary/shifts"
          >
            <el-icon><Clock /></el-icon>
            <span>Смены</span>
          </el-menu-item>

          <!-- Настройки приложения (PZP-14): умолчания планирования -->
          <el-menu-item v-if="canAccess(['Admin', 'Manager'])" index="/settings">
            <el-icon><Tools /></el-icon>
            <span>Настройки</span>
          </el-menu-item>

          <el-sub-menu v-if="canAccess(['Admin', 'Manager'])" index="admin">
            <template #title>
              <el-icon><Setting /></el-icon>
              <span>Администрирование</span>
              <PendingDevicesBadge />
            </template>
            <el-menu-item v-if="canAccess(['Admin'])" index="/admin/templates">Шаблоны</el-menu-item>
            <el-menu-item v-if="canAccess(['Admin'])" index="/admin/telemetry">Телеметрия</el-menu-item>
            <el-menu-item index="/admin/mobile-devices">Мобильные устройства <PendingDevicesBadge /></el-menu-item>
          </el-sub-menu>      
        </el-menu>
      </nav>

      <!-- Информация о пользователе -->
      <div class="flex-shrink-0 p-4 border-t border-gray-200 bg-white">
        <div class="flex items-center gap-3">
          <el-avatar :size="40" class="bg-primary-500">
            {{ userInitials }}
          </el-avatar>
          <div class="flex-1 min-w-0">
            <p class="text-sm font-medium text-gray-900 truncate">{{ authStore.user?.fullName }}</p>
            <p class="text-xs text-gray-500">{{ roleLabel }}</p>
          </div>
        </div>
        <el-button
          type="info"
          size="small"
          class="w-full mt-3"
          @click="handleLogout"
        >
          Выйти
        </el-button>
      </div>
    </aside>

    <!-- Основной контент -->
    <div 
      class="transition-all duration-300"
      :class="sidebarCollapsed ? 'ml-0' : 'ml-64'"
    >
      <!-- Шапка -->
      <header class="h-16 bg-white shadow-sm flex items-center justify-between px-6 sticky top-0 z-40">
        <div class="flex items-center gap-4">
          <el-button
            :icon="sidebarCollapsed ? 'Expand' : 'Fold'"
            circle
            @click="sidebarCollapsed = !sidebarCollapsed"
          />
          <h1 class="text-lg font-semibold text-gray-800">{{ pageTitle }}</h1>
        </div>

        <div class="flex items-center gap-4">
          <NotificationBell v-if="canAccess(['Admin', 'Manager'])" class="text-gray-600 hover:bg-gray-100" />
          <!-- Время -->
          <div class="text-sm text-gray-600">
            {{ currentTime }}
          </div>
        </div>
      </header>

      <!-- Контент страницы -->
      <main class="page-content p-6">
        <LicenseWarningBanner v-if="showsLicenseWarning" />
        <router-view />
      </main>
    </div>
  </div>
</template>

<script setup>
import { ref, computed, watch, onMounted, onUnmounted } from 'vue'
import { useRoute } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import { usePermissions } from '@/composables/usePermissions'
import dayjs from 'dayjs'
import { appVersionFor } from '@/utils/buildInfo'
import { useAppInfoStore } from '@/stores/appInfo'
import { usePlanConflictsStore } from '@/stores/planConflicts'
import PlanConflictsBadge from '@/components/planning/PlanConflictsBadge.vue'
import { useMobileDevicesStore } from '@/stores/mobileDevices'
import PendingDevicesBadge from '@/components/mobile-devices/PendingDevicesBadge.vue'
import LicenseWarningBanner from '@/components/common/LicenseWarningBanner.vue'
import NotificationBell from '@/components/notifications/NotificationBell.vue'

const route = useRoute()
const authStore = useAuthStore()
const { canAccess } = usePermissions()

const appInfo = useAppInfoStore()
const appVersion = computed(() => appVersionFor(appInfo.demoMode))

const planConflicts = usePlanConflictsStore()
// Роли endpoint'а 8.5; ShiftLead и другие вне списка не опрашивают (403).
const showsLicenseWarning = computed(() => canAccess(['Admin', 'Manager', 'Adjuster', 'Observer', 'Operator']))
// Реактивно: после перезагрузки страницы пользователь восстанавливается асинхронно (App.vue),
// поэтому разовая проверка роли при setup не сработает.
const watchesConflicts = computed(() => canAccess(['Admin', 'Manager', 'Observer']))
watch(watchesConflicts, (on) => (on ? planConflicts.start() : planConflicts.stop()), { immediate: true })

const mobileDevices = useMobileDevicesStore()
// Роли endpoint'а /api/mobile-devices; реактивно по той же причине, что и конфликты.
const watchesDevices = computed(() => canAccess(['Admin', 'Manager']))
watch(watchesDevices, (on) => (on ? mobileDevices.start() : mobileDevices.stop()), { immediate: true })

const sidebarCollapsed = ref(false)
const currentTime = ref(dayjs().format('DD.MM.YYYY HH:mm'))

// Обновление времени
let timer = null
onMounted(() => {
  appInfo.load()
  timer = setInterval(() => {
    currentTime.value = dayjs().format('DD.MM.YYYY HH:mm')
  }, 1000)
})

onUnmounted(() => {
  if (timer) clearInterval(timer)
  planConflicts.stop()
  mobileDevices.stop()
})

const activeMenu = computed(() => route.path)

// Единый источник названия страницы — meta.title маршрута (см. router/index.js).
const pageTitle = computed(() => route.meta?.title || 'CONTROL')

const userInitials = computed(() => {
  const name = authStore.user?.fullName || 'U'
  return name.split(' ').map(n => n[0]).join('').toUpperCase().slice(0, 2)
})

const roleLabel = computed(() => {
  const labels = {
    'Admin': 'Администратор',
    'Manager': 'Руководитель',
    'Adjuster': 'Наладчик',
    'Operator': 'Литейщик',
    'ShiftLead': 'Старший смены',
    'Observer': 'Наблюдатель'
  }
  return labels[authStore.user?.role] || authStore.user?.role
})

const handleLogout = async () => {
  await authStore.logout()
}
</script>

<style scoped>
:deep(.el-menu) {
  border-right: none !important;
}

:deep(.el-menu-item) {
  @apply rounded-lg mb-1;
}

:deep(.el-menu-item:hover) {
  @apply bg-primary-50;
}

:deep(.el-menu-item.is-active) {
  @apply bg-primary-100 text-primary-700;
}
</style>