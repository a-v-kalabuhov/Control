// @vitest-environment jsdom
import { describe, it, expect } from 'vitest'
import { mount } from '@vue/test-utils'
import PageToolbar from '../PageToolbar.vue'

const height = () => document.documentElement.style.getPropertyValue('--page-toolbar-height')

describe('PageToolbar', () => {
  it('показывает фильтр, пояснение и кнопки', () => {
    const w = mount(PageToolbar, { slots: { default: 'Фильтр', description: 'Пояснение', actions: '<button>Создать</button>' } })
    expect(w.text()).toContain('Фильтр')
    expect(w.text()).toContain('Пояснение')
    expect(w.find('button').text()).toBe('Создать')
  })

  it('ставит пояснение над фильтром', () => {
    const w = mount(PageToolbar, { slots: { default: 'Фильтр', description: 'Пояснение' } })
    expect(w.text().indexOf('Пояснение')).toBeLessThan(w.text().indexOf('Фильтр'))
  })

  it('сообщает высоту для закрепления заголовков таблиц и убирает её за собой', () => {
    const w = mount(PageToolbar)
    expect(height()).toBe('0px')
    w.unmount()
    expect(height()).toBe('')
  })
})
