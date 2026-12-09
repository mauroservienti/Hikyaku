import { ref, type Ref } from 'vue'
import type { Api } from './http'

/** A page of a log, newest first; pass <c>next</c> as <c>before</c> for the next page (docs/design.md section 7). */
export interface Page<T> {
  entries: T[]
  next: number | null
}

export type DeliveryOutcome = 'Delivered' | 'Rejected' | 'Blocked' | 'Skipped' | 'Exhausted' | 'Suppressed' | 'Throttled'

export const deliveryOutcomes: DeliveryOutcome[] = ['Delivered', 'Rejected', 'Blocked', 'Skipped', 'Exhausted', 'Suppressed', 'Throttled']

/** Metadata only: no payload and no response body (section 5.6). */
export interface Delivery {
  id: number
  recordedAt: string
  notificationId: string
  destinationId: string
  eventType: string
  outcome: DeliveryOutcome
  attempt: number
  httpStatus: number | null
  durationMs: number | null
  errorCategory: string | null
  /** Throttled deliveries: when the delivery is scheduled to go out. */
  scheduledFor: string | null
}

export interface AuditLogEntry {
  id: number
  occurredAt: string
  subjectId: string
  subjectName: string
  action: 'Created' | 'Updated' | 'Deleted' | 'Acknowledged'
  entityType: string
  entityId: string
  changedFields: string[]
}

/** The query string for <paramref name="filters"/>, leaving out empty ones. */
export function query(filters: Record<string, string | number | null | undefined>): string {
  const params = new URLSearchParams()
  for (const [name, value] of Object.entries(filters)) {
    if (value !== null && value !== undefined && value !== '') {
      params.set(name, String(value))
    }
  }
  const text = params.toString()
  return text ? `?${text}` : ''
}

/** How long a row that arrived with a refresh stays highlighted. */
export const freshFor = 3000

/**
 * Loads a log a page at a time. <paramref name="path"/> gets the cursor of the next page, if any, and is called for
 * every request, so relative time ranges are resolved again each time.
 */
export function usePagedLog<T extends { id: number }>(api: Api, path: (before: number | null) => string) {
  const entries: Ref<T[]> = ref([])
  const next = ref<number | null>(null)
  const loading = ref(false)
  const error = ref<string>()
  /** Rows that weren't there before the last refresh. */
  const fresh = ref(new Set<number>())
  let pages = 0
  let latest = 0

  /** Runs a request, keeping only the answer to the latest one when filters change while it runs. */
  async function request(before: number | null, apply: (page: Page<T>) => void) {
    const id = ++latest
    loading.value = true
    error.value = undefined
    try {
      const page = await api.get<Page<T>>(path(before))
      if (id === latest) {
        apply(page)
      }
    } catch (e) {
      if (id === latest) {
        error.value = (e as Error).message
      }
    } finally {
      if (id === latest) {
        loading.value = false
      }
    }
  }

  function reload() {
    return request(null, (page) => {
      entries.value = page.entries
      next.value = page.next
      fresh.value = new Set()
      pages = 1
    })
  }

  function loadMore() {
    const before = next.value
    if (before === null) {
      return Promise.resolve()
    }
    return request(before, (page) => {
      entries.value = [...entries.value, ...page.entries]
      next.value = page.next
      pages += 1
    })
  }

  /**
   * Runs the query again and highlights the rows that weren't there. With only the first page shown, the page is
   * replaced, so rows that left a sliding time range go. With more pages shown, the new rows are added on top instead,
   * unless there are so many that a gap would be left.
   */
  function refresh() {
    const known = new Set(entries.value.map((entry) => entry.id))
    const newest = entries.value.reduce((max, entry) => Math.max(max, entry.id), 0)
    return request(null, (page) => {
      const arrived = page.entries.filter((entry) => !known.has(entry.id))
      if (pages <= 1 || (page.next !== null && page.entries.every((entry) => entry.id > newest))) {
        entries.value = page.entries
        next.value = page.next
        pages = 1
      } else {
        entries.value = [...page.entries.filter((entry) => entry.id > newest), ...entries.value]
      }
      fresh.value = new Set(arrived.map((entry) => entry.id))
      if (arrived.length > 0) {
        const shown = fresh.value
        setTimeout(() => {
          if (fresh.value === shown) {
            fresh.value = new Set()
          }
        }, freshFor)
      }
    })
  }

  return { entries, next, loading, error, fresh, reload, loadMore, refresh }
}

export { formatTime } from '../time'
