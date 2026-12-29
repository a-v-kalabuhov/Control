import { watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'

// Переход из уведомления: ?task=<id>. Параметр убирается, чтобы повторный клик сработал.
export function useTaskFromAddress(fetchTask, open) {
  const route = useRoute()
  const router = useRouter()

  const openFromAddress = async (id) => {
    if (typeof id !== 'string' || !id) return
    let task = null
    try {
      task = (await fetchTask(id)).data
    } catch (error) {
      ElMessage.error(error?.response?.status === 404 ? 'Задание не найдено' : 'Не удалось открыть задание')
    }
    // пока шёл запрос, могли перейти к другому заданию или уйти со страницы
    if (route.query.task !== id) return
    if (task) open(task)
    const { task: _, ...query } = route.query
    router.replace({ query })
  }

  watch(() => route.query.task, openFromAddress, { immediate: true })
}
