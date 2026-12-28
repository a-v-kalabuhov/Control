<template>
  <div ref="root" class="page-toolbar" data-test="page-toolbar">
    <div class="page-toolbar__main">
      <div v-if="$slots.description" class="page-toolbar__description"><slot name="description" /></div>
      <slot />
    </div>
    <div v-if="$slots.actions" class="page-toolbar__actions"><slot name="actions" /></div>
  </div>
</template>

<script setup>
import { ref, onMounted, onUnmounted } from 'vue'

// Верх страницы: пояснение, под ним фильтр, справа кнопки. Закреплён под шапкой; название страницы — только в шапке.
// Под панелью закрепляются заголовки таблиц, поэтому её высота нужна в CSS (--page-toolbar-height, main.css).
const root = ref(null)
const HEIGHT_VAR = '--page-toolbar-height'
let observer = null

const publishHeight = () => document.documentElement.style.setProperty(HEIGHT_VAR, `${root.value.offsetHeight}px`)

onMounted(() => {
  publishHeight()
  if (typeof ResizeObserver === 'undefined') return
  observer = new ResizeObserver(publishHeight)
  observer.observe(root.value)
})

onUnmounted(() => {
  observer?.disconnect()
  document.documentElement.style.removeProperty(HEIGHT_VAR)
})
</script>

<style scoped>
.page-toolbar {
  position: sticky;
  top: var(--app-header-height);
  z-index: 30;
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px 16px;
  margin-bottom: 16px;
  padding: 10px 16px;
  border: 1px solid #e5e7eb;
  border-radius: 4px;
  background: #fff;
}
.page-toolbar__main { flex: 1; min-width: 0; }
.page-toolbar__main :deep(.el-form--inline) { display: flex; flex-wrap: wrap; gap: 8px 16px; }
.page-toolbar__main :deep(.el-form--inline .el-form-item) { margin: 0; }
.page-toolbar__description { font-size: 12px; line-height: 16px; color: #6b7280; }
.page-toolbar__description:not(:last-child) { margin-bottom: 4px; }
.page-toolbar__actions { display: flex; flex: none; flex-wrap: wrap; justify-content: flex-end; gap: 8px; max-width: 60%; }
.page-toolbar__actions :deep(.el-button + .el-button) { margin-left: 0; }

/* На низком экране закреплённая панель закрыла бы таблицу; то же условие — в main.css */
@media (max-height: 560px) {
  .page-toolbar { position: static; }
}
</style>
