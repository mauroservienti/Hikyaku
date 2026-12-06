import { ref, watch } from 'vue'

/** Whether timestamps show in the browser's time zone or in UTC, remembered per browser. */
export type TimeZoneChoice = 'local' | 'utc'

const timeZoneKey = 'hikyaku.times'

function storedTimeZone(): TimeZoneChoice {
  try {
    return localStorage.getItem(timeZoneKey) === 'utc' ? 'utc' : 'local'
  } catch {
    return 'local'
  }
}

export const timeZone = ref<TimeZoneChoice>(storedTimeZone())

watch(timeZone, (choice) => {
  try {
    localStorage.setItem(timeZoneKey, choice)
  } catch {
    // Not remembered, e.g. in a private window with storage disabled
  }
})

function zone(): string | undefined {
  return timeZone.value === 'utc' ? 'UTC' : undefined
}

/** The full date and time, in the chosen time zone. */
export function formatTime(value: string | null | undefined): string {
  if (!value) {
    return ''
  }
  const text = new Date(value).toLocaleString(undefined, { timeZone: zone() })
  return timeZone.value === 'utc' ? `${text} UTC` : text
}

const day = 24 * 60 * 60 * 1000

/** The calendar day of <paramref name="date"/> in the chosen time zone, as a UTC midnight, to count days between dates. */
function dayOf(date: Date): number {
  return Date.parse(date.toLocaleDateString('en-CA', { timeZone: zone() }))
}

const relative = new Intl.RelativeTimeFormat('en', { numeric: 'auto' })

/** How long ago <paramref name="date"/> was, e.g. "4 minutes ago". */
export function age(date: Date, now: Date): string {
  const seconds = Math.round((now.getTime() - date.getTime()) / 1000)
  if (seconds < 10) {
    return 'just now'
  }
  if (seconds < 60) {
    return relative.format(-seconds, 'second')
  }
  if (seconds < 3600) {
    return relative.format(-Math.floor(seconds / 60), 'minute')
  }
  if (seconds < 86400) {
    return relative.format(-Math.floor(seconds / 3600), 'hour')
  }
  return relative.format(-Math.floor(seconds / 86400), 'day')
}

/**
 * A timestamp as ServicePulse shows it: the time alone today, "yesterday" or the weekday within the past week, the
 * full date before that, then how long ago it was. The title has it in full in local time and UTC.
 */
export function formatTimestamp(value: string, now: Date): { text: string; title: string } {
  const date = new Date(value)
  const days = Math.round((dayOf(now) - dayOf(date)) / day)
  const time = date.toLocaleTimeString(undefined, { timeZone: zone(), hour: 'numeric', minute: '2-digit', second: '2-digit' })
  let when: string
  if (days === 0) {
    when = time
  } else if (days === 1) {
    when = `yesterday ${time}`
  } else if (days > 1 && days < 7) {
    when = `${date.toLocaleDateString(undefined, { timeZone: zone(), weekday: 'long' })} ${time}`
  } else {
    when = date.toLocaleString(undefined, { timeZone: zone() })
  }
  const title = `${date.toLocaleString()} local time\n${date.toLocaleString(undefined, { timeZone: 'UTC' })} UTC`
  return { text: days >= 0 ? `${when} · ${age(date, now)}` : when, title }
}

/** The ranges offered in the time picker. Relative ones slide: they're resolved each time the log is queried. */
export const timeRanges = [
  { key: '15m', label: 'Last 15 minutes' },
  { key: '1h', label: 'Last hour' },
  { key: '6h', label: 'Last 6 hours' },
  { key: '24h', label: 'Last 24 hours' },
  { key: '7d', label: 'Last 7 days' },
  { key: 'today', label: 'Today' },
  { key: 'yesterday', label: 'Yesterday' },
  { key: 'all', label: 'No time filter' },
  { key: 'custom', label: 'Custom range' },
] as const

export type TimeRangeKey = (typeof timeRanges)[number]['key']

export const defaultTimeRange: TimeRangeKey = '24h'

const durations: Partial<Record<TimeRangeKey, number>> = {
  '15m': 15 * 60 * 1000,
  '1h': 60 * 60 * 1000,
  '6h': 6 * 60 * 60 * 1000,
  '24h': day,
  '7d': 7 * day,
}

/** Midnight at the start of <paramref name="date"/>'s day, <paramref name="offset"/> days later, in the chosen time zone. */
function startOfDay(date: Date, offset = 0): Date {
  if (timeZone.value === 'utc') {
    return new Date(Date.UTC(date.getUTCFullYear(), date.getUTCMonth(), date.getUTCDate() + offset))
  }
  return new Date(date.getFullYear(), date.getMonth(), date.getDate() + offset)
}

/** The <c>from</c> and <c>to</c> to query for a range; a custom range passes its own through. */
export function resolveRange(key: string, now: Date, custom: { from: string; to: string } = { from: '', to: '' }): { from: string; to: string } {
  const duration = durations[key as TimeRangeKey]
  if (duration !== undefined) {
    return { from: new Date(now.getTime() - duration).toISOString(), to: '' }
  }
  switch (key) {
    case 'today':
      return { from: startOfDay(now).toISOString(), to: '' }
    case 'yesterday':
      return { from: startOfDay(now, -1).toISOString(), to: startOfDay(now).toISOString() }
    case 'custom':
      return custom
    default:
      return { from: '', to: '' }
  }
}

/** The value of a datetime-local input for an ISO timestamp, in the chosen time zone. */
export function toInput(iso: string): string {
  if (!iso) {
    return ''
  }
  const date = new Date(iso)
  if (timeZone.value === 'utc') {
    return date.toISOString().slice(0, 16)
  }
  const local = new Date(date.getTime() - date.getTimezoneOffset() * 60 * 1000)
  return local.toISOString().slice(0, 16)
}

/** The ISO timestamp for a datetime-local input's value, read in the chosen time zone. */
export function fromInput(value: string): string {
  if (!value) {
    return ''
  }
  return new Date(timeZone.value === 'utc' ? `${value}Z` : value).toISOString()
}

/** The current time for relative ages, updated every 15 seconds while something shows it. */
export const now = ref(new Date())
let users = 0
let timer: ReturnType<typeof setInterval> | undefined

export function useNow() {
  users += 1
  if (timer === undefined) {
    now.value = new Date()
    timer = setInterval(() => (now.value = new Date()), 15_000)
  }
  return () => {
    users -= 1
    if (users === 0 && timer !== undefined) {
      clearInterval(timer)
      timer = undefined
    }
  }
}
