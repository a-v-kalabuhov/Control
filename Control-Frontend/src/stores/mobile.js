import { defineStore } from 'pinia'
import { mobileApi } from '@/api/mobile'
import { ElMessage, ElMessageBox } from 'element-plus'

export const useMobileStore = defineStore('mobile', {
  state: () => ({
    // Разделы заданий наладчика
    activeTasks: [],         // в наладке и в работе
    queueTasks: [],          // выданные, по плановому началу (порядок задаёт сервер)
    archiveTasks: [],        // завершённые/закрытые задания (страница)
    archiveTotal: 0,
    archivePage: 1,
    archivePageSize: 20,

    search: '',

    loading: false,
    selectedTask: null,
    scannerActive: false,
    scannedData: null,
    downtimeReasons: [],
    activeDowntime: null
  }),

  getters: {
    // Плоский список всех загруженных заданий — для поиска по id (сканер и пр.)
    tasks: (state) => [
      ...state.activeTasks,
      ...state.queueTasks,
      ...state.archiveTasks
    ],

    // Задание в состоянии наладки (не более одного)
    setupTask: (state) =>
      state.activeTasks.find(t => t.status === 'Setup') ?? null
  },

  actions: {
    // Загрузка моих заданий, разложенных по разделам
    async loadMyTasks() {
      this.loading = true
      try {
        const response = await mobileApi.getMyTasks({
          search: this.search || undefined,
          archivePage: this.archivePage,
          archivePageSize: this.archivePageSize
        })
        const data = response.data ?? {}
        this.activeTasks = data.active ?? []
        this.queueTasks = data.queue ?? []
        this.archiveTasks = data.archive?.items ?? []
        this.archiveTotal = data.archive?.total ?? 0
        this.archivePage = data.archive?.page ?? this.archivePage
        this.archivePageSize = data.archive?.pageSize ?? this.archivePageSize
        return { success: true }
      } catch (error) {
        ElMessage.error('Ошибка загрузки заданий')
        return { success: false, message: error.message }
      } finally {
        this.loading = false
      }
    },

    // Смена страницы архива
    async setArchivePage(page) {
      this.archivePage = page
      await this.loadMyTasks()
    },

    // Установка поиска — сбрасывает архив на первую страницу
    async applySearch(value) {
      this.search = value
      this.archivePage = 1
      await this.loadMyTasks()
    },

    // Выбор задания
    selectTask(task) {
      this.selectedTask = task
    },

    // Сброс выбора
    clearSelection() {
      this.selectedTask = null
    },

    // Активация сканера
    activateScanner() {
      this.scannerActive = true
      this.scannedData = null
    },

    // Деактивация сканера
    deactivateScanner() {
      this.scannerActive = false
      this.scannedData = null
    },

    // Обработка отсканированного QR
    processScannedData(data) {
      this.scannedData = data
      this.scannerActive = false
    },

    // Загрузка причин простоев
    async loadDowntimeReasons() {
      try {
        const response = await mobileApi.getDowntimeReasons({ isActive: true })
        this.downtimeReasons = response.data
        return { success: true }
      } catch (error) {
        ElMessage.error('Ошибка загрузки причин простоев')
        return { success: false }
      }
    },

    // Начало простоя
    async startDowntime(immId, reasonId) {
      try {
        const { data } = await mobileApi.startDowntime({
          immId,
          reasonId,
          startTime: new Date().toISOString()
        })
        this.activeDowntime = {
          immId,
          reasonId,
          startTime: new Date()
        }
        ElMessage.success(data?.isAuto
          ? 'Простой уже зарегистрирован автоматически, причина записана'
          : 'Простой начат')
        return { success: true }
      } catch (error) {
        const refused = ['downtimeAlreadyOpen', 'immArchived'].includes(error.response?.data?.code)
        ElMessage.error(refused ? error.response.data.message : 'Ошибка начала простоя')
        return { success: false }
      }
    },

    // Завершение простоя. Авто-простой система закроет сама — сервер просит подтверждение (409).
    async stopDowntime(immId, confirmAutoStop = false) {
      try {
        await mobileApi.stopDowntime({
          immId,
          endTime: new Date().toISOString(),
          confirmAutoStop
        })
        this.clearActiveDowntime(immId)
        ElMessage.success('Простой завершён')
        return { success: true }
      } catch (error) {
        if (error.response?.data?.code === 'autoDowntimeStop' && !confirmAutoStop) {
          try {
            await ElMessageBox.confirm(
              'Простой зарегистрирован автоматически. Ручное завершение не требуется. Всё равно завершить?',
              'Завершить простой?',
              { confirmButtonText: 'Завершить', cancelButtonText: 'Не завершать', type: 'warning' })
          } catch {
            return { success: false }
          }
          return this.stopDowntime(immId, true)
        }
        // Пока экран был открыт, станок заработал и простой закрылся сам.
        if (error.response?.status === 404) {
          this.clearActiveDowntime(immId)
          ElMessage.info('Простой уже завершён')
          return { success: true }
        }
        ElMessage.error('Ошибка завершения простоя')
        return { success: false }
      }
    },

    clearActiveDowntime(immId) {
      if (this.activeDowntime?.immId === immId) this.activeDowntime = null
    }
  }
})
