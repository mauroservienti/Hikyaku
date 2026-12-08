/** <c>/api/destinations</c>, see docs/design.md sections 5.4 and 7. */

export type DestinationType = 'Zapier' | 'Webhook'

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
}

export function emptyForm(): DestinationForm {
  return { name: '', type: 'Zapier', enabled: true, includeExceptionText: false, url: '', signingSecret: '', removeSigningSecret: false, headers: [] }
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
  }
}
