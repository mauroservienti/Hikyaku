import { query, usePagedLog, type Page } from './logs'
import type { Api } from './http'

describe('query', () => {
  it('leaves out empty filters', () => {
    expect(query({ destination: 'd1', outcome: '', before: null, limit: 50 })).toBe('?destination=d1&limit=50')
    expect(query({ outcome: '' })).toBe('')
  })
})

describe('usePagedLog', () => {
  it('appends the next page and stops at the last one', async () => {
    const pages: Record<string, Page<number>> = {
      '/log': { entries: [5, 4], next: 4 },
      '/log?before=4': { entries: [3], next: null },
    }
    const api = { get: async (path: string) => pages[path] } as unknown as Api
    const log = usePagedLog<number>(api, (before) => `/log${before === null ? '' : `?before=${before}`}`)

    await log.reload()
    await log.loadMore()
    await log.loadMore()

    expect(log.entries.value).toEqual([5, 4, 3])
    expect(log.next.value).toBeNull()
  })
})
