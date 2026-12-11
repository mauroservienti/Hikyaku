import type { DeliveryOutcome } from './logs'

/** <c>GET /api/health-report</c>, see docs/design.md section 7.1. */

export type HealthStatus = 'Healthy' | 'Degraded' | 'Unhealthy'

interface Check {
  status: HealthStatus
  description: string | null
}

export interface HealthReport {
  status: HealthStatus
  checkedAt: string
  instance: { version: string; startedAt: string; endpointName: string; transportType: string; storageType: string }
  transport: Check & { endpointStarted: boolean; inputQueue: string; lastMessageReceivedAt: string | null; lastCriticalErrorAt: string | null; lastCriticalError: string | null }
  database: Check & { reachable: boolean; roundTripMs: number | null; pendingScripts: string[] }
  serviceControl: Check & { url: string | null; lastEventAt: string | null; lastEvents: Record<string, string>; noEventsWarningAfter: string; reachable: boolean | null; quietSince: string | null }
  deliveries: Check & { consecutiveFailuresWarning: number; destinations: DestinationDeliveries[] }
  errorQueue: Check & { unacknowledged: number }
  secrets: Check & { activeKeyExpiresAt: string | null }
}

export interface DestinationDeliveries {
  destinationId: string
  name: string
  enabled: boolean
  lastSuccessAt: string | null
  lastFailureAt: string | null
  consecutiveFailures: number
  lastHour: Partial<Record<DeliveryOutcome, number>>
  last24Hours: Partial<Record<DeliveryOutcome, number>>
  /** Throttled deliveries whose slot is still ahead (docs/design.md section 3.5). */
  waiting: number
  /** The slot of the last of them. */
  waitingUntil: string | null
}

/** <c>GET /api/error-queue</c>, see section 3.6. */
export interface ErrorQueueEntry {
  id: number
  messageId: string
  kind: 'Delivery' | 'Event'
  messageType: string | null
  movedAt: string
  destinationId: string | null
  notificationId: string | null
  eventType: string | null
  subject: string | null
  exceptionType: string | null
  exceptionMessage: string | null
  acknowledgedAt: string | null
  acknowledgedBy: string | null
}

export interface ChecklistItem {
  done: boolean
  label: string
  hint: string
}

/**
 * What a new installation still has to do before notifications flow. The destination and rule counts come from the
 * API directly, since the report can be up to 30 seconds old.
 */
export function setupChecklist(report: HealthReport, destinations: number, enabledRules: number): ChecklistItem[] {
  return [
    {
      done: report.database.pendingScripts.length === 0,
      label: 'The database schema is up to date',
      hint: 'Run Hikyaku once with --setup, or start it with --setup-and-run.',
    },
    {
      done: report.serviceControl.lastEventAt !== null,
      label: 'Hikyaku receives events from ServiceControl',
      hint: 'Set EnableExternalIntegrationsPublishing to true in ServiceControl, and run Hikyaku on the same transport. Events arrive as they happen, so a quiet system shows none yet.',
    },
    {
      done: destinations > 0,
      label: 'There is a destination',
      hint: 'Add a Zapier or webhook destination, and send it a test notification.',
    },
    {
      done: enabledRules > 0,
      label: 'An enabled rule sends events to a destination',
      hint: 'Add a rule that chooses which events go to the destination.',
    },
  ]
}

/** A count of deliveries per outcome, e.g. "3 Delivered, 1 Rejected". */
export function describeCounts(counts: Partial<Record<DeliveryOutcome, number>>): string {
  const parts = Object.entries(counts).map(([outcome, count]) => `${count} ${outcome}`)
  return parts.length === 0 ? 'none' : parts.join(', ')
}
