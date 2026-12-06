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

/** Loads a log a page at a time. <paramref name="path"/> gets the cursor of the next page, if any. */
export function usePagedLog<T>(api: Api, path: (before: number | null) => string) {
  const entries: Ref<T[]> = ref([])
  const next = ref<number | null>(null)
  const loading = ref(false)
  const error = ref<string>()

  async function load(before: number | null) {
    loading.value = true
    error.value = undefined
    try {
      const page = await api.get<Page<T>>(path(before))
      entries.value = before === null ? page.entries : [...entries.value, ...page.entries]
      next.value = page.next
    } catch (e) {
      error.value = (e as Error).message
    } finally {
      loading.value = false
    }
  }

  return {
    entries,
    next,
    loading,
    error,
    reload: () => load(null),
    loadMore: () => (next.value === null ? Promise.resolve() : load(next.value)),
  }
}

/** A local date and time, for a timestamp from the API. */
export function formatTime(value: string | null | undefined): string {
  return value ? new Date(value).toLocaleString() : ''
}
