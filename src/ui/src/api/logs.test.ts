import { query, usePagedLog, type Page } from './logs'
import type { Api } from './http'

describe('query', () => {
  it('leaves out empty filters', () => {
    expect(query({ destination: 'd1', outcome: '', before: null, limit: 50 })).toBe('?destination=d1&limit=50')
    expect(query({ outcome: '' })).toBe('')
  })
})

type Row = { id: number }
const rows = (...ids: number[]): Row[] => ids.map((id) => ({ id }))
const ids = (entries: Row[]) => entries.map((entry) => entry.id)

/** An API whose answers can be changed between calls. */
function pagedApi(pages: Record<string, Page<Row>>) {
  return { get: async (path: string) => pages[path] } as unknown as Api
}

const path = (before: number | null) => `/log${before === null ? '' : `?before=${before}`}`

describe('usePagedLog', () => {
  it('appends the next page and stops at the last one', async () => {
    const log = usePagedLog<Row>(
      pagedApi({
        '/log': { entries: rows(5, 4), next: 4 },
        '/log?before=4': { entries: rows(3), next: null },
      }),
      path,
    )

    await log.reload()
    await log.loadMore()
    await log.loadMore()

    expect(ids(log.entries.value)).toEqual([5, 4, 3])
    expect(log.next.value).toBeNull()
  })

  it('keeps only the answer to the latest request', async () => {
    let release!: () => void
    const slow = new Promise<void>((resolve) => (release = resolve))
    const api = {
      get: async (p: string) => {
        if (p === '/old') {
          await slow
          return { entries: rows(1), next: null }
        }
        return { entries: rows(2), next: null }
      },
    } as unknown as Api
    let current = '/old'
    const log = usePagedLog<Row>(api, () => current)

    const first = log.reload()
    current = '/new'
    await log.reload()
    release()
    await first

    expect(ids(log.entries.value)).toEqual([2])
    expect(log.loading.value).toBe(false)
  })

  it('replaces the first page on refresh and marks the rows that arrived', async () => {
    const pages: Record<string, Page<Row>> = { '/log': { entries: rows(5, 4), next: null } }
    const log = usePagedLog<Row>(pagedApi(pages), path)
    await log.reload()

    // 4 left a sliding time range, 7 and 6 arrived
    pages['/log'] = { entries: rows(7, 6, 5), next: null }
    await log.refresh()

    expect(ids(log.entries.value)).toEqual([7, 6, 5])
    expect([...log.fresh.value]).toEqual([7, 6])
  })

  it('adds the arrived rows on top once more pages are shown', async () => {
    const pages: Record<string, Page<Row>> = {
      '/log': { entries: rows(5, 4), next: 4 },
      '/log?before=4': { entries: rows(3, 2), next: 2 },
    }
    const log = usePagedLog<Row>(pagedApi(pages), path)
    await log.reload()
    await log.loadMore()

    pages['/log'] = { entries: rows(6, 5), next: 5 }
    await log.refresh()

    expect(ids(log.entries.value)).toEqual([6, 5, 4, 3, 2])
    expect(log.next.value).toBe(2)
    expect([...log.fresh.value]).toEqual([6])
  })

  it('starts over when more rows arrived than a page holds', async () => {
    const pages: Record<string, Page<Row>> = {
      '/log': { entries: rows(5, 4), next: 4 },
      '/log?before=4': { entries: rows(3), next: null },
    }
    const log = usePagedLog<Row>(pagedApi(pages), path)
    await log.reload()
    await log.loadMore()

    pages['/log'] = { entries: rows(9, 8), next: 8 }
    await log.refresh()

    expect(ids(log.entries.value)).toEqual([9, 8])
    expect(log.next.value).toBe(8)
  })
})
