/** <c>/api/destinations</c>, see docs/design.md sections 5.4 and 7. */

export type DestinationType = 'Zapier' | 'Webhook'

export type RateLimitMode = 'Suppress' | 'Throttle'

/** At most `count` deliveries per `window`, see docs/design.md section 3.5. Durations are .NET TimeSpans: `[d.]hh:mm:ss`. */
export interface RateLimit {
  count: number
  window: string
  mode: RateLimitMode
  /** Throttle only: how long a delivery may wait for its slot. */
  maxDelay: string | null
}

/** Left out, the mode and maximum delay take their defaults (docs/design.md section 6.1). */
export interface RateLimitRequest {
  count: number
  window: string
  mode: RateLimitMode | null
  maxDelay: string | null
}

/** Secrets are masked: the API never returns them. */
export interface Destination {
  id: string
  name: string
  type: DestinationType
  enabled: boolean
  includeExceptionText: boolean
  payloadSchemaVersion: number
  /** The masked URL, or null when the key ring can't decrypt it. */
  url: string | null
  hasSigningSecret: boolean
  /** Header names, each with a masked value. */
  headers: Record<string, string>
  secretsReadable: boolean
  /** Null when deliveries aren't limited. */
  rateLimit: RateLimit | null
  createdAt: string
  updatedAt: string
}

/** Secrets are write-only: on update, null keeps the stored value. */
export interface DestinationRequest {
  name: string
  type: DestinationType
  enabled: boolean
  includeExceptionText: boolean
  url: string | null
  /** Null keeps the stored secret, an empty string removes it. */
  signingSecret: string | null
  /** Null keeps the stored headers; otherwise the new set, where a null value keeps that header's stored value. */
  headers: Record<string, string | null> | null
  /** Null for no limit. */
  rateLimit: RateLimitRequest | null
}

export interface TestResult {
  notificationId: string
  outcome: 'Delivered' | 'Rejected' | 'Blocked' | 'Failed'
  httpStatus: number | null
  errorCategory: string | null
  durationMs: number | null
}

export interface HeaderRow {
  name: string
  value: string
  /** The header is stored already, so an empty value keeps the stored one. */
  stored: boolean
}

/** What the form edits. Secret fields start empty: an empty field keeps the stored value. */
export interface DestinationForm {
  name: string
  type: DestinationType
  enabled: boolean
  includeExceptionText: boolean
  url: string
  signingSecret: string
  removeSigningSecret: boolean
  headers: HeaderRow[]
  limited: boolean
  limitCount: number
  limitWindow: number
  limitWindowUnit: DurationUnit
  /** Empty for the type's default. */
  limitMode: RateLimitMode | ''
  /** In hours; empty for the default, 24 hours. */
  limitMaxDelayHours: number | ''
}

export type DurationUnit = 'seconds' | 'minutes' | 'hours'

const unitSeconds: Record<DurationUnit, number> = { seconds: 1, minutes: 60, hours: 3600 }

/** Seconds as a .NET TimeSpan, `[d.]hh:mm:ss`. */
export function toTimeSpan(totalSeconds: number): string {
  const days = Math.floor(totalSeconds / 86400)
  const rest = totalSeconds % 86400
  const pad = (n: number) => String(n).padStart(2, '0')
  const time = `${pad(Math.floor(rest / 3600))}:${pad(Math.floor((rest % 3600) / 60))}:${pad(rest % 60)}`
  return days > 0 ? `${days}.${time}` : time
}

/** A .NET TimeSpan, `[d.]hh:mm:ss[.fffffff]`, in whole seconds. */
export function fromTimeSpan(value: string): number {
  const match = /^(?:(\d+)\.)?(\d+):(\d+):(\d+)/.exec(value)
  if (!match) {
    return 0
  }
  const [, days, hours, minutes, seconds] = match
  return Number(days ?? 0) * 86400 + Number(hours) * 3600 + Number(minutes) * 60 + Number(seconds)
}

/** The largest unit the duration is a whole number of. */
function toDuration(totalSeconds: number): { value: number; unit: DurationUnit } {
  const unit: DurationUnit = totalSeconds % 3600 === 0 ? 'hours' : totalSeconds % 60 === 0 ? 'minutes' : 'seconds'
  return { value: totalSeconds / unitSeconds[unit], unit }
}

export function emptyForm(): DestinationForm {
  return {
    name: '',
    type: 'Zapier',
    enabled: true,
    includeExceptionText: false,
    url: '',
    signingSecret: '',
    removeSigningSecret: false,
    headers: [],
    limited: false,
    limitCount: 20,
    limitWindow: 10,
    limitWindowUnit: 'minutes',
    limitMode: '',
    limitMaxDelayHours: '',
  }
}

export function toForm(destination: Destination): DestinationForm {
  return {
    name: destination.name,
    type: destination.type,
    enabled: destination.enabled,
    includeExceptionText: destination.includeExceptionText,
    url: '',
    signingSecret: '',
    removeSigningSecret: false,
    headers: Object.keys(destination.headers).map((name) => ({ name, value: '', stored: true })),
    ...rateLimitForm(destination.rateLimit),
  }
}

function rateLimitForm(limit: RateLimit | null): Pick<DestinationForm, 'limited' | 'limitCount' | 'limitWindow' | 'limitWindowUnit' | 'limitMode' | 'limitMaxDelayHours'> {
  const empty = emptyForm()
  if (!limit) {
    return { limited: false, limitCount: empty.limitCount, limitWindow: empty.limitWindow, limitWindowUnit: empty.limitWindowUnit, limitMode: '', limitMaxDelayHours: '' }
  }
  const window = toDuration(fromTimeSpan(limit.window))
  return {
    limited: true,
    limitCount: limit.count,
    limitWindow: window.value,
    limitWindowUnit: window.unit,
    limitMode: limit.mode,
    limitMaxDelayHours: limit.maxDelay === null ? '' : fromTimeSpan(limit.maxDelay) / 3600,
  }
}

function toRateLimitRequest(form: DestinationForm): RateLimitRequest | null {
  if (!form.limited) {
    return null
  }
  const mode = form.limitMode === '' ? null : form.limitMode
  const throttling = (mode ?? (form.type === 'Zapier' ? 'Suppress' : 'Throttle')) === 'Throttle'
  return {
    count: form.limitCount,
    window: toTimeSpan(Math.round(form.limitWindow * unitSeconds[form.limitWindowUnit])),
    mode,
    maxDelay: throttling && form.limitMaxDelayHours !== '' ? toTimeSpan(Math.round(form.limitMaxDelayHours * 3600)) : null,
  }
}

/** The request for the form: empty secret fields keep what's stored (docs/design.md section 5.4). */
export function toRequest(form: DestinationForm): DestinationRequest {
  const webhook = form.type === 'Webhook'
  const url = form.url.trim()
  const rows = form.headers.filter((row) => row.name.trim() !== '')

  return {
    name: form.name.trim(),
    type: form.type,
    enabled: form.enabled,
    includeExceptionText: form.includeExceptionText,
    url: url === '' ? null : url,
    signingSecret: !webhook ? null : form.removeSigningSecret ? '' : form.signingSecret === '' ? null : form.signingSecret,
    headers: !webhook
      ? null
      : Object.fromEntries(rows.map((row) => [row.name.trim(), row.stored && row.value === '' ? null : row.value])),
    rateLimit: toRateLimitRequest(form),
  }
}
