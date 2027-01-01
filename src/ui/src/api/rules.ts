/** <c>/api/rules</c>, see docs/design.md section 6.2. */

export interface Rule {
  id: string
  destinationId: string
  enabled: boolean
  eventTypes: string[]
  /** Exact endpoint name or a glob such as Sales.*; null matches every endpoint. */
  endpointPattern: string | null
  /** Null matches every severity. */
  minimumSeverity: Severity | null
  createdAt: string
  updatedAt: string
}

export interface RuleRequest {
  destinationId: string
  enabled: boolean
  eventTypes: string[]
  endpointPattern: string | null
  minimumSeverity: Severity | null
}

/** The events Hikyaku notifies about, as in Hikyaku.Delivery.EventTypes: ServiceControl's, then Hikyaku's own. */
export const eventTypes = [
  'MessageFailed',
  'MessageFailureResolvedByRetry',
  'MessageFailureResolvedManually',
  'MessageEditedAndRetried',
  'FailedMessagesArchived',
  'FailedMessagesUnArchived',
  'HeartbeatStopped',
  'HeartbeatRestored',
  'CustomCheckFailed',
  'CustomCheckSucceeded',
  'ServiceControlUnreachable',
  'ServiceControlRestored',
] as const

export const severities = ['Info', 'Resolved', 'Warning', 'Error'] as const
export type Severity = (typeof severities)[number]

export interface RuleForm {
  destinationId: string
  enabled: boolean
  eventTypes: string[]
  endpointPattern: string
  minimumSeverity: Severity | ''
}

export function emptyRuleForm(destinationId = ''): RuleForm {
  return { destinationId, enabled: true, eventTypes: [], endpointPattern: '', minimumSeverity: '' }
}

export function toRuleForm(rule: Rule): RuleForm {
  return {
    destinationId: rule.destinationId,
    enabled: rule.enabled,
    eventTypes: [...rule.eventTypes],
    endpointPattern: rule.endpointPattern ?? '',
    minimumSeverity: rule.minimumSeverity ?? '',
  }
}

export function toRuleRequest(form: RuleForm): RuleRequest {
  const pattern = form.endpointPattern.trim()
  return {
    destinationId: form.destinationId,
    enabled: form.enabled,
    // In the order of the list, so the audit log doesn't record a reordering as a change
    eventTypes: eventTypes.filter((type) => form.eventTypes.includes(type)),
    endpointPattern: pattern === '' ? null : pattern,
    minimumSeverity: form.minimumSeverity === '' ? null : form.minimumSeverity,
  }
}

/** A short description of what the rule matches. */
export function describeFilter(rule: Pick<Rule, 'endpointPattern' | 'minimumSeverity'>): string {
  const parts = [rule.endpointPattern ? `endpoint ${rule.endpointPattern}` : 'any endpoint']
  if (rule.minimumSeverity) {
    parts.push(`${rule.minimumSeverity} or worse`)
  }
  return parts.join(', ')
}
