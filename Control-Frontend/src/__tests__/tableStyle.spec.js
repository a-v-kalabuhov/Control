import { describe, it, expect } from 'vitest'

const sources = import.meta.glob('../**/*.vue', { query: '?raw', import: 'default', eager: true })
const TABLE_TAG = /<el-table(?![-\w])(?:"[^"]*"|[^>"])*>/g

describe('единый стиль таблиц', () => {
  it('у каждой el-table есть границы и полосы', () => {
    const tables = Object.entries(sources)
      .flatMap(([file, source]) => (source.match(TABLE_TAG) ?? []).map(tag => ({ file, tag })))

    expect(tables.length).toBeGreaterThan(0)
    expect(tables.filter(({ tag }) => !/\sborder[\s>]/.test(tag) || !/\sstripe[\s>]/.test(tag)).map(({ file }) => file)).toEqual([])
  })
})
