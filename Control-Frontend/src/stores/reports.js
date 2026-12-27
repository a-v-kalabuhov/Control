import { defineStore } from 'pinia'
import { reportsApi } from '@/api/reports'
import { ElMessage } from 'element-plus'
import { fleetEfficiency, countBelow } from '@/utils/equipmentReport'

export const useReportsStore = defineStore('reports', {
  state: () => ({
    loading: false,
    currentReportType: null,
    dailyReport: null,
    equipmentReport: null,
    assetsReport: null,
    materialsReport: null,
    filters: {
      dateFrom: null,
      dateTo: null,
      date: null,
      immId: null,
      reportType: null
    }
  }),

  getters: {
    // Всего ТПА в отчёте оборудования
    totalImms: (state) => state.equipmentReport?.immData?.length ?? 0,

    // Взвешенная эффективность парка (null → «—»)
    fleetEfficiency: (state) => fleetEfficiency(state.equipmentReport?.immData ?? []),

    // Проблемные ТПА: эффективность < 70 % и < 50 % (без «—»)
    problemBelow70: (state) => countBelow(state.equipmentReport?.immData ?? [], 70),
    problemBelow50: (state) => countBelow(state.equipmentReport?.immData ?? [], 50),

    totalCycles: (state) =>
      (state.equipmentReport?.immData ?? []).reduce((sum, i) => sum + i.totalCycles, 0)
  },

  actions: {
    // Загрузка дневного отчёта
    async loadDailyReport(params) {
      this.loading = true
      try {
        const response = await reportsApi.getDaily(params)
        this.dailyReport = response.data
        this.currentReportType = 'daily'
        return { success: true }
      } catch (error) {
        ElMessage.error('Ошибка загрузки отчёта')
        console.log('ошибка: ', error)
        return { success: false, message: error.message }
      } finally {
        this.loading = false
      }
    },

    // Загрузка отчёта оборудования
    async loadEquipmentReport(params) {
      this.loading = true
      try {
        const response = await reportsApi.getEquipment(params)
        this.equipmentReport = response.data
        this.currentReportType = 'equipment'
        return { success: true }
      } catch (error) {
        ElMessage.error('Ошибка загрузки отчёта')
        return { success: false, message: error.message }
      } finally {
        this.loading = false
      }
    },

    // Загрузка отчёта активов
    async loadAssetsReport(params) {
      this.loading = true
      this.assetsReport = null
      try {
        const response = await reportsApi.getAssets(params)
        this.assetsReport = response.data
        this.currentReportType = 'assets'
        return { success: true }
      } catch (error) {
        console.error('loadAssetsReport failed:', error.response?.data ?? error.message)
        ElMessage.error(error.response?.data?.message ?? 'Ошибка загрузки данных')
        throw error
      } finally {
        this.loading = false
      }
    },

    // Загрузка отчёта о расходе материалов
    async loadMaterialsReport(params) {
      this.loading = true
      // Прежний отчёт не показываем: при ошибке его приняли бы за отчёт по выбранному периоду.
      this.materialsReport = null
      try {
        const response = await reportsApi.getMaterials(params)
        this.materialsReport = response.data
        this.currentReportType = 'materials'
        return { success: true }
      } catch (error) {
        ElMessage.error('Ошибка загрузки отчёта')
        return { success: false, message: error.message }
      } finally {
        this.loading = false
      }
    },

    // Экспорт в Excel
    async exportToExcel(reportType, params) {
      try {
        const { reportType: assetSubType, ...rest } = params
        const body = reportType === 'assets'
          ? { reportType, assetSubType, ...rest }
          : { reportType, ...params }
        const response = await reportsApi.exportExcel(body)

        // Создание и скачивание файла
        const blob = new Blob([response.data], {
          type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet'
        })
        const url = window.URL.createObjectURL(blob)
        const link = document.createElement('a')
        link.href = url
        link.download = `Report_${reportType}_${params.dateFrom}_${params.dateTo}.xlsx`
        link.click()
        window.URL.revokeObjectURL(url)

        ElMessage.success('Отчёт экспортирован в Excel')
        return { success: true }
      } catch (error) {
        ElMessage.error('Ошибка экспорта в Excel')
        return { success: false, message: error.message }
      }
    },

    // Экспорт в PDF
    async exportToPdf(reportType, params) {
      try {
        const response = await reportsApi.exportPdf({
          reportType,
          ...params
        })

        const blob = new Blob([response.data], { type: 'application/pdf' })
        const url = window.URL.createObjectURL(blob)
        const link = document.createElement('a')
        link.href = url
        link.download = `Report_${reportType}_${params.dateFrom}_${params.dateTo}.pdf`
        link.click()
        window.URL.revokeObjectURL(url)

        ElMessage.success('Отчёт экспортирован в PDF')
        return { success: true }
      } catch (error) {
        ElMessage.error('Ошибка экспорта в PDF')
        return { success: false, message: error.message }
      }
    },

    // Сброс данных
    clearReport() {
      this.dailyReport = null
      this.equipmentReport = null
      this.assetsReport = null
      this.materialsReport = null
      this.currentReportType = null
    },

    // Установка фильтра
    setFilter(key, value) {
      this.filters[key] = value
    }
  }
})